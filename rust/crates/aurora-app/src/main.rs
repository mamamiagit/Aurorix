use aurora_core::{
    database::{ContentDatabase, GameMetadata},
    http_policy::CancellationFlag,
    image_input::{
        decode_image_bytes, decode_image_path, resize_cover_to_fit, AURORA_COVER_HEIGHT,
        AURORA_COVER_WIDTH,
    },
    online::{ArtworkKind, GameInfo, IgdbClient, X360DbClient, XboxUnityClient},
    original_xbox::OriginalXboxClient,
    ArtworkSlot, AssetFile, Compression,
};
use eframe::egui;
mod game_data_artwork;
mod game_data_ui;
use game_data_artwork::{ArtworkAssetKind, MultiInstallArtworkPlan, MultiInstallArtworkReport};
use game_data_ui::{inspect_game_data_folder, GameDataFolderState};
use std::{
    collections::{BTreeMap, VecDeque},
    io::{self, Read, Write},
    path::{Path, PathBuf},
    sync::{
        atomic::{AtomicBool, AtomicU64, Ordering},
        mpsc::{self, Receiver},
        Arc, Mutex,
    },
    thread,
    time::{SystemTime, UNIX_EPOCH},
};

static BACKUP_SEQUENCE: AtomicU64 = AtomicU64::new(0);

/// Creates a new backup filename for each database write instead of overwriting one
/// fixed .bak file and silently discarding the previous recovery point.
fn unique_database_backup_path(path: &Path) -> PathBuf {
    let file_name = path.file_name().unwrap_or_default().to_string_lossy();
    let timestamp = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_nanos();
    let sequence = BACKUP_SEQUENCE.fetch_add(1, Ordering::Relaxed);
    path.with_file_name(format!(
        "{file_name}.backup-{}-{timestamp}-{sequence}.bak",
        std::process::id()
    ))
}

enum OnlineResult {
    Info(Box<Option<GameInfo>>, String),
    Artwork(Option<Vec<u8>>, usize, u64, String, Option<String>),
    IgdbScreenshots(Vec<String>, String, String),
}

struct GameDataTitleLookupResult {
    generation: u64,
    title_id: String,
    name: Option<String>,
}

/// Runs one provider operation with cooperative cancellation. A blocking HTTP call cannot be
/// interrupted once it starts, so a cancellation request discards its result when it returns.
fn run_online_operation<F>(
    cancelled: Arc<AtomicBool>,
    operation: F,
) -> std::result::Result<OnlineResult, String>
where
    F: FnOnce(&CancellationFlag) -> std::result::Result<OnlineResult, String>,
{
    let cancellation = CancellationFlag::from_shared(Arc::clone(&cancelled));
    if cancellation.is_cancelled() {
        return Err("Online request cancelled before it started.".into());
    }

    let result = operation(&cancellation);
    if cancellation.is_cancelled() {
        return Err("Online request cancelled. The active network operation has finished.".into());
    }
    result
}

fn spawn_online_worker<F>(
    operation: F,
) -> (
    Receiver<std::result::Result<OnlineResult, String>>,
    Arc<AtomicBool>,
)
where
    F: FnOnce(&CancellationFlag) -> std::result::Result<OnlineResult, String> + Send + 'static,
{
    let cancelled = Arc::new(AtomicBool::new(false));
    let worker_cancelled = Arc::clone(&cancelled);
    let (sender, receiver) = mpsc::channel();
    thread::spawn(move || {
        let result = run_online_operation(worker_cancelled, operation);
        let _ = sender.send(result);
    });
    (receiver, cancelled)
}

#[derive(Default)]
struct AuroraApp {
    active_tab: AppTab,
    game_data_path: String,
    game_data_status: String,
    game_data_entries: Vec<aurora_core::game_data::GameDataEntry>,
    game_data_names: BTreeMap<String, String>,
    game_data_lookup_rx: Option<Receiver<GameDataTitleLookupResult>>,
    game_data_lookup_cancel: Option<Arc<AtomicBool>>,
    game_data_lookup_generation: u64,
    game_data_lookup_remaining: usize,
    game_data_selected_title_id: Option<String>,
    game_data_artwork_pending: Option<MultiInstallArtworkPlan>,
    game_data_artwork_rx: Option<Receiver<std::result::Result<MultiInstallArtworkReport, String>>>,
    game_data_artwork_cancel: Option<Arc<AtomicBool>>,
    game_data_artwork_status: String,
    game_data_artwork_last_report: Option<MultiInstallArtworkReport>,
    asset: Option<AssetFile>,
    asset_path: Option<PathBuf>,
    asset_dirty: bool,
    // Shared stale-result generation: advances on asset replacement and artwork slot changes.
    asset_generation: u64,
    selected_slot: ArtworkSlot,
    preview: Option<egui::TextureHandle>,
    status: String,
    database: Option<ContentDatabase>,
    database_path: Option<PathBuf>,
    table_names: Vec<String>,
    selected_table: String,
    table_offset: u64,
    table_page: Option<aurora_core::database::DatabasePage>,
    original_table_page: Option<aurora_core::database::DatabasePage>,
    db_status: String,
    title_id: String,
    metadata: GameMetadata,
    metadata_preview: Vec<aurora_core::database::MetadataChange>,
    game_info: Option<GameInfo>,
    online_status: String,
    igdb_client_id: String,
    igdb_client_secret: String,
    igdb_game_name: String,
    igdb_screenshots: Vec<String>,
    igdb_result_game_name: Option<String>,
    igdb_result_title_id: Option<String>,
    igdb_selected: usize,
    compression: ImageCompression,
    auto_resize_cover: bool,
    online_rx: Option<Receiver<std::result::Result<OnlineResult, String>>>,
    online_cancel: Option<Arc<AtomicBool>>,
    #[cfg(test)]
    ui_test_rects: BTreeMap<&'static str, egui::Rect>,
    #[cfg(test)]
    ui_test_enabled: BTreeMap<&'static str, bool>,
}

#[derive(Default, PartialEq, Eq)]
enum ImageCompression {
    #[default]
    Bc3,
    Argb,
}

impl ImageCompression {
    fn texture_mode(&self) -> Compression {
        match self {
            Self::Bc3 => Compression::Dxt,
            Self::Argb => Compression::None,
        }
    }
}

#[derive(Debug, Default, PartialEq, Eq)]
enum AppTab {
    #[default]
    Assets,
    Database,
}

impl Drop for AuroraApp {
    fn drop(&mut self) {
        if let Some(cancel) = self.online_cancel.take() {
            cancel.store(true, Ordering::Release);
        }
        if let Some(cancel) = self.game_data_lookup_cancel.take() {
            cancel.store(true, Ordering::Release);
        }
        if let Some(cancel) = self.game_data_artwork_cancel.take() {
            cancel.store(true, Ordering::Release);
        }
    }
}

impl AuroraApp {
    #[cfg(test)]
    fn record_ui_test_response(&mut self, key: &'static str, response: &egui::Response) {
        self.ui_test_rects.insert(key, response.rect);
        self.ui_test_enabled.insert(key, response.enabled());
    }

    fn new() -> Self {
        let mut app = Self::default();
        if let Some(settings_file) = game_data_ui::default_settings_file() {
            if let Some(path) = game_data_ui::load_last_valid_game_data_path(&settings_file) {
                app.set_game_data_path(path);
            }
        }
        app
    }

    fn cancel_game_data_name_lookup(&mut self) {
        if let Some(cancel) = self.game_data_lookup_cancel.take() {
            cancel.store(true, Ordering::Release);
        }
        self.game_data_lookup_rx = None;
        self.game_data_lookup_remaining = 0;
        self.game_data_names.clear();
        self.game_data_lookup_generation = self.game_data_lookup_generation.wrapping_add(1);
    }

    fn start_game_data_name_resolution(&mut self) {
        if self.game_data_entries.is_empty() {
            return;
        }

        let generation = self.game_data_lookup_generation;
        let title_ids = self
            .game_data_entries
            .iter()
            .map(|entry| entry.title_id.clone())
            .collect::<VecDeque<_>>();
        let count = title_ids.len();
        let jobs = Arc::new(Mutex::new(title_ids));
        let cancelled = Arc::new(AtomicBool::new(false));
        let (sender, receiver) = mpsc::channel();
        self.game_data_lookup_rx = Some(receiver);
        self.game_data_lookup_cancel = Some(Arc::clone(&cancelled));
        self.game_data_lookup_remaining = count;
        self.game_data_status =
            format!("{count} game(s) loaded. Looking up names in the background.");

        for _ in 0..count.min(5) {
            let jobs = Arc::clone(&jobs);
            let sender = sender.clone();
            let cancelled = Arc::clone(&cancelled);
            thread::spawn(move || {
                let x360db = X360DbClient::new().ok();
                let original_xbox = OriginalXboxClient::new().ok();
                let xboxunity = XboxUnityClient::new().ok();

                loop {
                    if cancelled.load(Ordering::Acquire) {
                        break;
                    }
                    let title_id = jobs.lock().ok().and_then(|mut queue| queue.pop_front());
                    let Some(title_id) = title_id else {
                        break;
                    };

                    let name = game_data_ui::resolve_title_name_with(
                        &title_id,
                        |id| match &x360db {
                            Some(client) => client
                                .get_game_info(id)
                                .map(|info| info.and_then(|game| game.title))
                                .map_err(|error| error.to_string()),
                            None => Err("x360db client could not be initialized".into()),
                        },
                        |id| match &original_xbox {
                            Some(client) => client
                                .get_game_info(id, &cancelled)
                                .map(|info| info.and_then(|game| game.title_name))
                                .map_err(|error| error.to_string()),
                            None => {
                                Err("Original Xbox/MobCat client could not be initialized".into())
                            }
                        },
                        |id| match &xboxunity {
                            Some(client) => client
                                .lookup_title_name(id)
                                .map_err(|error| error.to_string()),
                            None => Err("XboxUnity client could not be initialized".into()),
                        },
                    );

                    if cancelled.load(Ordering::Acquire) {
                        break;
                    }
                    if sender
                        .send(GameDataTitleLookupResult {
                            generation,
                            title_id,
                            name,
                        })
                        .is_err()
                    {
                        break;
                    }
                }
            });
        }
        drop(sender);
    }

    fn poll_game_data_name_results(&mut self, ctx: &egui::Context) {
        let Some(receiver) = self.game_data_lookup_rx.as_ref() else {
            return;
        };
        let results = receiver.try_iter().collect::<Vec<_>>();
        for result in results {
            if result.generation != self.game_data_lookup_generation {
                continue;
            }
            if let Some(name) = result.name {
                self.game_data_names.insert(result.title_id, name);
            }
            self.game_data_lookup_remaining = self.game_data_lookup_remaining.saturating_sub(1);
        }

        if self.game_data_lookup_remaining == 0 {
            self.game_data_lookup_rx = None;
            self.game_data_lookup_cancel = None;
            let unresolved = self
                .game_data_entries
                .len()
                .saturating_sub(self.game_data_names.len());
            self.game_data_status = if unresolved == 0 {
                format!(
                    "{} game(s) loaded and sorted by title.",
                    self.game_data_entries.len()
                )
            } else {
                format!(
                    "{} game(s) loaded and sorted. {unresolved} title name(s) could not be resolved.",
                    self.game_data_entries.len()
                )
            };
        } else {
            ctx.request_repaint_after(std::time::Duration::from_millis(50));
        }
    }

    fn sorted_game_data_titles(&self) -> Vec<(String, String, usize)> {
        let mut titles = self
            .game_data_entries
            .iter()
            .map(|entry| {
                (
                    self.game_data_names
                        .get(&entry.title_id)
                        .cloned()
                        .unwrap_or_else(|| format!("Unknown Title ({})", entry.title_id)),
                    entry.title_id.clone(),
                    entry.install_directories.len(),
                )
            })
            .collect::<Vec<_>>();
        titles.sort_by(|left, right| {
            left.0
                .to_lowercase()
                .cmp(&right.0.to_lowercase())
                .then_with(|| left.1.cmp(&right.1))
        });
        titles
    }

    fn set_game_data_path(&mut self, path: PathBuf) {
        self.cancel_game_data_name_lookup();
        match inspect_game_data_folder(&path) {
            Ok(folder) => {
                self.game_data_path = path.display().to_string();
                self.game_data_entries = folder.entries;
                self.game_data_status = match folder.state {
                    GameDataFolderState::Empty => "Selected folder is empty.".into(),
                    GameDataFolderState::NoRecognizedTitles => {
                        "Folder is readable, but no TitleId_ContentId folders were found.".into()
                    }
                    GameDataFolderState::Ready => {
                        format!("{} game(s) found.", self.game_data_entries.len())
                    }
                };
                if !cfg!(test) {
                    if let Some(settings_file) = game_data_ui::default_settings_file() {
                        if let Err(error) = game_data_ui::save_game_data_path(&settings_file, &path)
                        {
                            self.game_data_status = format!(
                                "{} Settings were not saved: {error}",
                                self.game_data_status
                            );
                        }
                    }
                    self.start_game_data_name_resolution();
                }
            }
            Err(error) => {
                self.game_data_path = path.display().to_string();
                self.game_data_entries.clear();
                self.game_data_status = error;
            }
        }
    }

    fn rescan_game_data(&mut self) {
        if self.game_data_path.trim().is_empty() {
            self.game_data_status = "Select a GameData folder first.".into();
            return;
        }
        self.set_game_data_path(PathBuf::from(self.game_data_path.trim()));
    }

    fn discover_game_data(&mut self) {
        let roots = game_data_ui::system_search_roots();
        match game_data_ui::discover_game_data_in_roots(&roots) {
            Some(path) => self.set_game_data_path(path),
            None => {
                self.game_data_status =
                    "No Aurora GameData folder found on available drives. Select it manually."
                        .into();
            }
        }
    }

    fn poll_multi_install_artwork(&mut self) {
        let received =
            self.game_data_artwork_rx
                .as_ref()
                .and_then(|receiver| match receiver.try_recv() {
                    Ok(result) => Some(result),
                    Err(mpsc::TryRecvError::Empty) => None,
                    Err(mpsc::TryRecvError::Disconnected) => Some(Err(
                        "The multi-install artwork worker stopped unexpectedly.".into(),
                    )),
                });
        if let Some(result) = received {
            self.game_data_artwork_rx = None;
            self.game_data_artwork_cancel = None;
            match result {
                Ok(report) => {
                    let applied = report.applied_count();
                    let total = report.results.len();
                    let rolled_back = report
                        .results
                        .iter()
                        .filter(|item| {
                            item.state == game_data_artwork::InstallUpdateState::RolledBack
                        })
                        .count();
                    let rollback_failed = report
                        .results
                        .iter()
                        .filter(|item| {
                            item.state == game_data_artwork::InstallUpdateState::RollbackFailed
                        })
                        .count();
                    self.game_data_artwork_status = if report.succeeded() {
                        format!(
                            "Applied artwork to all {total} installs for {}.",
                            report.title_id
                        )
                    } else {
                        format!("Applied to {applied}/{total} installs. Rolled back: {rolled_back}. Rollback failures: {rollback_failed}. Cancellation: {}.", report.cancelled)
                    };
                    self.game_data_artwork_last_report = Some(report);
                }
                Err(error) => {
                    self.game_data_artwork_status = format!(
                        "Artwork update was not started or could not be completed: {error}"
                    );
                    self.game_data_artwork_last_report = None;
                }
            }
        }
    }

    fn prepare_multi_install_artwork(&mut self) {
        let Some(title_id) = self.game_data_selected_title_id.clone() else {
            self.game_data_artwork_status = "Select a GameData title first.".into();
            return;
        };
        let Some(slot_index) = self.selected_slot.asset_index() else {
            self.game_data_artwork_status = "The selected artwork slot is invalid.".into();
            return;
        };
        let Some(kind) = artwork_kind_for_slot(slot_index) else {
            self.game_data_artwork_status =
                "The selected slot cannot be applied to GameData.".into();
            return;
        };
        if self.asset.is_none() {
            self.game_data_artwork_status =
                "Open an asset file with an image in the selected slot first.".into();
            return;
        }
        match game_data_artwork::plan_multi_install_artwork(
            Path::new(&self.game_data_path),
            &title_id,
            kind,
            &[slot_index],
        ) {
            Ok(plan) => {
                self.game_data_artwork_pending = Some(plan);
                self.game_data_artwork_last_report = None;
                self.game_data_artwork_status =
                    "Review the target installs before applying.".into();
            }
            Err(error) => self.game_data_artwork_status = error,
        }
    }

    fn start_multi_install_artwork(&mut self) {
        let Some(plan) = self.game_data_artwork_pending.take() else {
            return;
        };
        let Some(source) = self.asset.clone() else {
            self.game_data_artwork_status = "No source asset is open.".into();
            return;
        };
        let cancelled = Arc::new(AtomicBool::new(false));
        let worker_cancelled = Arc::clone(&cancelled);
        let (sender, receiver) = mpsc::channel();
        thread::spawn(move || {
            let result =
                game_data_artwork::apply_multi_install_artwork(&plan, &source, &worker_cancelled);
            let _ = sender.send(result);
        });
        self.game_data_artwork_rx = Some(receiver);
        self.game_data_artwork_cancel = Some(cancelled);
        self.game_data_artwork_status =
            "Applying artwork to every matching install. You can request cancellation.".into();
        self.game_data_artwork_last_report = None;
    }

    fn multi_install_artwork_dialog(&mut self, ctx: &egui::Context) {
        let Some(mut plan) = self.game_data_artwork_pending.clone() else {
            return;
        };
        let mut apply = false;
        let mut dismiss = false;
        egui::Window::new(format!("Confirm artwork update for {}", plan.title_id))
            .collapsible(false)
            .resizable(true)
            .show(ctx, |ui| {
                ui.label(format!(
                    "Aurorix will update {} in {} matching install folders. Existing artwork in this slot will be replaced. Each install's other slots will be preserved.",
                    plan.kind.file_name(&plan.title_id),
                    plan.targets.len()
                ));
                ui.separator();
                egui::ScrollArea::vertical().max_height(220.0).show(ui, |ui| {
                    for target in &mut plan.targets {
                        ui.checkbox(&mut target.selected, "Include");
                        let occupied = if target.occupied_slots.is_empty() {
                            "selected slot is empty".to_string()
                        } else {
                            format!("will replace slot(s) {:?}", target.occupied_slots)
                        };
                        ui.label(format!(
                            "{} · {}",
                            target.install_directory.display(),
                            occupied
                        ));
                    }
                });
                ui.separator();
                ui.label("All destinations are checked and staged before the first file is replaced. A commit failure or cancellation rolls back installs already updated.");
                ui.horizontal(|ui| {
                    if ui.button("Cancel").clicked() {
                        dismiss = true;
                    }
                    if ui
                        .add_enabled(
                            plan.targets.iter().any(|target| target.selected),
                            egui::Button::new("Apply to selected installs"),
                        )
                        .clicked()
                    {
                        apply = true;
                    }
                });
            });
        if dismiss {
            self.game_data_artwork_pending = None;
            self.game_data_artwork_status =
                "Artwork update cancelled. No files were changed.".into();
        } else {
            self.game_data_artwork_pending = Some(plan);
            if apply {
                self.start_multi_install_artwork();
            }
        }
    }

    fn clear_metadata_preview(&mut self) {
        self.metadata_preview.clear();
    }

    fn table_has_unsaved_edits(&self) -> bool {
        match (&self.original_table_page, &self.table_page) {
            (Some(original), Some(current)) => {
                original.columns != current.columns
                    || original.row_ids != current.row_ids
                    || original.rows != current.rows
                    || original.blob_cells != current.blob_cells
            }
            _ => false,
        }
    }

    fn refresh_preview(&mut self, ctx: &egui::Context) {
        self.preview = None;
        let Some(slot_index) = self.selected_slot.asset_index() else {
            return;
        };
        self.preview = self.asset.as_ref().and_then(|asset| {
            asset.preview_image(slot_index).ok().flatten().map(|image| {
                let size = [image.width() as usize, image.height() as usize];
                let color = egui::ColorImage::from_rgba_unmultiplied(size, image.as_raw());
                ctx.load_texture(
                    format!("asset-preview-{}-{slot_index}", self.asset_generation),
                    color,
                    egui::TextureOptions::LINEAR,
                )
            })
        });
    }

    fn confirm_open_asset(&mut self) -> bool {
        if !self.asset_dirty {
            return true;
        }

        match rfd::MessageDialog::new()
            .set_title("Unsaved asset changes")
            .set_description("Save a copy before opening another asset?")
            .set_buttons(rfd::MessageButtons::YesNoCancel)
            .show()
        {
            rfd::MessageDialogResult::Yes => {
                self.save_asset_copy();
                !self.asset_dirty
            }
            rfd::MessageDialogResult::No => true,
            rfd::MessageDialogResult::Cancel => false,
            _ => false,
        }
    }

    fn open_asset(&mut self, path: PathBuf, ctx: &egui::Context) {
        if !self.confirm_open_asset() {
            self.status = "Opening another asset was cancelled. Your changes were kept.".into();
            return;
        }

        match std::fs::File::open(&path)
            .map_err(aurora_core::AssetError::from)
            .and_then(AssetFile::read)
        {
            Ok(asset) => {
                self.asset = Some(asset);
                self.asset_path =
                    Some(std::fs::canonicalize(&path).unwrap_or_else(|_| path.clone()));
                self.asset_dirty = false;
                self.asset_generation = self.asset_generation.wrapping_add(1);
                self.status = format!("Loaded {}", path.display());
                self.refresh_preview(ctx);
            }
            Err(error) => self.status = format!("Could not open asset: {error}"),
        }
    }

    fn save_asset_copy(&mut self) {
        let Some(asset) = &self.asset else { return };
        let Some(path) = rfd::FileDialog::new()
            .add_filter("Aurora asset", &["asset"])
            .set_file_name("asset-copy.asset")
            .save_file()
        else {
            return;
        };
        match atomic_save_asset_copy(self.asset_path.as_deref(), &path, |file| {
            asset.write(file).map_err(|error| error.to_string())
        }) {
            Ok(backup) => {
                self.asset_dirty = false;
                self.status = match backup {
                    Some(backup) => format!(
                        "Saved {}. Previous destination retained at {}.",
                        path.display(),
                        backup.display()
                    ),
                    None => format!("Saved {}", path.display()),
                };
            }
            Err(error) => self.status = format!("Save failed: {error}"),
        }
    }

    fn import_image(&mut self, ctx: &egui::Context) {
        let Some(path) = rfd::FileDialog::new()
            .add_filter("Images", &["png", "jpg", "jpeg", "bmp", "gif", "webp"])
            .pick_file()
        else {
            return;
        };
        let mut image = match decode_image_path(&path).map(|image| image.to_rgba8()) {
            Ok(image) => image,
            Err(error) => {
                self.status = format!("Image import failed: {error}");
                return;
            }
        };
        let was_resized = self.selected_slot == ArtworkSlot::Cover && self.auto_resize_cover;
        if was_resized {
            image = match resize_cover_to_fit(&image, AURORA_COVER_WIDTH, AURORA_COVER_HEIGHT) {
                Ok(image) => image,
                Err(error) => {
                    self.status = format!("Cover resize failed: {error}");
                    return;
                }
            };
        }
        let Some(slot_index) = self.selected_slot.asset_index() else {
            self.status = "The selected artwork slot is invalid.".into();
            return;
        };
        let Some(asset) = &mut self.asset else { return };
        match asset.replace_image(slot_index, &image, self.compression.texture_mode()) {
            Ok(()) => {
                self.asset_dirty = true;
                self.asset_generation = self.asset_generation.wrapping_add(1);
                self.status = if was_resized {
                    format!(
                        "Resized and encoded cover to {}x{} in slot {}.",
                        image.width(),
                        image.height(),
                        self.selected_slot.label()
                    )
                } else {
                    format!(
                        "Encoded {}x{} image into slot {}",
                        image.width(),
                        image.height(),
                        self.selected_slot.label()
                    )
                };
                self.refresh_preview(ctx);
            }
            Err(error) => self.status = format!("Image replacement failed: {error}"),
        }
    }

    fn open_database(&mut self, path: PathBuf) {
        if self.table_has_unsaved_edits() {
            self.db_status = "Save the current table edits before opening another database. Your edits were kept.".into();
            return;
        }
        match ContentDatabase::open(&path) {
            Ok(database) => match database.table_names() {
                Ok(tables) => {
                    self.clear_metadata_preview();
                    self.selected_table = tables.first().cloned().unwrap_or_default();
                    self.table_names = tables;
                    self.database = Some(database);
                    self.database_path = Some(path.clone());
                    self.db_status = format!("Opened {}", path.display());
                    self.refresh_database_page();
                }
                Err(error) => self.db_status = format!("Could not list tables: {error}"),
            },
            Err(error) => self.db_status = format!("Could not open database: {error}"),
        }
    }

    fn refresh_database_page(&mut self) {
        if self.table_has_unsaved_edits() {
            self.db_status = "Save the current table edits before changing tables or pages. Your edits were kept.".into();
            return;
        }
        if let Some(database) = &self.database {
            match database.page(&self.selected_table, 100, self.table_offset) {
                Ok(page) => {
                    self.original_table_page = Some(page.clone());
                    self.table_page = Some(page);
                }
                Err(error) => {
                    self.table_page = None;
                    self.db_status = error.to_string();
                }
            }
        }
    }

    fn block_if_online_request_running(&mut self) -> bool {
        if self.online_rx.is_some() {
            self.online_status =
                "An online request is already running. Wait for it to finish.".into();
            true
        } else {
            false
        }
    }

    fn cancel_current_online_request(&mut self) {
        if let Some(cancel) = self.online_cancel.take() {
            cancel.store(true, Ordering::Release);
        }
        self.online_rx = None;
    }

    fn start_online_lookup(&mut self) {
        self.cancel_current_online_request();
        if self.block_if_online_request_running() {
            return;
        }
        self.clear_metadata_preview();
        self.game_info = None;
        let id = self.title_id.trim().to_owned();
        let (rx, cancel) = spawn_online_worker(move |cancelled| {
            X360DbClient::new()
                .and_then(|client| client.get_game_info_with_cancel(&id, cancelled))
                .map(|info| OnlineResult::Info(Box::new(info), id.clone()))
                .map_err(|error| error.to_string())
        });
        self.online_rx = Some(rx);
        self.online_cancel = Some(cancel);
        self.online_status = "Searching x360db...".into();
    }

    fn start_artwork_download(&mut self, kind: ArtworkKind) {
        self.cancel_current_online_request();
        if self.block_if_online_request_running() {
            return;
        }
        if self.asset.is_none() {
            self.online_status = "Open an asset file before downloading artwork.".into();
            return;
        }
        let id = self.title_id.trim().to_owned();
        let destination_slot = kind.asset_slot();
        let asset_generation = self.asset_generation;
        let (rx, cancel) = spawn_online_worker(move |cancelled| {
            X360DbClient::new()
                .and_then(|client| client.download_artwork_with_cancel(&id, kind, cancelled))
                .map(|bytes| {
                    OnlineResult::Artwork(
                        bytes,
                        destination_slot,
                        asset_generation,
                        id.clone(),
                        None,
                    )
                })
                .map_err(|error| error.to_string())
        });
        self.online_rx = Some(rx);
        self.online_cancel = Some(cancel);
        self.online_status = "Downloading artwork...".into();
    }

    fn start_igdb_search(&mut self) {
        self.cancel_current_online_request();
        if self.block_if_online_request_running() {
            return;
        }
        self.igdb_screenshots.clear();
        self.igdb_result_game_name = None;
        self.igdb_result_title_id = None;
        self.igdb_selected = 0;
        let client_id = self.igdb_client_id.clone();
        let client_secret = self.igdb_client_secret.clone();
        let game_name = self.igdb_game_name.trim().to_owned();
        let title_id = self.title_id.trim().to_owned();
        let (rx, cancel) = spawn_online_worker(move |cancelled| {
            IgdbClient::new(client_id, client_secret)
                .and_then(|mut client| {
                    client.search_screenshots_with_cancel(&game_name, 10, cancelled)
                })
                .map(|ids| OnlineResult::IgdbScreenshots(ids, game_name.clone(), title_id.clone()))
                .map_err(|error| error.to_string())
        });
        self.online_rx = Some(rx);
        self.online_cancel = Some(cancel);
        self.online_status = "Searching IGDB for Xbox 360 screenshots...".into();
    }

    fn start_igdb_download(&mut self) {
        self.cancel_current_online_request();
        if self.block_if_online_request_running() {
            return;
        }
        if self.asset.is_none() {
            self.online_status = "Open an asset file before downloading a screenshot.".into();
            return;
        }
        let Some(image_id) = self.igdb_screenshots.get(self.igdb_selected).cloned() else {
            return;
        };
        let Some(game_name) = self.igdb_result_game_name.clone() else {
            return;
        };
        let Some(title_id) = self.igdb_result_title_id.clone() else {
            return;
        };
        if !game_name.eq_ignore_ascii_case(self.igdb_game_name.trim())
            || !title_id.eq_ignore_ascii_case(self.title_id.trim())
        {
            self.online_status = "The IGDB results belong to a different game or Title ID. Search again before downloading.".into();
            return;
        }
        let client_id = self.igdb_client_id.clone();
        let client_secret = self.igdb_client_secret.clone();
        let destination = if self.selected_slot.is_screenshot() {
            Some(self.selected_slot)
        } else {
            self.asset.as_ref().and_then(|asset| {
                ArtworkSlot::screenshots().find(|slot| {
                    slot.asset_index()
                        .and_then(|index| asset.slots().get(index))
                        .is_some_and(|entry| !entry.has_image)
                })
            })
        };
        let Some(destination) = destination else {
            self.online_status =
                "All screenshot slots are occupied. Select a screenshot slot to replace it.".into();
            return;
        };
        let Some(destination_slot) = destination.asset_index() else {
            self.online_status = "The selected screenshot slot is invalid.".into();
            return;
        };
        let asset_generation = self.asset_generation;
        let (rx, cancel) = spawn_online_worker(move |cancelled| {
            IgdbClient::new(client_id, client_secret)
                .and_then(|client| {
                    client.download_screenshot_with_size_and_cancel(
                        &image_id,
                        "screenshot_huge",
                        cancelled,
                    )
                })
                .map(|bytes| {
                    OnlineResult::Artwork(
                        Some(bytes),
                        destination_slot,
                        asset_generation,
                        title_id,
                        Some(game_name),
                    )
                })
                .map_err(|error| error.to_string())
        });
        self.online_rx = Some(rx);
        self.online_cancel = Some(cancel);
        self.online_status = "Downloading IGDB screenshot...".into();
    }

    fn start_xboxunity_icon_download(&mut self) {
        self.cancel_current_online_request();
        if self.block_if_online_request_running() {
            return;
        }
        if self.asset.is_none() {
            self.online_status = "Open an asset file before downloading artwork.".into();
            return;
        }
        let id = self.title_id.trim().to_owned();
        let asset_generation = self.asset_generation;
        let (rx, cancel) = spawn_online_worker(move |cancelled| {
            XboxUnityClient::new()
                .and_then(|client| client.download_icon_with_cancel(&id, cancelled))
                .map(|bytes| {
                    OnlineResult::Artwork(
                        bytes,
                        ArtworkSlot::Icon
                            .asset_index()
                            .expect("Icon has a valid asset index"),
                        asset_generation,
                        id.clone(),
                        None,
                    )
                })
                .map_err(|error| error.to_string())
        });
        self.online_rx = Some(rx);
        self.online_cancel = Some(cancel);
        self.online_status = "Downloading icon from XboxUnity...".into();
    }

    fn poll_online(&mut self, ctx: &egui::Context) {
        let received = match self.online_rx.as_ref() {
            Some(rx) => rx.try_recv(),
            None => return,
        };
        let cancellation_requested = self
            .online_cancel
            .as_ref()
            .is_some_and(|cancel| cancel.load(Ordering::Acquire));
        if cancellation_requested && !matches!(&received, Err(mpsc::TryRecvError::Empty)) {
            self.online_rx = None;
            self.online_cancel = None;
            self.online_status =
                "Online request cancelled. The active network operation has finished.".into();
            return;
        }
        match received {
            Ok(Ok(OnlineResult::Info(info, request_title_id))) => {
                self.online_rx = None;
                self.online_cancel = None;
                if !request_title_id.eq_ignore_ascii_case(self.title_id.trim()) {
                    self.online_status = "The Title ID changed while the lookup was running. The result was discarded.".into();
                    return;
                }
                self.clear_metadata_preview();
                self.game_info = *info;
                if let Some(info) = &self.game_info {
                    self.metadata = GameMetadata {
                        title_name: info.title.clone(),
                        description: info.description.clone(),
                        publisher: info.publisher.clone(),
                        developer: info.developer.clone(),
                        release_date: info.release_date.clone(),
                    };
                    self.online_status =
                        format!("Found {}", info.title.as_deref().unwrap_or(&info.title_id));
                } else {
                    self.online_status = "No matching game found in x360db.".into();
                }
                self.online_rx = None;
                self.online_cancel = None;
            }
            Ok(Ok(OnlineResult::IgdbScreenshots(ids, request_game_name, request_title_id))) => {
                self.online_rx = None;
                self.online_cancel = None;
                if !request_game_name.eq_ignore_ascii_case(self.igdb_game_name.trim())
                    || !request_title_id.eq_ignore_ascii_case(self.title_id.trim())
                {
                    self.online_status = "The IGDB game name or Title ID changed while the search was running. The results were discarded.".into();
                    return;
                }
                self.igdb_result_game_name = Some(request_game_name);
                self.igdb_result_title_id = Some(request_title_id);
                self.igdb_screenshots = ids;
                self.igdb_selected = 0;
                self.online_status = if self.igdb_screenshots.is_empty() {
                    "IGDB returned no Xbox 360 screenshots for that game.".into()
                } else {
                    format!("Found {} IGDB screenshot(s).", self.igdb_screenshots.len())
                };
                self.online_rx = None;
                self.online_cancel = None;
            }
            Ok(Ok(OnlineResult::Artwork(
                bytes,
                destination_slot,
                asset_generation,
                request_title_id,
                request_game_name,
            ))) => {
                self.online_rx = None;
                self.online_cancel = None;
                if !artwork_result_is_current(
                    asset_generation,
                    self.asset_generation,
                    &request_title_id,
                    &self.title_id,
                    request_game_name.as_deref(),
                    &self.igdb_game_name,
                ) {
                    self.online_status = "The open asset or Title ID changed while the download was running. The result was discarded.".into();
                    return;
                }
                match bytes {
                    Some(bytes) => match decode_image_bytes(&bytes).map(|image| image.to_rgba8()) {
                        Ok(image) => {
                            if let Some(asset) = &mut self.asset {
                                match asset.replace_image(
                                    destination_slot,
                                    &image,
                                    self.compression.texture_mode(),
                                ) {
                                    Ok(()) => {
                                        self.asset_dirty = true;
                                        self.asset_generation =
                                            self.asset_generation.wrapping_add(1);
                                        if let Some(slot) =
                                            ArtworkSlot::from_asset_index(destination_slot)
                                        {
                                            self.selected_slot = slot;
                                        }
                                        self.online_status =
                                            "Artwork encoded into the requested asset slot.".into();
                                        self.refresh_preview(ctx);
                                    }
                                    Err(error) => {
                                        self.online_status =
                                            format!("Could not encode artwork: {error}")
                                    }
                                }
                            } else {
                                self.online_status =
                                    "Open an asset file before importing artwork.".into();
                            }
                        }
                        Err(error) => {
                            self.online_status =
                                format!("Downloaded data was not a supported image: {error}")
                        }
                    },
                    None => self.online_status = "No artwork was available for that title.".into(),
                }
            }
            Ok(Err(error)) => {
                self.online_status = error;
                self.online_rx = None;
                self.online_cancel = None;
            }
            Err(mpsc::TryRecvError::Disconnected) => {
                self.online_status = "Online request stopped unexpectedly.".into();
                self.online_rx = None;
                self.online_cancel = None;
            }
            Err(mpsc::TryRecvError::Empty) => {
                // eframe may sleep while idle. Keep polling until the worker sends its result
                // so completed network requests appear without requiring another user input.
                ctx.request_repaint_after(std::time::Duration::from_millis(50));
            }
        }
    }
}

impl eframe::App for AuroraApp {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        if self.handle_close_request(ctx) {
            self.render_ui(ctx);
        }
    }
}

impl AuroraApp {
    fn handle_close_request(&mut self, ctx: &egui::Context) -> bool {
        if ctx.input(|input| input.viewport().close_requested())
            && (self.asset_dirty || self.table_has_unsaved_edits())
        {
            ctx.send_viewport_cmd(egui::ViewportCommand::CancelClose);

            let mut discard_database = false;
            let mut discard_asset = false;

            if self.table_has_unsaved_edits() {
                match rfd::MessageDialog::new()
                    .set_title("Unsaved database changes")
                    .set_description(
                        "Save the database table edits before closing? Choose Yes to return and save them, No to discard them, or Cancel to keep Aurorix open.",
                    )
                    .set_buttons(rfd::MessageButtons::YesNoCancel)
                    .show()
                {
                    rfd::MessageDialogResult::Yes => {
                        self.db_status =
                            "Save the database table edits before closing Aurorix.".into();
                        return false;
                    }
                    rfd::MessageDialogResult::No => discard_database = true,
                    rfd::MessageDialogResult::Cancel => return false,
                    _ => return false,
                }
            }

            if self.asset_dirty {
                match rfd::MessageDialog::new()
                    .set_title("Unsaved asset changes")
                    .set_description("Save a copy before closing Aurorix?")
                    .set_buttons(rfd::MessageButtons::YesNoCancel)
                    .show()
                {
                    rfd::MessageDialogResult::Yes => {
                        self.save_asset_copy();
                        if self.asset_dirty {
                            return false;
                        }
                    }
                    rfd::MessageDialogResult::No => discard_asset = true,
                    rfd::MessageDialogResult::Cancel => return false,
                    _ => return false,
                }
            }

            if discard_database {
                self.table_page = self.original_table_page.clone();
                self.db_status = "Unsaved database table edits were discarded.".into();
            }
            if discard_asset {
                self.asset_dirty = false;
            }

            ctx.send_viewport_cmd(egui::ViewportCommand::Close);
            false
        } else {
            true
        }
    }

    fn render_ui(&mut self, ctx: &egui::Context) {
        #[cfg(test)]
        {
            self.ui_test_rects.clear();
            self.ui_test_enabled.clear();
        }
        self.poll_online(ctx);
        self.poll_game_data_name_results(ctx);
        self.poll_multi_install_artwork();
        let game_data_titles = self.sorted_game_data_titles();
        egui::TopBottomPanel::top("top").show(ctx, |ui| {
            ui.horizontal(|ui| {
                ui.heading("Aurora Asset Tool");
                ui.separator();
                let _assets_tab = ui.selectable_value(&mut self.active_tab, AppTab::Assets, "Asset editor");
                #[cfg(test)]
                self.record_ui_test_response("tab.assets", &_assets_tab);
                let _database_tab = ui.selectable_value(&mut self.active_tab, AppTab::Database, "content.db");
                #[cfg(test)]
                self.record_ui_test_response("tab.database", &_database_tab);
            });
            ui.separator();
            ui.horizontal_wrapped(|ui| {
                let game_data_label = ui.label("GameData:");
                ui.add(egui::TextEdit::singleline(&mut self.game_data_path).desired_width(260.0)).labelled_by(game_data_label.id);
                if ui.button("Browse…").clicked() {
                    if let Some(path) = rfd::FileDialog::new().pick_folder() {
                        self.set_game_data_path(path);
                    }
                }
                let auto_detect = ui.button("Auto-detect USB");
                #[cfg(test)]
                self.record_ui_test_response("game_data.auto_detect", &auto_detect);
                if auto_detect.clicked() {
                    self.discover_game_data();
                }
                let scan = ui.button("Scan");
                #[cfg(test)]
                self.record_ui_test_response("game_data.scan", &scan);
                if scan.clicked() {
                    self.rescan_game_data();
                }
            });
            ui.label(&self.game_data_status);
            if !self.game_data_entries.is_empty() {
                ui.collapsing(
                    format!("Discovered games ({})", self.game_data_entries.len()),
                    |ui| {
                        egui::ScrollArea::vertical()
                            .max_height(120.0)
                            .show(ui, |ui| {
                                for (name, title_id, installs) in &game_data_titles {
                                    ui.horizontal(|ui| {
                                        ui.label(format!(
                                            "{name} ({title_id}) · {installs} install(s)"
                                        ));
                                        let selected = self.game_data_selected_title_id.as_deref() == Some(title_id.as_str());
                                        if ui.small_button(if selected { "Selected" } else { "Select" }).clicked() {
                                            self.game_data_selected_title_id = Some(title_id.clone());
                                            self.game_data_artwork_last_report = None;
                                            self.game_data_artwork_status.clear();
                                        }
                                    });
                                }
                            });
                    },
                );
            }
            if let Some(title_id) = self.game_data_selected_title_id.clone() {
                if let Some(entry) = self.game_data_entries.iter().find(|entry| entry.title_id == title_id) {
                    ui.separator();
                    ui.label(format!("Selected title {title_id}: {} install folder(s)", entry.install_directories.len()));
                    ui.horizontal_wrapped(|ui| {
                        if ui.add_enabled(self.asset.is_some() && self.game_data_artwork_rx.is_none(), egui::Button::new("Apply selected artwork slot to all installs")).clicked() {
                            self.prepare_multi_install_artwork();
                        }
                        if self.game_data_artwork_rx.is_some() && ui.button("Request cancellation").clicked() {
                            if let Some(cancel) = &self.game_data_artwork_cancel {
                                cancel.store(true, Ordering::Release);
                            }
                            self.game_data_artwork_status = "Cancellation requested. Any committed installs will be rolled back before the operation stops.".into();
                        }
                    });
                    if !self.game_data_artwork_status.is_empty() {
                        ui.label(&self.game_data_artwork_status);
                    }
                    if let Some(report) = &self.game_data_artwork_last_report {
                        ui.collapsing("Per-install results", |ui| {
                            for result in &report.results {
                                ui.label(format!("{:?}: {} · {}", result.state, result.install_directory.display(), result.message));
                                if let Some(backup) = &result.recovery_backup {
                                    ui.label(format!("Recovery backup retained at {}", backup.display()));
                                }
                            }
                        });
                    }
                }
            }
        });

        match self.active_tab {
            AppTab::Assets => self.asset_ui(ctx),
            AppTab::Database => self.database_ui(ctx),
        }
        self.multi_install_artwork_dialog(ctx);
    }
}

impl AuroraApp {
    fn asset_ui(&mut self, ctx: &egui::Context) {
        egui::CentralPanel::default().show(ctx, |ui| {
            ui.horizontal_wrapped(|ui| {
                let open_asset = ui.button("Open .asset");
                #[cfg(test)]
                self.record_ui_test_response("asset.open", &open_asset);
                if open_asset.clicked() {
                    if let Some(path) = rfd::FileDialog::new()
                        .add_filter("Aurora asset", &["asset"])
                        .pick_file()
                    {
                        self.open_asset(path, ctx);
                    }
                }
                let import_image =
                    ui.add_enabled(self.asset.is_some(), egui::Button::new("Import image"));
                #[cfg(test)]
                self.record_ui_test_response("asset.import", &import_image);
                if import_image.clicked() {
                    self.import_image(ctx);
                }
                let save_copy =
                    ui.add_enabled(self.asset.is_some(), egui::Button::new("Save copy"));
                #[cfg(test)]
                self.record_ui_test_response("asset.save_copy", &save_copy);
                if save_copy.clicked() {
                    self.save_asset_copy();
                }
            });
            ui.separator();
            ui.horizontal(|ui| {
                let slot_label = ui.label("Artwork slot:");
                let slot_combo = egui::ComboBox::from_id_salt("asset-slot")
                    .selected_text(self.selected_slot.label())
                    .show_ui(ui, |ui| {
                        for slot in ArtworkSlot::all() {
                            let response =
                                ui.selectable_value(&mut self.selected_slot, slot, slot.label());
                            #[cfg(test)]
                            if slot == ArtworkSlot::Background {
                                self.record_ui_test_response("asset.slot.background", &response);
                            }
                            if response.changed() {
                                self.asset_generation = self.asset_generation.wrapping_add(1);
                                self.refresh_preview(ctx);
                            }
                        }
                    });
                let _slot_combo_response = slot_combo.response.labelled_by(slot_label.id);
                #[cfg(test)]
                self.record_ui_test_response("asset.slot.combo", &_slot_combo_response);
            });
            ui.horizontal(|ui| {
                ui.label("Encoding:");
                ui.selectable_value(
                    &mut self.compression,
                    ImageCompression::Bc3,
                    "BC3 compressed",
                );
                ui.selectable_value(
                    &mut self.compression,
                    ImageCompression::Argb,
                    "Uncompressed ARGB",
                );
            });
            ui.checkbox(
                &mut self.auto_resize_cover,
                "Auto-resize cover art to 900×600",
            );
            ui.label(&self.status);
            ui.separator();
            if let Some(preview) = &self.preview {
                let available = ui.available_size();
                let image_size = preview.size_vec2();
                let scale = (available.x / image_size.x)
                    .min((available.y - 32.0).max(1.0) / image_size.y)
                    .min(1.0);
                ui.image((preview.id(), image_size * scale));
            } else {
                ui.centered_and_justified(|ui| {
                    ui.label("Select an asset slot containing an image to preview it.")
                });
            }
            ui.separator();
            ui.heading("Online artwork");
            ui.horizontal(|ui| {
                let title_id_label = ui.label("Title ID");
                ui.text_edit_singleline(&mut self.title_id)
                    .labelled_by(title_id_label.id);
                let x360db_lookup = ui.button("Look up x360db");
                #[cfg(test)]
                self.record_ui_test_response("asset.x360db_lookup", &x360db_lookup);
                if x360db_lookup.clicked() {
                    self.start_online_lookup();
                }
            });
            if let Some(info) = self
                .game_info
                .as_ref()
                .filter(|info| info.title_id.eq_ignore_ascii_case(self.title_id.trim()))
            {
                ui.label(format!(
                    "{} · {}",
                    info.title.as_deref().unwrap_or("Unknown title"),
                    info.title_id
                ));
                ui.horizontal_wrapped(|ui| {
                    if ui.button("Download boxart").clicked() {
                        self.start_artwork_download(ArtworkKind::Boxart);
                    }
                    if ui.button("Download background").clicked() {
                        self.start_artwork_download(ArtworkKind::Background);
                    }
                    if ui.button("Download banner").clicked() {
                        self.start_artwork_download(ArtworkKind::Banner);
                    }
                    if ui.button("Download x360db icon").clicked() {
                        self.start_artwork_download(ArtworkKind::Icon);
                    }
                    if ui.button("Download XboxUnity icon").clicked() {
                        self.start_xboxunity_icon_download();
                    }
                });
            }
            ui.separator();
            ui.heading("IGDB screenshots");
            ui.horizontal(|ui| {
                let game_name_label = ui.label("Game name");
                ui.text_edit_singleline(&mut self.igdb_game_name)
                    .labelled_by(game_name_label.id);
            });
            ui.horizontal(|ui| {
                let client_id_label = ui.label("Twitch Client ID");
                ui.text_edit_singleline(&mut self.igdb_client_id)
                    .labelled_by(client_id_label.id);
            });
            ui.horizontal(|ui| {
                let client_secret_label = ui.label("Client Secret");
                ui.add(egui::TextEdit::singleline(&mut self.igdb_client_secret).password(true))
                    .labelled_by(client_secret_label.id);
                if ui.button("Search IGDB").clicked() {
                    self.start_igdb_search();
                }
            });
            let igdb_results_match =
                self.igdb_result_game_name.as_deref().is_some_and(|name| {
                    name.trim().eq_ignore_ascii_case(self.igdb_game_name.trim())
                }) && self
                    .igdb_result_title_id
                    .as_deref()
                    .is_some_and(|id| id.trim().eq_ignore_ascii_case(self.title_id.trim()));
            if igdb_results_match && !self.igdb_screenshots.is_empty() {
                egui::ComboBox::from_id_salt("igdb-screenshot")
                    .selected_text(
                        self.igdb_screenshots
                            .get(self.igdb_selected)
                            .map(String::as_str)
                            .unwrap_or("Select screenshot"),
                    )
                    .show_ui(ui, |ui| {
                        for (index, image_id) in self.igdb_screenshots.iter().enumerate() {
                            ui.selectable_value(&mut self.igdb_selected, index, image_id);
                        }
                    });
                if ui
                    .button("Download selected screenshot into asset slot")
                    .clicked()
                {
                    self.start_igdb_download();
                }
            }
            if self.online_rx.is_some() && ui.button("Request cancellation").clicked() {
                if let Some(cancel) = &self.online_cancel {
                    cancel.store(true, Ordering::Release);
                }
                self.online_status =
                    "Cancellation requested. Waiting for the active network operation to finish."
                        .into();
            }
            ui.label(&self.online_status);
        });
    }

    fn database_ui(&mut self, _ctx: &egui::Context) {
        egui::CentralPanel::default().show(_ctx, |ui| {
            ui.horizontal(|ui| {
                let open_database = ui.button("Open content.db");
                #[cfg(test)]
                self.record_ui_test_response("database.open", &open_database);
                if open_database.clicked() {
                    if let Some(path) = rfd::FileDialog::new().add_filter("SQLite database", &["db", "sqlite", "sqlite3"]).pick_file() { self.open_database(path); }
                }
                if !self.table_names.is_empty() {
                    let previous = self.selected_table.clone();
                    egui::ComboBox::from_id_salt("database-table").selected_text(&self.selected_table).show_ui(ui, |ui| {
                        for table in &self.table_names { ui.selectable_value(&mut self.selected_table, table.clone(), table); }
                    });
                    if previous != self.selected_table {
                        if self.table_has_unsaved_edits() {
                            self.selected_table = previous;
                            self.db_status = "Save the current table edits before selecting another table. Your edits were kept.".into();
                        } else {
                            self.table_offset = 0;
                            self.refresh_database_page();
                        }
                    }
                }
            });
            ui.label(&self.db_status);
            let page_total = self.table_page.as_ref().map(|page| page.total_rows).unwrap_or(0);
            let page_len = self.table_page.as_ref().map(|page| page.rows.len()).unwrap_or(0);
            let last_row = self.table_offset + page_len as u64;
            let mut page_changed = false;
            if self.table_page.is_some() {
                ui.horizontal(|ui| {
                    let first = if page_len == 0 { 0 } else { self.table_offset + 1 };
                    ui.label(format!("Rows {first}-{last_row} of {page_total}"));
                    if ui.add_enabled(self.table_offset > 0 && !self.table_has_unsaved_edits(), egui::Button::new("Previous")).clicked() {
                        self.table_offset = self.table_offset.saturating_sub(100);
                        page_changed = true;
                    }
                    if ui.add_enabled(last_row < page_total && !self.table_has_unsaved_edits(), egui::Button::new("Next")).clicked() {
                        self.table_offset = self.table_offset.saturating_add(100);
                        page_changed = true;
                    }
                });
            }
            if page_changed { self.refresh_database_page(); }
            let has_unsaved_edits = self.table_has_unsaved_edits();
            let mut save_table_clicked = false;
            let mut discard_table_clicked = false;
            if let Some(page) = &mut self.table_page {
                egui::ScrollArea::both().show(ui, |ui| {
                    egui::Grid::new("db-grid").striped(true).show(ui, |ui| {
                        for column in &page.columns { ui.strong(column); }
                        ui.end_row();
                        for (row, blob_row) in page.rows.iter_mut().zip(&page.blob_cells) {
                            for (value, is_blob) in row.iter_mut().zip(blob_row) {
                                if *is_blob {
                                    ui.label(value.as_deref().unwrap_or("BLOB"));
                                    continue;
                                }
                                ui.horizontal(|ui| {
                                    let mut is_null = value.is_none();
                                    if ui.checkbox(&mut is_null, "NULL").changed() {
                                        *value = if is_null { None } else { Some(String::new()) };
                                    }
                                    if let Some(text) = value {
                                        ui.add_sized([100.0, 24.0], egui::TextEdit::singleline(text));
                                    } else {
                                        ui.label("SQL NULL");
                                    }
                                });
                            }
                            ui.end_row();
                        }
                    });
                });
                ui.horizontal(|ui| {
                    save_table_clicked = ui.button("Save table cell edits").clicked();
                    if has_unsaved_edits {
                        discard_table_clicked = ui.button("Discard edits and reload from database").clicked();
                    }
                });
            }
            if discard_table_clicked {
                // Reset to the last loaded snapshot first so refresh_database_page does not
                // mistake the intentional discard for another unsaved edit.
                self.table_page = self.original_table_page.clone();
                self.refresh_database_page();
                self.db_status = "Unsaved table edits were discarded. The page was reloaded from the database.".into();
            }
            if save_table_clicked {
                if let (Some(original), Some(current), Some(path)) = (
                    self.original_table_page.clone(), self.table_page.clone(), self.database_path.clone()
                ) {
                    let backup_path = unique_database_backup_path(&path);
                    let backup_result = self.database.as_ref().expect("database is open").backup_to(&backup_path);
                    match backup_result {
                        Ok(()) => {
                            let save_result = self.database.as_mut().expect("database is open")
                                .save_changes(&self.selected_table, &original, &current);
                            match save_result {
                                Ok(count) => {
                                    self.db_status = format!("Saved {count} changed row(s). Backup: {}.", backup_path.display());
                                    self.original_table_page = self.table_page.clone();
                                    self.refresh_database_page();
                                }
                                Err(error) => self.db_status = format!("Save failed. Backup remains at {}. {error}", backup_path.display()),
                            }
                        }
                        Err(error) => self.db_status = format!("Backup failed. No changes were saved: {error}"),
                    }
                }
            }
            ui.separator();
            ui.heading("Update game metadata");
            let mut metadata_changed = false;
            ui.horizontal(|ui| {
                ui.label("Title ID");
                metadata_changed |= ui.text_edit_singleline(&mut self.title_id).changed();
                if ui.button("Look up online metadata").clicked() { self.start_online_lookup(); }
            });
            if let Some(info) = self.game_info.as_ref()
                .filter(|info| info.title_id.eq_ignore_ascii_case(self.title_id.trim())) {
                ui.label(format!("Online result: {}", info.title.as_deref().unwrap_or(&info.title_id)));
                if ui.button("Load online result into fields").clicked() {
                    self.metadata = GameMetadata {
                        title_name: info.title.clone(), description: info.description.clone(),
                        publisher: info.publisher.clone(), developer: info.developer.clone(),
                        release_date: info.release_date.clone(),
                    };
                    self.metadata_preview.clear();
                }
            }
            ui.horizontal(|ui| { ui.label("Title"); metadata_changed |= ui.text_edit_singleline(self.metadata.title_name.get_or_insert_with(String::new)).changed(); });
            ui.horizontal(|ui| { ui.label("Publisher"); metadata_changed |= ui.text_edit_singleline(self.metadata.publisher.get_or_insert_with(String::new)).changed(); });
            ui.horizontal(|ui| { ui.label("Developer"); metadata_changed |= ui.text_edit_singleline(self.metadata.developer.get_or_insert_with(String::new)).changed(); });
            ui.horizontal(|ui| { ui.label("Release date"); metadata_changed |= ui.text_edit_singleline(self.metadata.release_date.get_or_insert_with(String::new)).changed(); });
            ui.label("Description");
            metadata_changed |= ui.text_edit_multiline(self.metadata.description.get_or_insert_with(String::new)).changed();
            if metadata_changed { self.metadata_preview.clear(); }
            let preview_database = ui.add_enabled(self.database.is_some(), egui::Button::new("Preview database changes"));
            #[cfg(test)]
            self.record_ui_test_response("database.preview", &preview_database);
            if preview_database.clicked() {
                if let Some(database) = &self.database {
                    match database.preview_metadata(&self.title_id, &self.metadata) {
                        Ok(changes) => {
                            self.db_status = if changes.is_empty() { "No metadata changes found. Confirm the Title ID and existing rows.".into() } else { format!("{} metadata field(s) would change: {}", changes.len(), changes.iter().map(|c| format!("{} row {}: {} {:?} → {}", c.table, c.row_id, c.field, c.old_value, c.new_value)).collect::<Vec<_>>().join(" | ")) };
                            self.metadata_preview = changes;
                        }
                        Err(error) => { self.metadata_preview.clear(); self.db_status = error.to_string(); }
                    }
                }
            }
            let apply_metadata = ui.add_enabled(self.database.is_some() && !self.metadata_preview.is_empty(), egui::Button::new("Back up and apply changes"));
            #[cfg(test)]
            self.record_ui_test_response("database.apply_metadata", &apply_metadata);
            if apply_metadata.clicked() {
                if let Some(path) = self.database_path.clone() {
                    let backup_path = unique_database_backup_path(&path);
                    let backup_result = self.database.as_ref().expect("database is open").backup_to(&backup_path);
                    match backup_result {
                        Ok(()) => {
                            let update_result = self.database.as_mut().expect("database is open")
                                .apply_metadata(&self.title_id, &self.metadata);
                            match update_result {
                                Ok(count) => {
                                    self.db_status = format!("Updated {count} row(s). Backup saved to {}.", backup_path.display());
                                    self.metadata_preview.clear();
                                    self.refresh_database_page();
                                }
                                Err(error) => self.db_status = format!("Database update failed. Backup remains at {}. {error}", backup_path.display()),
                            }
                        }
                        Err(error) => self.db_status = format!("Backup failed. No database changes were made: {error}"),
                    }
                }
            }
        });
    }
}

fn artwork_result_is_current(
    request_generation: u64,
    current_generation: u64,
    request_title_id: &str,
    current_title_id: &str,
    request_game_name: Option<&str>,
    current_game_name: &str,
) -> bool {
    request_generation == current_generation
        && request_title_id
            .trim()
            .eq_ignore_ascii_case(current_title_id.trim())
        && request_game_name
            .is_none_or(|name| name.trim().eq_ignore_ascii_case(current_game_name.trim()))
}

fn artwork_kind_for_slot(index: usize) -> Option<ArtworkAssetKind> {
    match index {
        0 | 1 => Some(ArtworkAssetKind::IconBanner),
        2 => Some(ArtworkAssetKind::Cover),
        4 => Some(ArtworkAssetKind::Background),
        5..=24 => Some(ArtworkAssetKind::Screenshots),
        _ => None,
    }
}

fn same_existing_file(source: &Path, destination: &Path) -> bool {
    match (
        std::fs::canonicalize(source),
        std::fs::canonicalize(destination),
    ) {
        (Ok(source), Ok(destination)) => source == destination,
        _ => source == destination,
    }
}

static TEMP_FILE_SEQUENCE: AtomicU64 = AtomicU64::new(0);

fn create_temp_asset_file(destination: &Path) -> std::io::Result<(PathBuf, std::fs::File)> {
    let parent = destination
        .parent()
        .filter(|parent| !parent.as_os_str().is_empty())
        .unwrap_or_else(|| Path::new("."));
    for _ in 0..100 {
        let sequence = TEMP_FILE_SEQUENCE.fetch_add(1, Ordering::Relaxed);
        let temp_path = parent.join(format!(".aurorix-{}-{sequence}.tmp", std::process::id()));
        match std::fs::OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(&temp_path)
        {
            Ok(file) => return Ok((temp_path, file)),
            Err(error) if error.kind() == std::io::ErrorKind::AlreadyExists => continue,
            Err(error) => return Err(error),
        }
    }

    Err(std::io::Error::new(
        std::io::ErrorKind::AlreadyExists,
        "could not allocate a unique temporary asset file",
    ))
}

#[cfg(windows)]
fn replace_file(source: &Path, destination: &Path) -> std::io::Result<()> {
    use std::os::windows::ffi::OsStrExt;

    const MOVEFILE_REPLACE_EXISTING: u32 = 0x1;
    const MOVEFILE_WRITE_THROUGH: u32 = 0x8;

    let source_wide = source
        .as_os_str()
        .encode_wide()
        .chain(std::iter::once(0))
        .collect::<Vec<_>>();
    let destination_wide = destination
        .as_os_str()
        .encode_wide()
        .chain(std::iter::once(0))
        .collect::<Vec<_>>();

    #[link(name = "Kernel32")]
    extern "system" {
        fn MoveFileExW(existing_name: *const u16, new_name: *const u16, flags: u32) -> i32;
    }

    let succeeded = unsafe {
        MoveFileExW(
            source_wide.as_ptr(),
            destination_wide.as_ptr(),
            MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH,
        )
    };
    if succeeded == 0 {
        Err(std::io::Error::last_os_error())
    } else {
        Ok(())
    }
}

#[cfg(not(windows))]
fn replace_file(source: &Path, destination: &Path) -> std::io::Result<()> {
    std::fs::rename(source, destination)
}

/// Creates a unique backup file next to the destination. The file is reserved with
/// create_new so an earlier recovery point is never overwritten.
fn create_temp_backup_file(destination: &Path) -> io::Result<(PathBuf, std::fs::File)> {
    let parent = destination
        .parent()
        .filter(|parent| !parent.as_os_str().is_empty())
        .unwrap_or_else(|| Path::new("."));
    for _ in 0..100 {
        let sequence = TEMP_FILE_SEQUENCE.fetch_add(1, Ordering::Relaxed);
        let backup_path = parent.join(format!(
            ".aurorix-backup-{}-{sequence}.bak",
            std::process::id()
        ));
        match std::fs::OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(&backup_path)
        {
            Ok(file) => return Ok((backup_path, file)),
            Err(error) if error.kind() == io::ErrorKind::AlreadyExists => continue,
            Err(error) => return Err(error),
        }
    }
    Err(io::Error::new(
        io::ErrorKind::AlreadyExists,
        "could not allocate a unique asset backup file",
    ))
}

fn files_are_identical(left: &Path, right: &Path) -> io::Result<bool> {
    let left_file = std::fs::File::open(left)?;
    let right_file = std::fs::File::open(right)?;
    if left_file.metadata()?.len() != right_file.metadata()?.len() {
        return Ok(false);
    }
    let mut left_reader = io::BufReader::new(left_file);
    let mut right_reader = io::BufReader::new(right_file);
    let mut left_buffer = [0u8; 64 * 1024];
    let mut right_buffer = [0u8; 64 * 1024];
    loop {
        let left_count = left_reader.read(&mut left_buffer)?;
        let right_count = right_reader.read(&mut right_buffer)?;
        if left_count != right_count || left_buffer[..left_count] != right_buffer[..right_count] {
            return Ok(false);
        }
        if left_count == 0 {
            return Ok(true);
        }
    }
}

/// Writes an asset copy without touching the loaded source. Existing destinations are
/// backed up before the atomic replacement, and destination changes during staging abort
/// the write. The writer callback makes interrupted-write behavior testable.
fn atomic_save_asset_copy<F>(
    source: Option<&Path>,
    destination: &Path,
    writer: F,
) -> std::result::Result<Option<PathBuf>, String>
where
    F: FnOnce(&mut std::fs::File) -> std::result::Result<(), String>,
{
    if source.is_some_and(|source| same_existing_file(source, destination)) {
        return Err("saving over the original asset is disabled".into());
    }

    let parent = destination
        .parent()
        .filter(|parent| !parent.as_os_str().is_empty())
        .unwrap_or_else(|| Path::new("."));
    if !parent.is_dir() {
        return Err(format!(
            "destination folder does not exist or is not a directory: {}",
            parent.display()
        ));
    }

    let destination_exists = match std::fs::symlink_metadata(destination) {
        Ok(metadata) => {
            if metadata.file_type().is_symlink() {
                return Err("refusing to replace a symbolic link destination".into());
            }
            if !metadata.is_file() {
                return Err("destination exists but is not a regular file".into());
            }
            if metadata.permissions().readonly() {
                return Err("destination is read-only".into());
            }
            true
        }
        Err(error) if error.kind() == io::ErrorKind::NotFound => false,
        Err(error) => return Err(format!("cannot inspect destination: {error}")),
    };

    // Snapshot the existing destination before staging starts. Comparing against this
    // backup after the writer finishes detects edits made while the copy is being built.
    let backup_path = if destination_exists {
        let (backup_path, mut backup_file) = create_temp_backup_file(destination)
            .map_err(|error| format!("cannot create destination recovery copy: {error}"))?;
        let backup_result = (|| -> io::Result<()> {
            let mut original = std::fs::File::open(destination)?;
            io::copy(&mut original, &mut backup_file)?;
            backup_file.flush()?;
            backup_file.sync_all()
        })();
        drop(backup_file);
        if let Err(error) = backup_result {
            let _ = std::fs::remove_file(&backup_path);
            return Err(format!("cannot back up the existing destination: {error}"));
        }
        Some(backup_path)
    } else {
        None
    };

    let (temp_path, mut temp_file) = match create_temp_asset_file(destination) {
        Ok(created) => created,
        Err(error) => {
            if let Some(backup) = &backup_path {
                let _ = std::fs::remove_file(backup);
            }
            return Err(format!("cannot create temporary asset file: {error}"));
        }
    };
    let write_result = writer(&mut temp_file)
        .and_then(|()| temp_file.flush().map_err(|error| error.to_string()))
        .and_then(|()| temp_file.sync_all().map_err(|error| error.to_string()));
    drop(temp_file);
    if let Err(error) = write_result {
        let _ = std::fs::remove_file(&temp_path);
        if let Some(backup) = &backup_path {
            let _ = std::fs::remove_file(backup);
        }
        return Err(format!(
            "could not finish writing the temporary asset: {error}"
        ));
    }

    let unchanged = match &backup_path {
        Some(backup) => {
            let current_metadata = match std::fs::symlink_metadata(destination) {
                Ok(metadata) => metadata,
                Err(error) => {
                    let _ = std::fs::remove_file(&temp_path);
                    return Err(format!("cannot recheck destination: {error}"));
                }
            };
            if current_metadata.file_type().is_symlink()
                || !current_metadata.is_file()
                || current_metadata.permissions().readonly()
            {
                let _ = std::fs::remove_file(&temp_path);
                return Err(
                    "destination became a symbolic link, non-regular file, or read-only while the copy was staged"
                        .into(),
                );
            }
            match files_are_identical(destination, backup) {
                Ok(equal) => equal,
                Err(error) => {
                    let _ = std::fs::remove_file(&temp_path);
                    return Err(format!(
                        "cannot verify the destination against its recovery copy {}: {error}",
                        backup.display()
                    ));
                }
            }
        }
        None => match std::fs::symlink_metadata(destination) {
            Ok(_) => false,
            Err(error) if error.kind() == io::ErrorKind::NotFound => true,
            Err(error) => {
                let _ = std::fs::remove_file(&temp_path);
                return Err(format!("cannot recheck destination: {error}"));
            }
        },
    };
    if !unchanged {
        let _ = std::fs::remove_file(&temp_path);
        return Err(match &backup_path {
            Some(backup) => format!(
                "destination changed while the copy was staged. Recovery copy retained at {}",
                backup.display()
            ),
            None => "destination appeared while the copy was staged. No files were changed.".into(),
        });
    }

    match replace_file(&temp_path, destination) {
        Ok(()) => Ok(backup_path),
        Err(error) => {
            let _ = std::fs::remove_file(&temp_path);
            Err(match &backup_path {
                Some(backup) => format!(
                    "atomic replacement failed: {error}. Recovery copy retained at {}",
                    backup.display()
                ),
                None => format!("atomic replacement failed: {error}"),
            })
        }
    }
}

fn main() -> eframe::Result<()> {
    eframe::run_native(
        "Aurora Asset Tool",
        eframe::NativeOptions::default(),
        Box::new(|_cc| Ok(Box::new(AuroraApp::new()))),
    )
}

#[cfg(test)]
mod game_data_app_tests {
    use super::AuroraApp;
    use std::{
        fs,
        path::PathBuf,
        sync::atomic::{AtomicU64, Ordering},
    };

    static NEXT_TEST_DIRECTORY: AtomicU64 = AtomicU64::new(0);

    fn test_directory() -> PathBuf {
        let unique = NEXT_TEST_DIRECTORY.fetch_add(1, Ordering::Relaxed);
        let path = std::env::temp_dir().join(format!(
            "aurorix-gamedata-app-{}-{unique}",
            std::process::id()
        ));
        fs::create_dir(&path).unwrap();
        path
    }

    #[test]
    fn selecting_and_rescanning_a_folder_updates_the_visible_game_state() {
        let root = test_directory();
        let mut app = AuroraApp::default();

        app.set_game_data_path(root.clone());
        assert_eq!(app.game_data_status, "Selected folder is empty.");

        fs::create_dir(root.join("4D5307E6_00000001")).unwrap();
        app.rescan_game_data();

        assert_eq!(app.game_data_entries.len(), 1);
        assert_eq!(app.game_data_entries[0].title_id, "4D5307E6");
        assert_eq!(app.game_data_status, "1 game(s) found.");

        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn invalid_selection_clears_stale_game_entries_and_reports_the_path() {
        let root = test_directory();
        fs::create_dir(root.join("4D5307E6_00000001")).unwrap();
        let mut app = AuroraApp::default();

        app.set_game_data_path(root.clone());
        assert_eq!(app.game_data_entries.len(), 1);

        app.set_game_data_path(root.join("removed"));
        assert!(app.game_data_status.contains("missing or inaccessible"));
        assert!(app.game_data_entries.is_empty());

        fs::remove_dir_all(root).unwrap();
    }
    #[test]
    fn resolved_game_titles_sort_case_insensitively_with_title_id_tiebreaking() {
        let mut app = AuroraApp::default();
        app.game_data_entries = vec![
            aurora_core::game_data::GameDataEntry {
                title_id: "00000002".into(),
                install_directories: vec![PathBuf::from("second")],
            },
            aurora_core::game_data::GameDataEntry {
                title_id: "00000001".into(),
                install_directories: vec![PathBuf::from("first")],
            },
            aurora_core::game_data::GameDataEntry {
                title_id: "00000003".into(),
                install_directories: Vec::new(),
            },
        ];
        app.game_data_names.insert("00000002".into(), "halo".into());
        app.game_data_names.insert("00000001".into(), "Halo".into());

        let sorted = app.sorted_game_data_titles();
        assert_eq!(
            sorted
                .iter()
                .map(|entry| entry.1.as_str())
                .collect::<Vec<_>>(),
            vec!["00000001", "00000002", "00000003"]
        );
        assert_eq!(sorted[2].0, "Unknown Title (00000003)");
    }
}

#[cfg(test)]
mod save_copy_path_tests {
    use super::same_existing_file;
    use std::{
        fs,
        sync::atomic::{AtomicU64, Ordering},
    };

    static NEXT_TEST_DIRECTORY: AtomicU64 = AtomicU64::new(0);

    fn test_directory() -> std::path::PathBuf {
        let unique = NEXT_TEST_DIRECTORY.fetch_add(1, Ordering::Relaxed);
        let directory = std::env::temp_dir().join(format!(
            "aurorix-save-copy-path-{}-{unique}",
            std::process::id()
        ));
        fs::create_dir(&directory).unwrap();
        directory
    }

    #[test]
    fn rejects_the_original_asset_path() {
        let directory = test_directory();
        let source = directory.join("original.asset");
        fs::write(&source, b"original").unwrap();

        assert!(same_existing_file(&source, &source));

        fs::remove_dir_all(directory).unwrap();
    }

    #[test]
    fn rejects_a_normalized_alias_of_the_original_path() {
        let directory = test_directory();
        let source = directory.join("original.asset");
        fs::write(&source, b"original").unwrap();
        let alias = directory.join(".").join("original.asset");

        assert!(same_existing_file(&source, &alias));

        fs::remove_dir_all(directory).unwrap();
    }

    #[test]
    fn allows_a_different_copy_destination() {
        let directory = test_directory();
        let source = directory.join("original.asset");
        let destination = directory.join("copy.asset");
        fs::write(&source, b"original").unwrap();

        assert!(!same_existing_file(&source, &destination));

        fs::remove_dir_all(directory).unwrap();
    }
}

#[cfg(test)]
mod database_backup_path_tests {
    use super::unique_database_backup_path;

    #[test]
    fn each_database_write_gets_a_new_backup_path() {
        let root = std::env::temp_dir().join(format!(
            "aurorix-database-backup-path-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        std::fs::create_dir_all(&root).unwrap();
        let database = root.join("content.db");

        let first = unique_database_backup_path(&database);
        std::fs::write(&first, b"previous recovery point").unwrap();
        let second = unique_database_backup_path(&database);

        assert_ne!(first, second);
        assert_eq!(std::fs::read(&first).unwrap(), b"previous recovery point");
        assert!(!second.exists());

        std::fs::remove_dir_all(root).unwrap();
    }
}

#[cfg(test)]
mod online_poll_tests {
    use super::AuroraApp;
    use std::{sync::mpsc, time::Duration};

    #[test]
    fn pending_online_request_schedules_a_repaint() {
        let mut app = AuroraApp::default();
        let (_sender, receiver) = mpsc::channel();
        app.online_rx = Some(receiver);

        let context = eframe::egui::Context::default();
        let output = context.run(eframe::egui::RawInput::default(), |context| {
            app.poll_online(context);
        });
        let repaint_delay = output
            .viewport_output
            .get(&eframe::egui::ViewportId::ROOT)
            .expect("root viewport output")
            .repaint_delay;

        assert!(repaint_delay <= Duration::from_millis(50));
    }
}

#[cfg(test)]
mod online_cancellation_tests {
    use super::{run_online_operation, OnlineResult};
    use std::sync::{atomic::AtomicBool, Arc};

    #[test]
    fn cancellation_before_start_skips_the_network_operation() {
        let cancelled = Arc::new(AtomicBool::new(true));
        let called = std::cell::Cell::new(false);

        let result = run_online_operation(Arc::clone(&cancelled), |_| {
            called.set(true);
            Ok(OnlineResult::IgdbScreenshots(
                Vec::new(),
                String::new(),
                String::new(),
            ))
        });

        assert!(matches!(result, Err(error) if error.contains("cancelled before it started")));
        assert!(!called.get());
    }

    #[test]
    fn cancellation_during_operation_discards_its_result() {
        let cancelled = Arc::new(AtomicBool::new(false));

        let result = run_online_operation(Arc::clone(&cancelled), |token| {
            token.cancel();
            Ok(OnlineResult::IgdbScreenshots(
                Vec::new(),
                String::new(),
                String::new(),
            ))
        });

        assert!(
            matches!(result, Err(error) if error.contains("active network operation has finished"))
        );
    }

    #[test]
    fn uncancelled_operation_returns_its_result() {
        let cancelled = Arc::new(AtomicBool::new(false));

        let result = run_online_operation(Arc::clone(&cancelled), |_| {
            Ok(OnlineResult::IgdbScreenshots(
                vec!["shot".into()],
                "Game".into(),
                "12345678".into(),
            ))
        });

        assert!(
            matches!(result, Ok(OnlineResult::IgdbScreenshots(ids, _, _)) if ids == vec!["shot"])
        );
    }
}

#[cfg(test)]
mod metadata_preview_tests {
    use super::AuroraApp;
    use aurora_core::database::MetadataChange;

    #[test]
    fn overlapping_online_requests_are_rejected_without_replacing_the_receiver() {
        let mut app = AuroraApp::default();
        let (sender, receiver) = std::sync::mpsc::channel();
        app.online_rx = Some(receiver);

        assert!(app.block_if_online_request_running());
        assert!(app.online_rx.is_some());
        assert_eq!(
            app.online_status,
            "An online request is already running. Wait for it to finish."
        );

        drop(sender);
    }

    #[test]
    fn online_request_guard_allows_a_request_when_idle() {
        let mut app = AuroraApp::default();
        assert!(!app.block_if_online_request_running());
        assert!(app.online_rx.is_none());
    }

    #[test]
    fn invalidating_preview_removes_changes_from_the_previous_context() {
        let mut app = AuroraApp::default();
        app.metadata_preview.push(MetadataChange {
            table: "ContentItems".into(),
            row_id: 1,
            field: "TitleName".into(),
            old_value: Some("Old".into()),
            new_value: "New".into(),
        });

        app.clear_metadata_preview();

        assert!(app.metadata_preview.is_empty());
    }
}

#[cfg(test)]
mod file_replace_tests {
    use super::replace_file;

    #[test]
    fn replaces_an_existing_destination() {
        let root = std::env::temp_dir().join(format!(
            "aurorix-file-replace-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        std::fs::create_dir_all(&root).unwrap();
        let source = root.join("asset.tmp");
        let destination = root.join("asset.asset");
        std::fs::write(&source, b"new asset").unwrap();
        std::fs::write(&destination, b"old asset").unwrap();

        replace_file(&source, &destination).unwrap();

        assert_eq!(std::fs::read(&destination).unwrap(), b"new asset");
        assert!(!source.exists());
        std::fs::remove_dir_all(root).unwrap();
    }
}

#[cfg(test)]
mod artwork_result_tests {
    use super::artwork_result_is_current;

    #[test]
    fn accepts_result_for_same_asset_and_title_id() {
        assert!(artwork_result_is_current(
            4,
            4,
            " 4D5307E6 ",
            " 4d5307e6 ",
            None,
            ""
        ));
    }

    #[test]
    fn rejects_result_for_replaced_asset() {
        assert!(!artwork_result_is_current(
            4, 5, "4D5307E6", "4D5307E6", None, ""
        ));
    }

    #[test]
    fn rejects_result_after_artwork_slot_selection_invalidates_generation() {
        assert!(!artwork_result_is_current(
            7, 8, "4D5307E6", "4D5307E6", None, ""
        ));
    }

    #[test]
    fn rejects_result_for_changed_title_id() {
        assert!(!artwork_result_is_current(
            4, 4, "4D5307E6", "4D5307E7", None, ""
        ));
    }

    #[test]
    fn rejects_igdb_result_for_changed_game_name() {
        assert!(!artwork_result_is_current(
            4,
            4,
            "4D5307E6",
            "4D5307E6",
            Some("Halo 2"),
            "Halo 3"
        ));
    }
}

#[cfg(test)]
mod tests {
    use crate::{create_temp_asset_file, replace_file};
    use std::{
        fs,
        io::Write,
        time::{SystemTime, UNIX_EPOCH},
    };

    fn test_paths() -> (std::path::PathBuf, std::path::PathBuf) {
        static NEXT_TEST_DIRECTORY: std::sync::atomic::AtomicU64 =
            std::sync::atomic::AtomicU64::new(0);
        let unique = NEXT_TEST_DIRECTORY.fetch_add(1, std::sync::atomic::Ordering::Relaxed);
        let directory = std::env::temp_dir().join(format!(
            "aurorix-replace-file-{}-{unique}",
            std::process::id()
        ));
        fs::create_dir(&directory).expect("create test directory");
        (
            directory.join("source.tmp"),
            directory.join("destination.asset"),
        )
    }

    #[test]
    fn replace_file_overwrites_existing_destination() {
        let (source, destination) = test_paths();
        fs::write(&source, b"new asset").expect("write source");
        fs::write(&destination, b"old asset").expect("write existing destination");

        let result = replace_file(&source, &destination);

        assert!(result.is_ok(), "replace should succeed: {result:?}");
        assert_eq!(
            fs::read(&destination).expect("read destination"),
            b"new asset"
        );
        assert!(!source.exists(), "source should be moved");
        fs::remove_dir_all(destination.parent().expect("test directory")).expect("cleanup");
    }

    #[test]
    fn temp_asset_files_do_not_overwrite_existing_temp_files() {
        let directory = std::env::temp_dir().join(format!(
            "aurorix-temp-asset-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        std::fs::create_dir_all(&directory).unwrap();
        let destination = directory.join("game.asset");

        let (first_path, mut first_file) = create_temp_asset_file(&destination).unwrap();
        first_file.write_all(b"keep this temporary file").unwrap();
        first_file.sync_all().unwrap();
        drop(first_file);

        let (second_path, second_file) = create_temp_asset_file(&destination).unwrap();
        drop(second_file);

        assert_ne!(first_path, second_path);
        assert_eq!(
            std::fs::read(&first_path).unwrap(),
            b"keep this temporary file"
        );

        std::fs::remove_dir_all(directory).unwrap();
    }

    #[test]
    fn replace_file_creates_missing_destination() {
        let (source, destination) = test_paths();
        fs::write(&source, b"new asset").expect("write source");

        let result = replace_file(&source, &destination);

        assert!(result.is_ok(), "move should succeed: {result:?}");
        assert_eq!(
            fs::read(&destination).expect("read destination"),
            b"new asset"
        );
        assert!(!source.exists(), "source should be moved");
        fs::remove_dir_all(destination.parent().expect("test directory")).expect("cleanup");
    }
}

#[cfg(test)]
mod save_copy_safety_tests {
    use super::atomic_save_asset_copy;
    use std::{
        io::Write,
        path::{Path, PathBuf},
        time::{SystemTime, UNIX_EPOCH},
    };

    struct TestDirectory(PathBuf);

    impl TestDirectory {
        fn new() -> Self {
            let nonce = SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .unwrap()
                .as_nanos();
            let path = std::env::temp_dir()
                .join(format!("aurorix-save-copy-{}-{nonce}", std::process::id()));
            std::fs::create_dir_all(&path).unwrap();
            Self(path)
        }

        fn path(&self) -> &Path {
            &self.0
        }
    }

    impl Drop for TestDirectory {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn overwriting_a_destination_keeps_a_unique_byte_exact_backup_and_preserves_source() {
        let root = TestDirectory::new();
        let source = root.path().join("source.asset");
        let destination = root.path().join("destination.asset");
        std::fs::write(&source, b"source asset bytes").unwrap();
        std::fs::write(&destination, b"old destination bytes").unwrap();

        let backup = atomic_save_asset_copy(Some(&source), &destination, |file| {
            file.write_all(b"new asset bytes")
                .map_err(|error| error.to_string())
        })
        .unwrap()
        .unwrap();

        assert_eq!(std::fs::read(&source).unwrap(), b"source asset bytes");
        assert_eq!(std::fs::read(&destination).unwrap(), b"new asset bytes");
        assert_eq!(std::fs::read(&backup).unwrap(), b"old destination bytes");
        assert!(backup
            .extension()
            .is_some_and(|extension| extension == "bak"));
    }

    #[test]
    fn creates_a_new_destination_without_creating_an_unneeded_backup() {
        let root = TestDirectory::new();
        let destination = root.path().join("new.asset");

        let backup = atomic_save_asset_copy(None, &destination, |file| {
            file.write_all(b"new file")
                .map_err(|error| error.to_string())
        })
        .unwrap();

        assert!(backup.is_none());
        assert_eq!(std::fs::read(destination).unwrap(), b"new file");
    }

    #[test]
    fn interrupted_temporary_write_leaves_existing_destination_unchanged() {
        let root = TestDirectory::new();
        let destination = root.path().join("destination.asset");
        std::fs::write(&destination, b"original").unwrap();

        let result = atomic_save_asset_copy(None, &destination, |file| {
            file.write_all(b"partial")
                .map_err(|error| error.to_string())?;
            Err("simulated interrupted write".into())
        });

        assert!(result.unwrap_err().contains("interrupted write"));
        assert_eq!(std::fs::read(&destination).unwrap(), b"original");
        let entries = std::fs::read_dir(root.path()).unwrap().count();
        assert_eq!(entries, 1, "failed temporary files must be removed");
    }

    #[test]
    fn refuses_to_overwrite_the_loaded_source() {
        let root = TestDirectory::new();
        let source = root.path().join("source.asset");
        std::fs::write(&source, b"keep original").unwrap();

        let error = atomic_save_asset_copy(Some(&source), &source, |file| {
            file.write_all(b"replacement")
                .map_err(|error| error.to_string())
        })
        .unwrap_err();

        assert!(error.contains("original asset"));
        assert_eq!(std::fs::read(source).unwrap(), b"keep original");
    }

    #[test]
    fn refuses_to_overwrite_a_read_only_destination() {
        let root = TestDirectory::new();
        let destination = root.path().join("readonly.asset");
        std::fs::write(&destination, b"keep read-only file").unwrap();
        let original_permissions = std::fs::metadata(&destination).unwrap().permissions();
        let mut read_only_permissions = original_permissions.clone();
        read_only_permissions.set_readonly(true);
        std::fs::set_permissions(&destination, read_only_permissions).unwrap();

        let result = atomic_save_asset_copy(None, &destination, |file| {
            file.write_all(b"new").map_err(|error| error.to_string())
        });

        std::fs::set_permissions(&destination, original_permissions).unwrap();

        assert!(result.unwrap_err().contains("read-only"));
        assert_eq!(std::fs::read(destination).unwrap(), b"keep read-only file");
    }

    #[cfg(unix)]
    #[test]
    fn read_only_destination_folder_prevents_temp_creation_without_touching_source() {
        use std::os::unix::fs::PermissionsExt;

        let root = TestDirectory::new();
        let destination_directory = root.path().join("readonly");
        std::fs::create_dir(&destination_directory).unwrap();
        let source = root.path().join("source.asset");
        std::fs::write(&source, b"source remains").unwrap();
        std::fs::set_permissions(
            &destination_directory,
            std::fs::Permissions::from_mode(0o555),
        )
        .unwrap();

        let destination = destination_directory.join("copy.asset");
        let result = atomic_save_asset_copy(Some(&source), &destination, |file| {
            file.write_all(b"new copy")
                .map_err(|error| error.to_string())
        });

        std::fs::set_permissions(
            &destination_directory,
            std::fs::Permissions::from_mode(0o755),
        )
        .unwrap();

        assert!(result.is_err());
        assert_eq!(std::fs::read(source).unwrap(), b"source remains");
        assert!(!destination.exists());
    }
    #[test]
    fn destination_changed_during_staging_is_preserved_and_original_snapshot_is_retained() {
        let root = TestDirectory::new();
        let destination = root.path().join("destination.asset");
        std::fs::write(&destination, b"original destination").unwrap();

        let result = atomic_save_asset_copy(None, &destination, |file| {
            std::fs::write(&destination, b"concurrent destination change")
                .map_err(|error| error.to_string())?;
            file.write_all(b"new asset bytes")
                .map_err(|error| error.to_string())
        });

        let error = result.unwrap_err();
        assert!(error.contains("destination changed while the copy was staged"));
        assert_eq!(
            std::fs::read(&destination).unwrap(),
            b"concurrent destination change"
        );
        let backups = std::fs::read_dir(root.path())
            .unwrap()
            .filter_map(|entry| entry.ok().map(|entry| entry.path()))
            .filter(|path| path.extension().is_some_and(|extension| extension == "bak"))
            .collect::<Vec<_>>();
        assert_eq!(backups.len(), 1);
        assert_eq!(std::fs::read(&backups[0]).unwrap(), b"original destination");
    }

    #[test]
    fn destination_becoming_read_only_during_staging_is_not_overwritten() {
        let root = TestDirectory::new();
        let destination = root.path().join("destination.asset");
        std::fs::write(&destination, b"original destination").unwrap();
        let original_permissions = std::fs::metadata(&destination).unwrap().permissions();

        let result = atomic_save_asset_copy(None, &destination, |file| {
            let mut read_only = std::fs::metadata(&destination)
                .map_err(|error| error.to_string())?
                .permissions();
            read_only.set_readonly(true);
            std::fs::set_permissions(&destination, read_only).map_err(|error| error.to_string())?;
            file.write_all(b"new asset bytes")
                .map_err(|error| error.to_string())
        });

        std::fs::set_permissions(&destination, original_permissions).unwrap();

        let error = result.unwrap_err();
        assert!(error.contains("read-only while the copy was staged"));
        assert_eq!(
            std::fs::read(&destination).unwrap(),
            b"original destination"
        );
    }
}

#[cfg(test)]
mod ui_automation_tests {
    use super::*;
    use egui::{Event, PointerButton, Pos2, RawInput, Rect, Vec2};
    use std::time::{SystemTime, UNIX_EPOCH};

    struct UiHarness {
        context: egui::Context,
        app: AuroraApp,
    }

    impl UiHarness {
        fn new() -> Self {
            let mut harness = Self {
                context: egui::Context::default(),
                app: AuroraApp::default(),
            };
            harness.frame(Vec::new());
            harness
        }

        fn frame(&mut self, events: Vec<Event>) {
            let input = RawInput {
                screen_rect: Some(Rect::from_min_size(Pos2::ZERO, Vec2::new(1280.0, 900.0))),
                events,
                ..Default::default()
            };
            let _ = self
                .context
                .run(input, |context| self.app.render_ui(context));
        }

        fn click(&mut self, key: &'static str) {
            let rect = *self
                .app
                .ui_test_rects
                .get(key)
                .unwrap_or_else(|| panic!("UI control '{key}' was not rendered"));
            let position = rect.center();
            let modifiers = egui::Modifiers::default();
            self.frame(vec![
                Event::PointerMoved(position),
                Event::PointerButton {
                    pos: position,
                    button: PointerButton::Primary,
                    pressed: true,
                    modifiers,
                },
                Event::PointerButton {
                    pos: position,
                    button: PointerButton::Primary,
                    pressed: false,
                    modifiers,
                },
            ]);
        }

        fn is_enabled(&self, key: &'static str) -> bool {
            *self
                .app
                .ui_test_enabled
                .get(key)
                .unwrap_or_else(|| panic!("UI control '{key}' was not recorded"))
        }
    }

    fn unique_temp_directory(label: &str) -> PathBuf {
        let nonce = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .expect("system clock should be after the Unix epoch")
            .as_nanos();
        let path =
            std::env::temp_dir().join(format!("aurorix-ui-{label}-{}-{nonce}", std::process::id()));
        std::fs::create_dir_all(&path).expect("create UI test directory");
        path
    }

    #[test]
    fn primary_tabs_switch_and_asset_actions_require_an_open_asset() {
        let mut harness = UiHarness::new();

        assert_eq!(harness.app.active_tab, AppTab::Assets);
        assert!(harness.is_enabled("asset.open"));
        assert!(!harness.is_enabled("asset.import"));
        assert!(!harness.is_enabled("asset.save_copy"));

        harness.click("tab.database");
        assert_eq!(harness.app.active_tab, AppTab::Database);
        assert!(harness.is_enabled("database.open"));
        assert!(!harness.is_enabled("database.preview"));
        assert!(!harness.is_enabled("database.apply_metadata"));

        harness.click("tab.assets");
        assert_eq!(harness.app.active_tab, AppTab::Assets);
    }

    #[test]
    fn scanning_a_selected_gamedata_folder_updates_the_visible_game_list() {
        let root = unique_temp_directory("gamedata");
        std::fs::create_dir(root.join("4D5307E6_00000001"))
            .expect("create recognized GameData install folder");

        let mut harness = UiHarness::new();
        harness.app.game_data_path = root.display().to_string();
        harness.frame(Vec::new());
        harness.click("game_data.scan");

        assert_eq!(harness.app.game_data_entries.len(), 1);
        assert!(harness.app.game_data_status.contains("1 game(s) found"));
        assert!(harness.app.game_data_entries[0]
            .title_id
            .eq_ignore_ascii_case("4D5307E6"));

        std::fs::remove_dir_all(root).expect("remove GameData UI test directory");
    }

    #[test]
    fn changing_the_artwork_slot_updates_selection_and_invalidates_preview_generation() {
        let mut harness = UiHarness::new();
        let initial_generation = harness.app.asset_generation;

        harness.click("asset.slot.combo");
        harness.frame(Vec::new());
        assert!(harness
            .app
            .ui_test_rects
            .contains_key("asset.slot.background"));

        harness.click("asset.slot.background");

        assert_eq!(harness.app.selected_slot, ArtworkSlot::Background);
        assert_eq!(
            harness.app.asset_generation,
            initial_generation.wrapping_add(1)
        );
        assert!(harness.app.preview.is_none());
    }
}

#[cfg(test)]
mod ui_automation_tests;
