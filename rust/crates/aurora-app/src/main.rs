use aurora_core::{
    database::{
        ContentDatabase, GameMetadata, MetadataBatchApplyResult, MetadataBatchApplyState,
        MetadataBatchItem, MetadataBatchPreview, MetadataFieldSelection,
    },
    image_input::{decode_image_bytes, decode_image_path},
    online::{ArtworkKind, GameInfo, IgdbClient, X360DbClient, XboxUnityClient},
    original_xbox::OriginalXboxClient,
    AssetFile, Compression,
};
use eframe::egui;
mod app_settings;
use app_settings::{AppSettings, CredentialManager, OsCredentialBackend};
mod game_data_artwork;
mod game_data_ui;
use game_data_artwork::{ArtworkAssetKind, MultiInstallArtworkPlan, MultiInstallArtworkReport};
use game_data_ui::{inspect_game_data_folder, GameDataFolderState};

use std::{
    collections::{BTreeMap, VecDeque},
    path::{Path, PathBuf},
    sync::{
        atomic::{AtomicBool, AtomicU64, Ordering},
        mpsc::{self, Receiver},
        Arc, Mutex,
    },
    thread,
};

enum OnlineResult {
    Info(Box<Option<GameInfo>>, GameMetadata, String),
    Artwork(Option<Vec<u8>>, usize, u64, String, Option<String>),
    IgdbScreenshots(Vec<String>, String, String),
    MetadataBatch(Vec<MetadataBatchItem>, MetadataBatchLookupSummary),
    MetadataBatchApplied(Vec<MetadataBatchApplyResult>, Option<PathBuf>),
}

#[derive(Clone, Debug, Default)]
struct MetadataBatchLookupSummary {
    total: usize,
    original_found: usize,
    xbox360_only: usize,
    xbox360_supplemented: usize,
    live_rated: usize,
    original_errors: usize,
    xbox360_errors: usize,
    lookup_error_games: usize,
    unresolved_error_games: usize,
    not_found: usize,
}

#[derive(Default)]
struct MetadataBatchLookupRecord {
    original: Option<aurora_core::original_xbox::OriginalXboxGameInfo>,
    xbox360: Option<GameInfo>,
    original_error: bool,
    xbox360_error: bool,
}

#[derive(Clone, Debug, Default)]
struct MetadataBatchLookupSummary {
    total: usize,
    original_found: usize,
    xbox360_only: usize,
    xbox360_supplemented: usize,
    live_rated: usize,
    original_errors: usize,
    xbox360_errors: usize,
    lookup_error_games: usize,
    unresolved_error_games: usize,
    not_found: usize,
}

#[derive(Default)]
struct MetadataBatchLookupRecord {
    original: Option<aurora_core::original_xbox::OriginalXboxGameInfo>,
    xbox360: Option<GameInfo>,
    original_error: bool,
    xbox360_error: bool,
}

struct GameDataTitleLookupResult {
    generation: u64,
    title_id: String,
    name: Option<String>,
}

/// Runs one provider operation with cooperative cancellation. A blocking HTTP call cannot be
/// interrupted once it starts, so a cancellation request discards its result when it returns.
fn run_online_operation<F>(
    cancelled: &AtomicBool,
    operation: F,
) -> std::result::Result<OnlineResult, String>
where
    F: FnOnce(&AtomicBool) -> std::result::Result<OnlineResult, String>,
{
    if cancelled.load(Ordering::Acquire) {
        return Err("Online request cancelled before it started.".into());
    }

    let result = operation(cancelled);
    let keep_batch_report = matches!(&result, Ok(OnlineResult::MetadataBatchApplied(_, _)));
    if cancelled.load(Ordering::Acquire) && !keep_batch_report {
    if cancelled.load(Ordering::Acquire) && !keep_batch_report {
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
    F: FnOnce(&AtomicBool) -> std::result::Result<OnlineResult, String> + Send + 'static,
{
    let cancelled = Arc::new(AtomicBool::new(false));
    let worker_cancelled = Arc::clone(&cancelled);
    let (sender, receiver) = mpsc::channel();
    thread::spawn(move || {
        let result = run_online_operation(&worker_cancelled, operation);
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
    asset_saved_path: Option<PathBuf>,
    asset_dirty: bool,
    asset_generation: u64,
    selected_slot: usize,
    preview: Option<egui::TextureHandle>,
    status: String,
    database: Option<ContentDatabase>,
    database_path: Option<PathBuf>,
    table_names: Vec<String>,
    selected_table: String,
    table_offset: u64,
    table_page: Option<aurora_core::database::DatabasePage>,
    original_table_page: Option<aurora_core::database::DatabasePage>,
    database_restore_pending: Option<PathBuf>,
    db_status: String,
    settings: AppSettings,
    settings_path: Option<PathBuf>,
    settings_status: String,
    applied_dark_mode: Option<bool>,
    title_id: String,
    metadata: GameMetadata,
    metadata_preview: Vec<aurora_core::database::MetadataChange>,
    metadata_dirty: bool,
    game_info: Option<GameInfo>,
    online_metadata: Option<GameMetadata>,
    online_status: String,
    metadata_batch_items: Vec<MetadataBatchItem>,
    metadata_batch_selection: MetadataFieldSelection,
    metadata_batch_preview: Vec<MetadataBatchPreview>,
    metadata_batch_results: Vec<MetadataBatchApplyResult>,
    metadata_batch_summary: Option<MetadataBatchLookupSummary>,
    metadata_batch_status: String,
    metadata_batch_busy: bool,
    igdb_client_id: String,
    igdb_client_secret: String,
    igdb_game_name: String,
    igdb_screenshots: Vec<String>,
    igdb_result_game_name: Option<String>,
    igdb_result_title_id: Option<String>,
    igdb_selected: usize,
    compression: ImageCompression,
    online_rx: Option<Receiver<std::result::Result<OnlineResult, String>>>,
    online_cancel: Option<Arc<AtomicBool>>,
}

#[derive(Clone, Copy, Default, PartialEq, Eq)]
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

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum UnsavedChangeDecision {
    Save,
    Discard,
    Cancel,
}

fn unsaved_change_decision(result: rfd::MessageDialogResult) -> UnsavedChangeDecision {
    match result {
        rfd::MessageDialogResult::Yes => UnsavedChangeDecision::Save,
        rfd::MessageDialogResult::No => UnsavedChangeDecision::Discard,
        _ => UnsavedChangeDecision::Cancel,
    }
}

fn decision_allows_transition(decision: UnsavedChangeDecision, save_succeeded: bool) -> bool {
    match decision {
        UnsavedChangeDecision::Save => save_succeeded,
        UnsavedChangeDecision::Discard => true,
        UnsavedChangeDecision::Cancel => false,
    }
}

#[derive(Clone, Copy, Default, PartialEq, Eq)]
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
    fn new() -> Self {
        let mut app = Self::default();
        app.settings_path = AppSettings::default_path();
        let credential_manager = CredentialManager::new(OsCredentialBackend);
        if let Some(settings_path) = app.settings_path.as_deref() {
            match AppSettings::load_with_legacy(
                settings_path,
                AppSettings::legacy_windows_path().as_deref(),
                &credential_manager,
            ) {
                Ok((settings, secret, warning)) => {
                    app.settings = settings;
                    app.igdb_client_id = app.settings.igdb_client_id.clone();
                    app.igdb_client_secret = secret.unwrap_or_default();
                    app.compression = if app.settings.use_compression {
                        ImageCompression::Bc3
                    } else {
                        ImageCompression::Argb
                    };
                    if let Some(warning) = warning {
                        app.settings_status = format!("Preferences loaded. {warning}");
                    }
                }
                Err(error) => {
                    app.settings_status =
                        format!("Preferences could not be loaded. Defaults are active: {error}");
                }
            }
        } else {
            app.settings_status =
                "No per-user settings directory is available on this system.".into();
            if let Ok(secret) = credential_manager.load_igdb_secret() {
                app.igdb_client_secret = secret.unwrap_or_default();
            }
        }

        let stored_game_data = app
            .settings
            .game_data_path
            .as_deref()
            .map(PathBuf::from)
            .filter(|path| path.is_dir());
        if let Some(path) = stored_game_data {
            app.set_game_data_path(path);
        } else if let Some(settings_file) = game_data_ui::default_settings_file() {
        let credential_manager = CredentialManager::new(OsCredentialBackend);
        if let Some(settings_path) = app.settings_path.as_deref() {
            match AppSettings::load_with_legacy(
                settings_path,
                AppSettings::legacy_windows_path().as_deref(),
                &credential_manager,
            ) {
                Ok((settings, secret, warning)) => {
                    app.settings = settings;
                    app.igdb_client_id = app.settings.igdb_client_id.clone();
                    app.igdb_client_secret = secret.unwrap_or_default();
                    app.compression = if app.settings.use_compression {
                        ImageCompression::Bc3
                    } else {
                        ImageCompression::Argb
                    };
                    if let Some(warning) = warning {
                        app.settings_status = format!("Preferences loaded. {warning}");
                    }
                }
                Err(error) => {
                    app.settings_status =
                        format!("Preferences could not be loaded. Defaults are active: {error}");
                }
            }
        } else {
            app.settings_status =
                "No per-user settings directory is available on this system.".into();
            if let Ok(secret) = credential_manager.load_igdb_secret() {
                app.igdb_client_secret = secret.unwrap_or_default();
            }
        }

        let stored_game_data = app
            .settings
            .game_data_path
            .as_deref()
            .map(PathBuf::from)
            .filter(|path| path.is_dir());
        if let Some(path) = stored_game_data {
            app.set_game_data_path(path);
        } else if let Some(settings_file) = game_data_ui::default_settings_file() {
            if let Some(path) = game_data_ui::load_last_valid_game_data_path(&settings_file) {
                app.set_game_data_path(path);
            }
        }
        app
    }

    fn persist_settings(&mut self) {
        let Some(path) = self.settings_path.as_deref() else {
            self.settings_status =
                "Preferences cannot be saved because the user settings directory is unavailable."
                    .into();
            return;
        };
        match self.settings.save_to_path(path) {
            Ok(()) => {
                if self.settings_status.is_empty() || self.settings_status == "Settings saved." {
                    self.settings_status = "Settings saved.".into();
                }
            }
            Err(error) => {
                self.settings_status = format!("Could not save preferences: {error}");
            }
        }
    }

    fn save_igdb_credentials(&mut self) {
        self.settings.igdb_client_id = self.igdb_client_id.trim().to_owned();
        self.persist_settings();
        let secret = self.igdb_client_secret.trim().to_owned();
        let manager = CredentialManager::new(OsCredentialBackend);
        match manager.save_igdb_secret(&secret) {
            Ok(()) => {
                self.settings_status =
                    "IGDB Client ID saved to preferences. Client Secret saved to the OS credential vault."
                        .into();
            }
            Err(error) => {
                self.settings_status = format!(
                    "The Client ID was saved if the settings write succeeded, but the Client Secret was not saved: {error}"
                );
            }
        }
    }

    fn clear_igdb_credentials(&mut self) {
        let manager = CredentialManager::new(OsCredentialBackend);
        match manager.clear_igdb_secret() {
            Ok(_) => {
                self.igdb_client_secret.clear();
                self.settings_status =
                    "Saved IGDB Client Secret removed from the OS credential vault.".into();
            }
            Err(error) => {
                self.settings_status =
                    format!("Could not remove the saved IGDB Client Secret: {error}");
            }
        }
    }

    fn persist_settings(&mut self) {
        let Some(path) = self.settings_path.as_deref() else {
            self.settings_status =
                "Preferences cannot be saved because the user settings directory is unavailable."
                    .into();
            return;
        };
        match self.settings.save_to_path(path) {
            Ok(()) => {
                if self.settings_status.is_empty() || self.settings_status == "Settings saved." {
                    self.settings_status = "Settings saved.".into();
                }
            }
            Err(error) => {
                self.settings_status = format!("Could not save preferences: {error}");
            }
        }
    }

    fn save_igdb_credentials(&mut self) {
        self.settings.igdb_client_id = self.igdb_client_id.trim().to_owned();
        self.persist_settings();
        let secret = self.igdb_client_secret.trim().to_owned();
        let manager = CredentialManager::new(OsCredentialBackend);
        match manager.save_igdb_secret(&secret) {
            Ok(()) => {
                self.settings_status =
                    "IGDB Client ID saved to preferences. Client Secret saved to the OS credential vault."
                        .into();
            }
            Err(error) => {
                self.settings_status = format!(
                    "The Client ID was saved if the settings write succeeded, but the Client Secret was not saved: {error}"
                );
            }
        }
    }

    fn clear_igdb_credentials(&mut self) {
        let manager = CredentialManager::new(OsCredentialBackend);
        match manager.clear_igdb_secret() {
            Ok(_) => {
                self.igdb_client_secret.clear();
                self.settings_status =
                    "Saved IGDB Client Secret removed from the OS credential vault.".into();
            }
            Err(error) => {
                self.settings_status =
                    format!("Could not remove the saved IGDB Client Secret: {error}");
            }
        }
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
                            None => Err("Original Xbox/MobCat client could not be initialized".into()),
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
                    self.settings.game_data_path = Some(path.display().to_string());
                    self.persist_settings();
                    self.settings.game_data_path = Some(path.display().to_string());
                    self.persist_settings();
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
        let Some(kind) = artwork_kind_for_slot(self.selected_slot) else {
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
            &[self.selected_slot],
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
        self.preview = self.asset.as_ref().and_then(|asset| {
            asset
                .preview_image(self.selected_slot)
                .ok()
                .flatten()
                .map(|image| {
                    let size = [image.width() as usize, image.height() as usize];
                    let color = egui::ColorImage::from_rgba_unmultiplied(size, image.as_raw());
                    ctx.load_texture("asset-preview", color, egui::TextureOptions::LINEAR)
                })
        });
    }

    fn prompt_unsaved_change(title: &str, description: &str) -> UnsavedChangeDecision {
        unsaved_change_decision(
            rfd::MessageDialog::new()
                .set_title(title)
                .set_description(description)
                .set_buttons(rfd::MessageButtons::YesNoCancel)
                .show(),
        )
    }

    fn save_database_table_edits(&mut self) -> bool {
        if !self.table_has_unsaved_edits() {
            return true;
        }
        let (Some(original), Some(current)) = (
            self.original_table_page.clone(),
            self.table_page.clone(),
        ) else {
            self.db_status =
                "The current database page cannot be saved. Reload it before continuing.".into();
            return false;
        };
        if self.database.is_none() {
            self.db_status = "No database is open. The table edits were kept.".into();
            return false;
        }
        let result = self
            .database
            .as_mut()
            .expect("database was checked above")
            .save_changes(&self.selected_table, &original, &current);
        match result {
            Ok(count) => {
                let backup_status = self
                    .database
                    .as_ref()
                    .and_then(ContentDatabase::last_recovery_backup_path)
                    .map_or_else(String::new, |path| {
                        format!(" Recovery backup: {}.", path.display())
                    });
                self.original_table_page = Some(current);
                self.refresh_database_page();
                self.db_status = format!("Saved {count} changed row(s).{backup_status}");
                true
            }
            Err(error) => {
                let backup_status = self
                    .database
                    .as_ref()
                    .and_then(ContentDatabase::last_recovery_backup_path)
                    .map_or_else(
                        " No recovery backup was created.".to_owned(),
                        |path| format!(" Recovery backup retained at {}.", path.display()),
                    );
                self.db_status = format!("Save failed.{backup_status} {error}");
                false
            }
        }
    }

    fn discard_database_table_edits(&mut self) {
        if let Some(database) = &self.database {
            match database.page(&self.selected_table, 100, self.table_offset) {
                Ok(page) => {
                    self.original_table_page = Some(page.clone());
                    self.table_page = Some(page);
                    self.db_status =
                        "Unsaved database table edits were discarded. The current database rows were reloaded.".into();
                }
                Err(error) => {
                    self.table_page = self.original_table_page.clone();
                    self.db_status = format!(
                        "Unsaved database table edits were discarded, but the page could not be reloaded: {error}"
                    );
                }
            }
        } else {
            self.table_page = self.original_table_page.clone();
            self.db_status = "Unsaved database table edits were discarded.".into();
        }
    }

    fn save_metadata_edits(&mut self) -> bool {
        if !self.metadata_dirty {
            return true;
        }
        let Some(database) = self.database.as_ref() else {
            self.db_status =
                "Open content.db before saving the metadata edits. Your edits were kept.".into();
            return false;
        };
        let preview = match database.preview_metadata(&self.title_id, &self.metadata) {
            Ok(preview) => preview,
            Err(error) => {
                self.db_status = format!("Metadata preview failed. Your edits were kept: {error}");
                return false;
            }
        };
        if preview.is_empty() {
            self.metadata_preview.clear();
            self.metadata_dirty = false;
            self.db_status = "No database metadata changes were needed.".into();
            return true;
        }
        let summary = preview
            .iter()
            .take(12)
            .map(|change| format!("{} row {}: {}", change.table, change.row_id, change.field))
            .collect::<Vec<_>>()
            .join("\n");
        let confirmation = rfd::MessageDialog::new()
            .set_title("Apply metadata changes")
            .set_description(format!(
                "Apply {} reviewed metadata field change(s) to Title ID {}?\n\n{}{}",
                preview.len(),
                self.title_id,
                summary,
                if preview.len() > 12 { "\n…" } else { "" }
            ))
            .set_buttons(rfd::MessageButtons::YesNo)
            .show();
        if confirmation != rfd::MessageDialogResult::Yes {
            self.db_status = "Metadata save was cancelled. Your edits were kept.".into();
            return false;
        }

        let Some(path) = self.database_path.clone() else {
            self.db_status =
                "The database path is unavailable. Your metadata edits were kept.".into();
            return false;
        };
        let backup_path = unique_database_backup_path(&path);
        if let Err(error) = self
            .database
            .as_ref()
            .expect("database is open")
            .backup_to(&backup_path)
        {
            self.db_status = format!("Backup failed. Metadata was not applied: {error}");
            return false;
        }
        match self
            .database
            .as_mut()
            .expect("database is open")
            .apply_preview_changes(&self.title_id, &preview)
        {
            Ok(count) => {
                self.metadata_preview.clear();
                self.metadata_dirty = false;
                self.refresh_database_page();
                self.db_status = format!(
                    "Applied {count} metadata row update(s). Backup: {}.",
                    backup_path.display()
                );
                true
            }
            Err(error) => {
                self.db_status = format!(
                    "Metadata apply failed. Backup remains at {}. Your draft was kept: {error}",
                    backup_path.display()
                );
                false
            }
        }
    }

    fn discard_metadata_edits(&mut self) {
        self.metadata = GameMetadata::default();
        self.metadata_preview.clear();
        self.metadata_dirty = false;
        self.db_status = "Unsaved metadata edits were discarded.".into();
    }

    fn discard_asset_changes(&mut self, ctx: &egui::Context) -> bool {
        if !self.asset_dirty {
            return true;
        }
        let Some(path) = self
            .asset_saved_path
            .clone()
            .or_else(|| self.asset_path.clone())
        else {
            self.status = "The original asset path is unavailable. The edits were kept.".into();
            return false;
        };
        let restored = std::fs::File::open(&path)
            .map_err(aurora_core::AssetError::from)
            .and_then(AssetFile::read);
        match restored {
            Ok(asset) => {
                self.asset = Some(asset);
                self.asset_dirty = false;
                self.asset_generation = self.asset_generation.wrapping_add(1);
                self.refresh_preview(ctx);
                self.status =
                    "Unsaved asset edits were discarded. The original file was reloaded.".into();
                true
            }
            Err(error) => {
                self.status =
                    format!("Could not reload the original asset. Your edits were kept: {error}");
                false
            }
        }
    }

    fn resolve_database_table_edits(
        &mut self,
        ctx: &egui::Context,
        context: &str,
    ) -> bool {
        self.resolve_pending_changes(ctx, context)
    }

    fn has_pending_changes(&self) -> bool {
        self.table_has_unsaved_edits()
            || self.metadata_dirty
            || !self.metadata_batch_preview.is_empty()
            || self.asset_dirty
    }

    /// Gathers every decision before saving or discarding anything. This prevents a
    /// Cancel on the second prompt from silently discarding state accepted by the first.
    fn resolve_pending_changes(&mut self, ctx: &egui::Context, context: &str) -> bool {
        if self.metadata_batch_busy {
            if let Some(cancel) = &self.online_cancel {
                cancel.store(true, Ordering::Release);
            }
            self.metadata_batch_status =
                "Cancellation requested. Wait for the batch operation to finish before navigating or closing.".into();
            return false;
        }
        if !self.has_pending_changes() {
            return true;
        }

        let database_decision = if self.table_has_unsaved_edits() {
            Some(Self::prompt_unsaved_change(
                "Unsaved database changes",
                &format!(
                    "Save database table edits before {context}? Choose No to discard them, or Cancel to stay here."
                ),
            ))
        } else {
            None
        };
        if database_decision == Some(UnsavedChangeDecision::Cancel) {
            self.db_status = "Navigation cancelled. Your database edits were kept.".into();
            return false;
        }

        let metadata_decision = if self.metadata_dirty {
            Some(Self::prompt_unsaved_change(
                "Unsaved metadata changes",
                &format!(
                    "Apply the metadata draft to the currently open content.db before {context}? Choose No to discard it, or Cancel to stay here."
                ),
            ))
        } else {
            None
        };
        if metadata_decision == Some(UnsavedChangeDecision::Cancel) {
            self.db_status = "Navigation cancelled. Your metadata draft was kept.".into();
            return false;
        }

        let batch_decision = if !self.metadata_batch_preview.is_empty() {
            Some(Self::prompt_unsaved_change(
                "Unapplied batch metadata preview",
                &format!(
                    "Apply the {} reviewed batch metadata title(s) before {context}? Choose No to discard the preview, or Cancel to stay here.",
                    self.metadata_batch_preview.len()
                ),
            ))
        } else {
            None
        };
        if batch_decision == Some(UnsavedChangeDecision::Cancel) {
            self.metadata_batch_status = "Navigation cancelled. The batch preview was kept.".into();
            return false;
        }

        let asset_decision = if self.asset_dirty {
            Some(Self::prompt_unsaved_change(
                "Unsaved asset changes",
                &format!(
                    "Save a copy of the edited asset before {context}? Choose No to discard the edits, or Cancel to stay here."
                ),
            ))
        } else {
            None
        };
        if asset_decision == Some(UnsavedChangeDecision::Cancel) {
            self.status = "Navigation cancelled. Your asset edits were kept.".into();
            return false;
        }

        // A batch apply is asynchronous and must finish before navigation. Starting it is
        // equivalent to choosing Save, but the current view remains open until the report arrives.
        if batch_decision == Some(UnsavedChangeDecision::Save) {
            self.start_metadata_batch_apply();
            self.metadata_batch_status =
                "Batch apply started. Navigation will be available after its per-title results are reported.".into();
            return false;
        }

        if let Some(decision) = database_decision {
            let save_succeeded = if decision == UnsavedChangeDecision::Save {
                self.save_database_table_edits()
            } else {
                true
            };
            if !decision_allows_transition(decision, save_succeeded) {
                return false;
            }
        }
        if let Some(decision) = metadata_decision {
            let save_succeeded = if decision == UnsavedChangeDecision::Save {
                self.save_metadata_edits()
            } else {
                true
            };
            if !decision_allows_transition(decision, save_succeeded) {
                return false;
            }
        }
        if let Some(decision) = asset_decision {
            let save_succeeded = if decision == UnsavedChangeDecision::Save {
                self.save_asset_copy()
            } else {
                true
            };
            if !decision_allows_transition(decision, save_succeeded) {
                return false;
            }
        }

        if database_decision == Some(UnsavedChangeDecision::Discard) {
            self.discard_database_table_edits();
        }
        if metadata_decision == Some(UnsavedChangeDecision::Discard) {
            self.discard_metadata_edits();
        }
        if batch_decision == Some(UnsavedChangeDecision::Discard) {
            self.metadata_batch_preview.clear();
            self.metadata_batch_status = "The unapplied batch preview was discarded.".into();
        }
        if asset_decision == Some(UnsavedChangeDecision::Discard)
            && !self.discard_asset_changes(ctx)
        {
            return false;
        }
        true
    }

    fn cancel_background_work(&mut self) {
        self.cancel_current_online_request();
        self.cancel_game_data_name_lookup();
    }

    fn open_asset(&mut self, path: PathBuf, ctx: &egui::Context) {
        let asset = match std::fs::File::open(&path)
            .map_err(aurora_core::AssetError::from)
            .and_then(AssetFile::read)
        {
            Ok(asset) => asset,
            Err(error) => {
                self.status = format!("Could not open asset: {error}");
                return;
            }
        };
        if !self.resolve_pending_changes(ctx, "opening another asset") {
            self.status = "Opening another asset was cancelled. Your changes were kept.".into();
            return;
        }

        let canonical_path = std::fs::canonicalize(&path).unwrap_or_else(|_| path.clone());
        self.cancel_current_online_request();
        self.asset = Some(asset);
        self.asset_path = Some(canonical_path.clone());
        self.asset_saved_path = Some(canonical_path);
        self.asset_dirty = false;
        self.asset_generation = self.asset_generation.wrapping_add(1);
        self.status = format!("Loaded {}", path.display());
        self.refresh_preview(ctx);
    }

    fn save_asset_copy(&mut self) -> bool {
        if !self.asset_dirty {
            return true;
        }
        let Some(asset) = &self.asset else {
            self.status = "There is no edited asset to save.".into();
            return false;
        };
        let Some(path) = rfd::FileDialog::new()
            .add_filter("Aurora asset", &["asset"])
            .set_file_name("asset-copy.asset")
            .save_file()
        else {
            self.status = "Save cancelled. The asset edits were kept.".into();
            return false;
        };
        if self
            .asset_path
            .as_deref()
            .is_some_and(|source| same_existing_file(source, &path))
        {
            self.status =
                "Saving over the original asset is disabled. Choose a different destination."
                    .into();
            return false;
        }
        let (temp, mut file) = match create_temp_asset_file(&path) {
            Ok(created) => created,
            Err(error) => {
                self.status = format!("Save failed: {error}");
                return false;
            }
        };
        let result = asset
            .write(&mut file)
            .and_then(|()| file.sync_all().map_err(aurora_core::AssetError::from));
        drop(file);

        match result {
            Ok(()) => match replace_file(&temp, &path) {
                Ok(()) => {
                    self.asset_dirty = false;
                    self.asset_saved_path = Some(path.clone());
                    self.status = format!("Saved {}", path.display());
                    true
                }
                Err(error) => {
                    let _ = std::fs::remove_file(&temp);
                    self.status = format!("Save failed: {error}");
                    false
                }
            },
            Err(error) => {
                let _ = std::fs::remove_file(&temp);
                self.status = format!("Save failed: {error}");
                false
            }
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
        let resized = self.selected_slot == 2 && self.settings.auto_resize_cover_art;
        if resized {
            image = resize_cover_to_fit(&image, 900, 600);
        }
        let resized = self.selected_slot == 2 && self.settings.auto_resize_cover_art;
        if resized {
            image = resize_cover_to_fit(&image, 900, 600);
        }
        let Some(asset) = &mut self.asset else { return };
        match asset.replace_image(self.selected_slot, &image, self.compression.texture_mode()) {
            Ok(()) => {
                self.asset_dirty = true;
                self.asset_generation = self.asset_generation.wrapping_add(1);
                self.status = if resized {
                    format!(
                        "Resized and encoded cover to 900x600 in slot {}.",
                        self.selected_slot
                    )
                } else {
                    format!(
                        "Encoded {}x{} image into slot {}",
                        image.width(),
                        image.height(),
                        self.selected_slot
                    )
                };
                    format!(
                        "Encoded {}x{} image into slot {}",
                        image.width(),
                        image.height(),
                        self.selected_slot
                    )
                };
                self.refresh_preview(ctx);
            }
            Err(error) => self.status = format!("Image replacement failed: {error}"),
        }
    }

    fn open_database(&mut self, path: PathBuf, ctx: &egui::Context) {
        let database = match ContentDatabase::open(&path) {
            Ok(database) => database,
            Err(error) => {
                self.db_status = format!("Could not open database: {error}");
                return;
            }
        };
        let tables = match database.table_names() {
            Ok(tables) => tables,
            Err(error) => {
                self.db_status = format!("Could not list tables: {error}");
                return;
            }
        };
        if !self.resolve_pending_changes(ctx, "opening another database") {
            self.db_status =
                "Opening another database was cancelled. Your changes were kept.".into();
            return;
        }

        self.cancel_current_online_request();
        self.clear_metadata_preview();
        self.metadata_batch_preview.clear();
        self.metadata_batch_results.clear();
        self.metadata_dirty = false;
        self.metadata = GameMetadata::default();
        self.selected_table = tables.first().cloned().unwrap_or_default();
        self.table_names = tables;
        self.database = Some(database);
        self.database_path = Some(path.clone());
        self.table_offset = 0;
        self.original_table_page = None;
        self.table_page = None;
        self.db_status = format!("Opened {}", path.display());
        self.refresh_database_page();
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
        self.online_metadata = None;
        let id = self.title_id.trim().to_owned();
        let (rx, cancel) = spawn_online_worker(move |cancelled| {
            let original_result =
                OriginalXboxClient::new().and_then(|client| client.get_game_info(&id, cancelled));
            let original_error = original_result.as_ref().err().map(ToString::to_string);
            let original = original_result.ok().flatten();

            let fallback_result =
                if aurora_core::original_xbox::should_query_x360db_fallback(original.as_ref()) {
                    X360DbClient::new().and_then(|client| client.get_game_info(&id))
                } else {
                    Ok(None)
                };
            let fallback_error = fallback_result.as_ref().err().map(ToString::to_string);
            let fallback = fallback_result.ok().flatten();

            if original.is_none() && fallback.is_none() {
                let reason = original_error
                    .or(fallback_error)
                    .unwrap_or_else(|| "No exact Original Xbox or x360db match was found.".into());
                return Err(reason);
            }

            let merged = aurora_core::original_xbox::merge_metadata(
                &id,
                original.as_ref(),
                fallback.as_ref(),
            )
            .map_err(|error| error.to_string())?;
            Ok(OnlineResult::Info(Box::new(fallback), merged, id.clone()))
        });
        self.online_rx = Some(rx);
        self.online_cancel = Some(cancel);
        self.online_status = "Searching MobCat and the synopsis workbook, then supplementing missing fields and LiveRating from x360db...".into();
    }

    fn start_metadata_batch_lookup(&mut self) {
        self.cancel_current_online_request();
        if self.block_if_online_request_running() {
            return;
        }
        let Some(database) = self.database.as_ref() else {
            self.metadata_batch_status = "Open content.db before starting a batch lookup.".into();
            return;
        };
        let title_ids = match database.all_title_ids_hex() {
            Ok(ids) => ids,
            Err(error) => {
                self.metadata_batch_status =
                    format!("Could not enumerate content.db Title IDs: {error}");
                return;
            }
        };
        if title_ids.is_empty() {
            self.metadata_batch_status =
                "No valid Title IDs were found in ContentItems or DvdCache.".into();
            self.metadata_batch_items.clear();
            self.metadata_batch_preview.clear();
            self.metadata_batch_results.clear();
            self.metadata_batch_summary = None;
            return;
        }

        self.metadata_batch_items.clear();
        self.metadata_batch_preview.clear();
        self.metadata_batch_results.clear();
        self.metadata_batch_summary = None;
        self.metadata_batch_busy = true;
        self.metadata_batch_status = format!(
            "Looking up Original Xbox and x360db metadata for {} titles...",
            title_ids.len()
        );

        let (rx, cancel) = spawn_online_worker(move |cancelled| {
            let original_client = OriginalXboxClient::new().ok();
            let xbox360_client = X360DbClient::new().ok();
            let records = (0..title_ids.len())
                .map(|_| Mutex::new(MetadataBatchLookupRecord::default()))
                .collect::<Vec<_>>();

            let original_next = std::sync::atomic::AtomicUsize::new(0);
            thread::scope(|scope| {
                for _ in 0..3 {
                    let records = &records;
                    let title_ids = &title_ids;
                    let next = &original_next;
                    let client = original_client.as_ref();
                    scope.spawn(move || loop {
                        if cancelled.load(Ordering::Acquire) {
                            break;
                        }
                        let index = next.fetch_add(1, Ordering::Relaxed);
                        if index >= title_ids.len() {
                            break;
                        }
                        let result =
                            client.map(|client| client.get_game_info(&title_ids[index], cancelled));
                        let mut record = records[index]
                            .lock()
                            .unwrap_or_else(|poisoned| poisoned.into_inner());
                        match result {
                            Some(Ok(info)) => record.original = info,
                            Some(Err(error)) => {
                                record.original_error = true;
                                if error.to_string().to_ascii_lowercase().contains("cancelled") {
                                    break;
                                }
                            }
                            None => record.original_error = true,
                        }
                    });
                }
            });
            if cancelled.load(Ordering::Acquire) {
                return Err(
                    "Batch metadata lookup cancelled during Original Xbox requests.".into(),
                );
            }

            let xbox360_next = std::sync::atomic::AtomicUsize::new(0);
            thread::scope(|scope| {
                for _ in 0..5 {
                    let records = &records;
                    let title_ids = &title_ids;
                    let next = &xbox360_next;
                    let client = xbox360_client.as_ref();
                    scope.spawn(move || loop {
                        if cancelled.load(Ordering::Acquire) {
                            break;
                        }
                        let index = next.fetch_add(1, Ordering::Relaxed);
                        if index >= title_ids.len() {
                            break;
                        }
                        let result = client.map(|client| client.get_game_info(&title_ids[index]));
                        let mut record = records[index]
                            .lock()
                            .unwrap_or_else(|poisoned| poisoned.into_inner());
                        match result {
                            Some(Ok(info)) => record.xbox360 = info,
                            Some(Err(_)) | None => record.xbox360_error = true,
                        }
                    });
                }
            });

            let mut items = Vec::new();
            let mut summary = MetadataBatchLookupSummary {
                total: title_ids.len(),
                ..MetadataBatchLookupSummary::default()
            };
            for (index, record) in records.into_iter().enumerate() {
                let record = record
                    .into_inner()
                    .unwrap_or_else(|poisoned| poisoned.into_inner());
                if record.original.is_some() {
                    summary.original_found += 1;
                }
                if record.original.is_some() && record.xbox360.is_some() {
                    summary.xbox360_supplemented += 1;
                } else if record.original.is_none() && record.xbox360.is_some() {
                    summary.xbox360_only += 1;
                }
                if record
                    .xbox360
                    .as_ref()
                    .and_then(|info| {
                        aurora_core::original_xbox::parse_live_rating(info.user_rating.as_deref())
                    })
                    .is_some()
                {
                    summary.live_rated += 1;
                }
                summary.original_errors += usize::from(record.original_error);
                summary.xbox360_errors += usize::from(record.xbox360_error);
                let lookup_failed = record.original_error || record.xbox360_error;
                summary.lookup_error_games += usize::from(lookup_failed);

                if record.original.is_none() && record.xbox360.is_none() {
                    if lookup_failed {
                        summary.unresolved_error_games += 1;
                    } else {
                        summary.not_found += 1;
                    }
                    continue;
                }
                let metadata = aurora_core::original_xbox::merge_metadata(
                    &title_ids[index],
                    record.original.as_ref(),
                    record.xbox360.as_ref(),
                )
                .map_err(|error| {
                    format!("Could not merge metadata for {}: {error}", title_ids[index])
                })?;
                let source = match (record.original.is_some(), record.xbox360.is_some()) {
                    (true, true) => "Original Xbox + x360db",
                    (true, false) => "Original Xbox",
                    (false, true) => "Xbox 360",
                    (false, false) => unreachable!(),
                };
                items.push(MetadataBatchItem {
                    title_id: title_ids[index].clone(),
                    metadata,
                    source: source.into(),
                });
            }
            Ok(OnlineResult::MetadataBatch(items, summary))
        });
        self.online_rx = Some(rx);
        self.online_cancel = Some(cancel);
    }

    fn start_metadata_batch_apply(&mut self) {
        if self.metadata_batch_preview.is_empty() {
            self.metadata_batch_status = "Create a batch preview before applying changes.".into();
            return;
        }
        if self.block_if_online_request_running() {
            return;
        }
        let Some(path) = self.database_path.clone() else {
            self.metadata_batch_status = "Database path is unavailable. Reopen content.db.".into();
            return;
        };
        let previews = self.metadata_batch_preview.clone();
        self.metadata_batch_busy = true;
        self.metadata_batch_status =
            "Creating a consistent backup and applying reviewed title previews...".into();
        let (rx, cancel) = spawn_online_worker(move |cancelled| {
            let mut database = ContentDatabase::open(&path).map_err(|error| error.to_string())?;
            let results = database.apply_preview_batch(&previews, cancelled);
            let backup_path = database.last_recovery_backup_path().map(Path::to_path_buf);
            Ok(OnlineResult::MetadataBatchApplied(results, backup_path))
        });
        self.online_rx = Some(rx);
        self.online_cancel = Some(cancel);
    }

    fn start_metadata_batch_lookup(&mut self) {
        self.cancel_current_online_request();
        if self.block_if_online_request_running() {
            return;
        }
        let Some(database) = self.database.as_ref() else {
            self.metadata_batch_status = "Open content.db before starting a batch lookup.".into();
            return;
        };
        let title_ids = match database.all_title_ids_hex() {
            Ok(ids) => ids,
            Err(error) => {
                self.metadata_batch_status =
                    format!("Could not enumerate content.db Title IDs: {error}");
                return;
            }
        };
        if title_ids.is_empty() {
            self.metadata_batch_status =
                "No valid Title IDs were found in ContentItems or DvdCache.".into();
            self.metadata_batch_items.clear();
            self.metadata_batch_preview.clear();
            self.metadata_batch_results.clear();
            self.metadata_batch_summary = None;
            return;
        }

        self.metadata_batch_items.clear();
        self.metadata_batch_preview.clear();
        self.metadata_batch_results.clear();
        self.metadata_batch_summary = None;
        self.metadata_batch_busy = true;
        self.metadata_batch_status = format!(
            "Looking up Original Xbox and x360db metadata for {} titles...",
            title_ids.len()
        );

        let (rx, cancel) = spawn_online_worker(move |cancelled| {
            let original_client = OriginalXboxClient::new().ok();
            let xbox360_client = X360DbClient::new().ok();
            let records = (0..title_ids.len())
                .map(|_| Mutex::new(MetadataBatchLookupRecord::default()))
                .collect::<Vec<_>>();

            let original_next = std::sync::atomic::AtomicUsize::new(0);
            thread::scope(|scope| {
                for _ in 0..3 {
                    let records = &records;
                    let title_ids = &title_ids;
                    let next = &original_next;
                    let client = original_client.as_ref();
                    scope.spawn(move || loop {
                        if cancelled.load(Ordering::Acquire) {
                            break;
                        }
                        let index = next.fetch_add(1, Ordering::Relaxed);
                        if index >= title_ids.len() {
                            break;
                        }
                        let result =
                            client.map(|client| client.get_game_info(&title_ids[index], cancelled));
                        let mut record = records[index]
                            .lock()
                            .unwrap_or_else(|poisoned| poisoned.into_inner());
                        match result {
                            Some(Ok(info)) => record.original = info,
                            Some(Err(error)) => {
                                record.original_error = true;
                                if error.to_string().to_ascii_lowercase().contains("cancelled") {
                                    break;
                                }
                            }
                            None => record.original_error = true,
                        }
                    });
                }
            });
            if cancelled.load(Ordering::Acquire) {
                return Err(
                    "Batch metadata lookup cancelled during Original Xbox requests.".into(),
                );
            }

            let xbox360_next = std::sync::atomic::AtomicUsize::new(0);
            thread::scope(|scope| {
                for _ in 0..5 {
                    let records = &records;
                    let title_ids = &title_ids;
                    let next = &xbox360_next;
                    let client = xbox360_client.as_ref();
                    scope.spawn(move || loop {
                        if cancelled.load(Ordering::Acquire) {
                            break;
                        }
                        let index = next.fetch_add(1, Ordering::Relaxed);
                        if index >= title_ids.len() {
                            break;
                        }
                        let result = client.map(|client| client.get_game_info(&title_ids[index]));
                        let mut record = records[index]
                            .lock()
                            .unwrap_or_else(|poisoned| poisoned.into_inner());
                        match result {
                            Some(Ok(info)) => record.xbox360 = info,
                            Some(Err(_)) | None => record.xbox360_error = true,
                        }
                    });
                }
            });

            let mut items = Vec::new();
            let mut summary = MetadataBatchLookupSummary {
                total: title_ids.len(),
                ..MetadataBatchLookupSummary::default()
            };
            for (index, record) in records.into_iter().enumerate() {
                let record = record
                    .into_inner()
                    .unwrap_or_else(|poisoned| poisoned.into_inner());
                if record.original.is_some() {
                    summary.original_found += 1;
                }
                if record.original.is_some() && record.xbox360.is_some() {
                    summary.xbox360_supplemented += 1;
                } else if record.original.is_none() && record.xbox360.is_some() {
                    summary.xbox360_only += 1;
                }
                if record
                    .xbox360
                    .as_ref()
                    .and_then(|info| {
                        aurora_core::original_xbox::parse_live_rating(info.user_rating.as_deref())
                    })
                    .is_some()
                {
                    summary.live_rated += 1;
                }
                summary.original_errors += usize::from(record.original_error);
                summary.xbox360_errors += usize::from(record.xbox360_error);
                let lookup_failed = record.original_error || record.xbox360_error;
                summary.lookup_error_games += usize::from(lookup_failed);

                if record.original.is_none() && record.xbox360.is_none() {
                    if lookup_failed {
                        summary.unresolved_error_games += 1;
                    } else {
                        summary.not_found += 1;
                    }
                    continue;
                }
                let metadata = aurora_core::original_xbox::merge_metadata(
                    &title_ids[index],
                    record.original.as_ref(),
                    record.xbox360.as_ref(),
                )
                .map_err(|error| {
                    format!("Could not merge metadata for {}: {error}", title_ids[index])
                })?;
                let source = match (record.original.is_some(), record.xbox360.is_some()) {
                    (true, true) => "Original Xbox + x360db",
                    (true, false) => "Original Xbox",
                    (false, true) => "Xbox 360",
                    (false, false) => unreachable!(),
                };
                items.push(MetadataBatchItem {
                    title_id: title_ids[index].clone(),
                    metadata,
                    source: source.into(),
                });
            }
            Ok(OnlineResult::MetadataBatch(items, summary))
        });
        self.online_rx = Some(rx);
        self.online_cancel = Some(cancel);
    }

    fn start_metadata_batch_apply(&mut self) {
        if self.metadata_batch_preview.is_empty() {
            self.metadata_batch_status = "Create a batch preview before applying changes.".into();
            return;
        }
        if self.block_if_online_request_running() {
            return;
        }
        let Some(path) = self.database_path.clone() else {
            self.metadata_batch_status = "Database path is unavailable. Reopen content.db.".into();
            return;
        };
        let previews = self.metadata_batch_preview.clone();
        self.metadata_batch_busy = true;
        self.metadata_batch_status =
            "Creating a consistent backup and applying reviewed title previews...".into();
        let (rx, cancel) = spawn_online_worker(move |cancelled| {
            let mut database = ContentDatabase::open(&path).map_err(|error| error.to_string())?;
            let backup_path = unique_database_backup_path(&path);
            database.backup_to(&backup_path).map_err(|error| {
                format!("Could not back up content.db. No changes were applied: {error}")
            })?;
            let results = database.apply_preview_batch(&previews, cancelled);
            Ok(OnlineResult::MetadataBatchApplied(results, backup_path))
        });
        self.online_rx = Some(rx);
        self.online_cancel = Some(cancel);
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
        let (rx, cancel) = spawn_online_worker(move |_| {
            X360DbClient::new()
                .and_then(|client| client.download_artwork(&id, kind))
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
        let (rx, cancel) = spawn_online_worker(move |_| {
            IgdbClient::new(client_id, client_secret)
                .and_then(|mut client| client.search_screenshots(&game_name, 10))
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
        let destination_slot = self.selected_slot;
        let asset_generation = self.asset_generation;
        let (rx, cancel) = spawn_online_worker(move |_| {
            IgdbClient::new(client_id, client_secret)
                .and_then(|client| client.download_screenshot(&image_id))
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
        let (rx, cancel) = spawn_online_worker(move |_| {
            XboxUnityClient::new()
                .and_then(|client| client.download_icon(&id))
                .map(|bytes| OnlineResult::Artwork(bytes, 0, asset_generation, id.clone(), None))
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
        let batch_apply_report =
            matches!(&received, Ok(Ok(OnlineResult::MetadataBatchApplied(_, _))));
        if cancellation_requested
            && !batch_apply_report
            && !matches!(&received, Err(mpsc::TryRecvError::Empty))
        {
            matches!(&received, Ok(Ok(OnlineResult::MetadataBatchApplied(_, _))));
        if cancellation_requested
            && !batch_apply_report
            && !matches!(&received, Err(mpsc::TryRecvError::Empty))
        {
            self.online_rx = None;
            self.online_cancel = None;
            self.metadata_batch_busy = false;
            self.metadata_batch_busy = false;
            self.online_status =
                "Online request cancelled. The active network operation has finished.".into();
            self.metadata_batch_status = self.online_status.clone();
            self.metadata_batch_status = self.online_status.clone();
            return;
        }
        match received {
            Ok(Ok(OnlineResult::Info(info, merged, request_title_id))) => {
                self.online_rx = None;
                self.online_cancel = None;
                if !request_title_id.eq_ignore_ascii_case(self.title_id.trim()) {
                    self.online_status = "The Title ID changed while the lookup was running. The result was discarded.".into();
                    return;
                }
                self.clear_metadata_preview();
                self.game_info = *info;
                self.metadata = merged.clone();
                self.online_metadata = Some(merged.clone());
                let title = merged.title_name.as_deref().unwrap_or(&request_title_id);
                self.online_status = if merged.live_rating.is_some() {
                    format!("Found Original Xbox metadata for {title}, with x360db LiveRating.")
            }
            Ok(Ok(OnlineResult::MetadataBatch(items, summary))) => {
                self.online_rx = None;
                self.online_cancel = None;
                self.metadata_batch_busy = false;
                self.metadata_batch_items = items;
                self.metadata_batch_preview.clear();
                self.metadata_batch_results.clear();
                self.metadata_batch_summary = Some(summary.clone());
                self.metadata_batch_status = format!(
                    "Lookup complete: {} titles scanned, {} Original Xbox matches, {} x360db-only matches, {} supplemented, {} with LiveRating, {} not found, {} unresolved with provider errors. Original Xbox errors: {}. x360db errors: {}.",
                    summary.total,
                    summary.original_found,
                    summary.xbox360_only,
                    summary.xbox360_supplemented,
                    summary.live_rated,
                    summary.not_found,
                    summary.unresolved_error_games,
                    summary.original_errors,
                    summary.xbox360_errors
                );
                self.metadata_batch_busy = false;
                self.metadata_batch_items = items;
                self.metadata_batch_preview.clear();
                self.metadata_batch_results.clear();
                self.metadata_batch_summary = Some(summary.clone());
                self.metadata_batch_status = format!(
                    "Lookup complete: {} titles scanned, {} Original Xbox matches, {} x360db-only matches, {} supplemented, {} with LiveRating, {} not found, {} unresolved with provider errors. Original Xbox errors: {}. x360db errors: {}.",
                    summary.total,
                    summary.original_found,
                    summary.xbox360_only,
                    summary.xbox360_supplemented,
                    summary.live_rated,
                    summary.not_found,
                    summary.unresolved_error_games,
                    summary.original_errors,
                    summary.xbox360_errors
                );
            }
            Ok(Ok(OnlineResult::MetadataBatchApplied(results, backup_path))) => {
                self.online_rx = None;
                self.online_cancel = None;
                self.metadata_batch_busy = false;
                let applied = results
                    .iter()
                    .filter(|result| result.state == MetadataBatchApplyState::Applied)
                    .count();
                let failed = results
                    .iter()
                    .filter(|result| result.state == MetadataBatchApplyState::Failed)
                    .count();
                let cancelled = results
                    .iter()
                    .filter(|result| result.state == MetadataBatchApplyState::Cancelled)
                    .count();
                let backup_failed = results
                    .iter()
                    .any(|result| result.message.contains("recovery backup failed"));
                self.metadata_batch_results = results;
                self.metadata_batch_preview.retain(|preview| {
                    self.metadata_batch_results.iter().any(|result| {
                        result.title_id.eq_ignore_ascii_case(&preview.title_id)
                            && matches!(
                                result.state,
                                MetadataBatchApplyState::Failed
                                    | MetadataBatchApplyState::Cancelled
                            )
                    })
                });
                let backup_status = match backup_path {
                    Some(path) => format!(" Recovery backup: {}.", path.display()),
                    None if backup_failed => {
                        " Recovery backup failed, so no database writes were attempted.".into()
                    }
                    None => " No recovery backup was needed.".into(),
                };
                self.metadata_batch_status = format!(
                    "Batch apply finished: {applied} title(s) updated, {failed} failed, {cancelled} cancelled.{backup_status}"
                );
                self.refresh_database_page();
            }
            Ok(Ok(OnlineResult::MetadataBatchApplied(results, backup_path))) => {
                self.online_rx = None;
                self.online_cancel = None;
                self.metadata_batch_busy = false;
                let applied = results
                    .iter()
                    .filter(|result| result.state == MetadataBatchApplyState::Applied)
                    .count();
                let failed = results
                    .iter()
                    .filter(|result| result.state == MetadataBatchApplyState::Failed)
                    .count();
                let cancelled = results
                    .iter()
                    .filter(|result| result.state == MetadataBatchApplyState::Cancelled)
                    .count();
                self.metadata_batch_results = results;
                self.metadata_batch_preview.retain(|preview| {
                    self.metadata_batch_results.iter().any(|result| {
                        result.title_id.eq_ignore_ascii_case(&preview.title_id)
                            && matches!(
                                result.state,
                                MetadataBatchApplyState::Failed
                                    | MetadataBatchApplyState::Cancelled
                            )
                    })
                });
                self.metadata_batch_status = format!(
                    "Batch apply finished: {applied} title(s) updated, {failed} failed, {cancelled} cancelled. Backup: {}.",
                    backup_path.display()
                );
                self.refresh_database_page();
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
                self.online_status = error.clone();
                self.metadata_batch_status = error;
                self.metadata_batch_busy = false;
                self.metadata_batch_status = error;
                self.metadata_batch_busy = false;
                self.online_rx = None;
                self.online_cancel = None;
            }
            Err(mpsc::TryRecvError::Disconnected) => {
                self.online_status = "Online request stopped unexpectedly.".into();
                self.metadata_batch_status = self.online_status.clone();
                self.metadata_batch_busy = false;
                self.metadata_batch_status = self.online_status.clone();
                self.metadata_batch_busy = false;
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
        if self.applied_dark_mode != Some(self.settings.dark_mode) {
            ctx.set_visuals(if self.settings.dark_mode {
                egui::Visuals::dark()
            } else {
                egui::Visuals::light()
            });
            self.applied_dark_mode = Some(self.settings.dark_mode);
        }
        if ctx.input(|input| input.viewport().close_requested()) {
            ctx.send_viewport_cmd(egui::ViewportCommand::CancelClose);
            if self.resolve_pending_changes(ctx, "closing Aurorix") {
                self.cancel_background_work();
                ctx.send_viewport_cmd(egui::ViewportCommand::Close);
            }
        }

        self.poll_online(ctx);
        self.poll_game_data_name_results(ctx);
        self.poll_multi_install_artwork();
        let game_data_titles = self.sorted_game_data_titles();
        let mut requested_tab = self.active_tab;
        egui::TopBottomPanel::top("top").show(ctx, |ui| {
            ui.horizontal(|ui| {
                ui.heading("Aurora Asset Tool");
                ui.separator();
                ui.selectable_value(&mut requested_tab, AppTab::Assets, "Asset editor");
                ui.selectable_value(&mut requested_tab, AppTab::Database, "content.db");
            });
            ui.separator();
            ui.horizontal_wrapped(|ui| {
                ui.label("GameData:");
                ui.add(egui::TextEdit::singleline(&mut self.game_data_path).desired_width(260.0));
                if ui.button("Browse…").clicked() {
                    if let Some(path) = rfd::FileDialog::new().pick_folder() {
                        if self.resolve_pending_changes(ctx, "changing the GameData folder") {
                            self.cancel_current_online_request();
                            self.set_game_data_path(path);
                        }
                    }
                }
                if ui.button("Auto-detect USB").clicked()
                    && self.resolve_pending_changes(ctx, "changing the GameData folder")
                {
                    self.cancel_current_online_request();
                    self.discover_game_data();
                }
                if ui.button("Scan").clicked()
                    && self.resolve_pending_changes(ctx, "rescanning the GameData folder")
                {
                    self.cancel_game_data_name_lookup();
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

        if requested_tab != self.active_tab {
            if self.resolve_pending_changes(ctx, "switching tabs") {
                self.cancel_current_online_request();
                self.active_tab = requested_tab;
            } else {
                self.status = "Tab switch cancelled. Your unsaved changes were kept.".into();
            }
        }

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
                if ui.button("Open .asset").clicked() {
                    if let Some(path) = rfd::FileDialog::new()
                        .add_filter("Aurora asset", &["asset"])
                        .pick_file()
                    {
                        self.open_asset(path, ctx);
                    }
                }
                if ui
                    .add_enabled(self.asset.is_some(), egui::Button::new("Import image"))
                    .clicked()
                {
                    self.import_image(ctx);
                }
                if ui
                    .add_enabled(self.asset.is_some(), egui::Button::new("Save copy"))
                    .clicked()
                {
                    self.save_asset_copy();
                }
            });
            ui.separator();
            ui.horizontal(|ui| {
                ui.label("Asset slot:");
                egui::ComboBox::from_id_salt("asset-slot")
                    .selected_text(slot_name(self.selected_slot))
                    .show_ui(ui, |ui| {
                        for index in 0..25 {
                            if ui
                                .selectable_value(&mut self.selected_slot, index, slot_name(index))
                                .changed()
                            {
                                self.refresh_preview(ctx);
                            }
                        }
                    });
            });
            ui.horizontal(|ui| {
                ui.label("Encoding:");
                let previous = self.compression;
                let previous = self.compression;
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
                if previous != self.compression {
                    self.settings.use_compression = self.compression == ImageCompression::Bc3;
                    self.persist_settings();
                }
                if previous != self.compression {
                    self.settings.use_compression = self.compression == ImageCompression::Bc3;
                    self.persist_settings();
                }
            });
            ui.collapsing("Preferences", |ui| {
                let mut changed = false;
                changed |= ui
                    .checkbox(&mut self.settings.dark_mode, "Dark mode")
                    .changed();
                changed |= ui
                    .checkbox(
                        &mut self.settings.auto_resize_cover_art,
                        "Auto-resize cover art to 900x600",
                    )
                    .changed();
                if changed {
                    self.persist_settings();
                }
            });
            ui.collapsing("Preferences", |ui| {
                let mut changed = false;
                changed |= ui
                    .checkbox(&mut self.settings.dark_mode, "Dark mode")
                    .changed();
                changed |= ui
                    .checkbox(
                        &mut self.settings.auto_resize_cover_art,
                        "Auto-resize cover art to 900x600",
                    )
                    .changed();
                if changed {
                    self.persist_settings();
                }
            });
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
                ui.label("Title ID");
                ui.text_edit_singleline(&mut self.title_id);
                if ui.button("Look up x360db").clicked() {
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
                ui.label("Game name");
                ui.text_edit_singleline(&mut self.igdb_game_name);
            });
            ui.horizontal(|ui| {
                ui.label("Twitch Client ID");
                if ui.text_edit_singleline(&mut self.igdb_client_id).changed() {
                    self.settings.igdb_client_id = self.igdb_client_id.trim().to_owned();
                    self.persist_settings();
                }
                    self.settings.igdb_client_id = self.igdb_client_id.trim().to_owned();
                    self.persist_settings();
                }
            });
            ui.horizontal_wrapped(|ui| {
                ui.label("Client Secret");
                ui.add(egui::TextEdit::singleline(&mut self.igdb_client_secret).password(true));
                if ui.button("Save securely").clicked() {
                    self.save_igdb_credentials();
                }
                if ui.button("Remove saved secret").clicked() {
                    self.clear_igdb_credentials();
                }
                if ui.button("Save securely").clicked() {
                    self.save_igdb_credentials();
                }
                if ui.button("Remove saved secret").clicked() {
                    self.clear_igdb_credentials();
                }
                if ui.button("Search IGDB").clicked() {
                    self.start_igdb_search();
                }
            });
            if !self.settings_status.is_empty() {
                ui.label(&self.settings_status);
            }
            if !self.settings_status.is_empty() {
                ui.label(&self.settings_status);
            }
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

    fn metadata_batch_ui(&mut self, ui: &mut egui::Ui) {
        ui.separator();
        ui.heading("Batch metadata update");
        ui.horizontal_wrapped(|ui| {
            if ui
                .add_enabled(
                    self.database.is_some() && self.online_rx.is_none(),
                    egui::Button::new("Look up metadata for every title in content.db"),
                )
                .clicked()
            {
                if self.resolve_pending_changes(
                    ui.ctx(),
                    "starting another batch metadata lookup",
                ) {
                    self.start_metadata_batch_lookup();
                }
            }
            if self.online_rx.is_some() && self.metadata_batch_busy {
                if ui.button("Cancel batch operation").clicked() {
                    if let Some(cancel) = &self.online_cancel {
                        cancel.store(true, Ordering::Release);
                    }
                    self.metadata_batch_status =
                        "Cancellation requested. Completed title updates will be retained and remaining titles will be skipped.".into();
                }
            }
        });
        if !self.metadata_batch_status.is_empty() {
            ui.label(&self.metadata_batch_status);
        }
        if let Some(summary) = &self.metadata_batch_summary {
            ui.label(format!(
                "Provider results: {} original Xbox, {} x360db-only, {} supplemented, {} rated, {} unresolved.",
                summary.original_found,
                summary.xbox360_only,
                summary.xbox360_supplemented,
                summary.live_rated,
                summary.not_found
            ));
        }
        if !self.metadata_batch_items.is_empty() {
            ui.separator();
            ui.strong(format!(
                "Select fields to preview for {} matching title(s)",
                self.metadata_batch_items.len()
            ));
            let mut selection = self.metadata_batch_selection;
            ui.horizontal_wrapped(|ui| {
                ui.checkbox(&mut selection.title_name, "Title name");
                ui.checkbox(&mut selection.description, "Description");
                ui.checkbox(&mut selection.publisher, "Publisher");
                ui.checkbox(&mut selection.developer, "Developer");
                ui.checkbox(&mut selection.release_date, "Release date");
                ui.checkbox(&mut selection.live_rating, "Live rating");
                let mut live_raters_unavailable = false;
                ui.add_enabled(
                    false,
                    egui::Checkbox::new(&mut live_raters_unavailable, "Live raters unavailable"),
                );
            });
            selection.live_raters = false;
            self.metadata_batch_selection = selection;
            ui.horizontal_wrapped(|ui| {
                if ui
                    .add_enabled(
                        selection.any() && self.online_rx.is_none(),
                        egui::Button::new("Preview selected fields"),
                    )
                    .clicked()
                {
                    match self.database.as_ref().map(|database| {
                        database.preview_metadata_batch(&self.metadata_batch_items, selection)
                    }) {
                        Some(Ok(previews)) => {
                            self.metadata_batch_status = format!(
                                "{} title(s) have changes across {} field(s). Review before applying.",
                                previews.len(),
                                previews.iter().map(|preview| preview.changes.len()).sum::<usize>()
                            );
                            self.metadata_batch_preview = previews;
                            self.metadata_batch_results.clear();
                        }
                        Some(Err(error)) => {
                            self.metadata_batch_preview.clear();
                            self.metadata_batch_status = error.to_string();
                        }
                        None => {
                            self.metadata_batch_status =
                                "Open content.db before creating a batch preview.".into();
                        }
                    }
                }
                if ui
                    .add_enabled(
                        !self.metadata_batch_preview.is_empty() && self.online_rx.is_none(),
                        egui::Button::new("Back up and apply reviewed batch"),
                    )
                    .clicked()
                {
                    self.start_metadata_batch_apply();
                }
            });
        }
        if !self.metadata_batch_preview.is_empty() {
            ui.collapsing(
                format!(
                    "Review {} title(s) and {} field change(s)",
                    self.metadata_batch_preview.len(),
                    self.metadata_batch_preview
                        .iter()
                        .map(|preview| preview.changes.len())
                        .sum::<usize>()
                ),
                |ui| {
                    egui::ScrollArea::vertical()
                        .max_height(240.0)
                        .show(ui, |ui| {
                            for preview in &self.metadata_batch_preview {
                                ui.strong(format!(
                                    "{} ({}) · {}",
                                    preview
                                        .current_title_name
                                        .as_deref()
                                        .unwrap_or("(no current title name)"),
                                    preview.title_id,
                                    preview.source
                                ));
                                for change in &preview.changes {
                                    ui.label(format!(
                                        "{}: {} → {}",
                                        change.field,
                                        truncate_metadata_preview(change.old_value.as_deref(), 60),
                                        truncate_metadata_preview(Some(&change.new_value), 60)
                                    ));
                                }
                                ui.separator();
                            }
                        });
                },
            );
        }
        if !self.metadata_batch_results.is_empty() {
            ui.collapsing("Per-title apply results", |ui| {
                for result in &self.metadata_batch_results {
                    ui.label(format!(
                        "{}: {:?}, {} row(s) · {}",
                        result.title_id, result.state, result.updated_rows, result.message
                    ));
                }
            });
        }
    }

    fn database_ui(&mut self, ctx: &egui::Context) {
        egui::CentralPanel::default().show(ctx, |ui| {
            ui.horizontal(|ui| {
                if ui.button("Open content.db").clicked() {
                    if let Some(path) = rfd::FileDialog::new()
                        .add_filter("SQLite database", &["db", "sqlite", "sqlite3"])
                        .pick_file()
                    {
                        self.open_database(path, ctx);
                    }
                }
                if ui
                    .add_enabled(
                        self.database.is_some(),
                        egui::Button::new("Restore from backup..."),
                    )
                    .clicked()
                {
                    self.database_restore_pending = rfd::FileDialog::new()
                        .add_filter("SQLite backup", &["db", "sqlite", "sqlite3", "bak"])
                        .pick_file();
                }
                if !self.table_names.is_empty() {
                    let mut requested_table = self.selected_table.clone();
                    egui::ComboBox::from_id_salt("database-table")
                        .selected_text(&self.selected_table)
                        .show_ui(ui, |ui| {
                            for table in &self.table_names {
                                ui.selectable_value(&mut requested_table, table.clone(), table);
                            }
                        });
                    if requested_table != self.selected_table
                        && self.resolve_database_table_edits(ctx, "changing tables")
                    {
                        self.selected_table = requested_table;
                        self.table_offset = 0;
                        self.refresh_database_page();
                    }
                }
            });
            ui.label(&self.db_status);
            let page_total = self
                .table_page
                .as_ref()
                .map(|page| page.total_rows)
                .unwrap_or(0);
            let page_len = self
                .table_page
                .as_ref()
                .map(|page| page.rows.len())
                .unwrap_or(0);
            let last_row = self.table_offset + page_len as u64;
            let mut requested_offset = None;
            if self.table_page.is_some() {
                ui.horizontal(|ui| {
                    let first = if page_len == 0 {
                        0
                    } else {
                        self.table_offset + 1
                    };
                    ui.label(format!("Rows {first}-{last_row} of {page_total}"));
                    if ui
                        .add_enabled(self.table_offset > 0, egui::Button::new("Previous"))
                        .clicked()
                    {
                        requested_offset = Some(self.table_offset.saturating_sub(100));
                    }
                    if ui
                        .add_enabled(last_row < page_total, egui::Button::new("Next"))
                        .clicked()
                    {
                        requested_offset = Some(self.table_offset.saturating_add(100));
                    }
                });
            }
            if let Some(offset) = requested_offset {
                if self.resolve_database_table_edits(ctx, "changing database pages") {
                    self.table_offset = offset;
                    self.refresh_database_page();
                }
            }
            let has_unsaved_edits = self.table_has_unsaved_edits();
            let mut save_table_clicked = false;
            let mut discard_table_clicked = false;
            if let Some(page) = &mut self.table_page {
                egui::ScrollArea::both().show(ui, |ui| {
                    egui::Grid::new("db-grid").striped(true).show(ui, |ui| {
                        for column in &page.columns {
                            ui.strong(column);
                        }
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
                                        ui.add_sized(
                                            [100.0, 24.0],
                                            egui::TextEdit::singleline(text),
                                        );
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
                        discard_table_clicked = ui
                            .button("Discard edits and reload from database")
                            .clicked();
                    }
                });
            }
            if discard_table_clicked {
                self.discard_database_table_edits();
            }
            if save_table_clicked {
                if let (Some(original), Some(current)) = (
                    self.original_table_page.clone(),
                    self.table_page.clone(),
                ) {
                    let save_result = self.database.as_mut().expect("database is open")
                        .save_changes(&self.selected_table, &original, &current);
                    match save_result {
                        Ok(count) => {
                            let backup_status = self.database.as_ref()
                                .and_then(ContentDatabase::last_recovery_backup_path)
                                .map_or_else(String::new, |path| format!(" Recovery backup: {}.", path.display()));
                            self.db_status = format!("Saved {count} changed row(s).{backup_status}");
                            self.original_table_page = self.table_page.clone();
                            self.refresh_database_page();
                        }
                        Err(error) => {
                            let backup_status = self.database.as_ref()
                                .and_then(ContentDatabase::last_recovery_backup_path)
                                .map_or_else(
                                    || " No recovery backup was created.".to_owned(),
                                    |path| format!(" Recovery backup retained at {}.", path.display()),
                                );
                            self.db_status = format!("Save failed.{backup_status} {error}");
                        }
                    }
                }
            }
            ui.separator();
            ui.heading("Update game metadata");
            let mut metadata_changed = false;
            ui.horizontal(|ui| {
                ui.label("Title ID");
                metadata_changed |= ui.text_edit_singleline(&mut self.title_id).changed();
                if ui.button("Look up online metadata").clicked() {
                    self.start_online_lookup();
                }
            });
            if let Some(merged) = self.online_metadata.as_ref() {
                ui.label(format!(
                    "Merged provider result: {}",
                    merged.title_name.as_deref().unwrap_or(self.title_id.trim())
                ));
                if let Some(rating) = merged.live_rating {
                    ui.label(format!("x360db LiveRating: {rating:.2}"));
                }
                if ui.button("Reload merged online metadata").clicked() {
                    self.metadata = merged.clone();
                    self.metadata_preview.clear();
                    self.metadata_dirty = true;
                }
            }
            ui.horizontal(|ui| {
                ui.label("Title");
                metadata_changed |= ui
                    .text_edit_singleline(self.metadata.title_name.get_or_insert_with(String::new))
                    .changed();
            });
            ui.horizontal(|ui| {
                ui.label("Publisher");
                metadata_changed |= ui
                    .text_edit_singleline(self.metadata.publisher.get_or_insert_with(String::new))
                    .changed();
            });
            ui.horizontal(|ui| {
                ui.label("Developer");
                metadata_changed |= ui
                    .text_edit_singleline(self.metadata.developer.get_or_insert_with(String::new))
                    .changed();
            });
            ui.horizontal(|ui| {
                ui.label("Release date");
                metadata_changed |= ui
                    .text_edit_singleline(
                        self.metadata.release_date.get_or_insert_with(String::new),
                    )
                    .changed();
            });
            ui.label("Description");
            metadata_changed |= ui
                .text_edit_multiline(self.metadata.description.get_or_insert_with(String::new))
                .changed();
            if metadata_changed {
                self.metadata_preview.clear();
                self.metadata_dirty = true;
            }
            if ui
                .add_enabled(
                    self.database.is_some(),
                    egui::Button::new("Preview database changes"),
                )
                .clicked()
            {
                if let Some(database) = &self.database {
                    match database.preview_metadata(&self.title_id, &self.metadata) {
                        Ok(changes) => {
                            self.db_status = if changes.is_empty() {
                                "No metadata changes found. Confirm the Title ID and existing rows."
                                    .into()
                            } else {
                                format!(
                                    "{} metadata field(s) would change: {}",
                                    changes.len(),
                                    changes
                                        .iter()
                                        .map(|c| format!(
                                            "{} row {}: {} {:?} → {}",
                                            c.table, c.row_id, c.field, c.old_value, c.new_value
                                        ))
                                        .collect::<Vec<_>>()
                                        .join(" | ")
                                )
                            };
                            self.metadata_preview = changes;
                        }
                        Err(error) => {
                            self.metadata_preview.clear();
                            self.db_status = error.to_string();
                        }
                    }
                }
            }
            if ui
                .add_enabled(
                    self.database.is_some() && !self.metadata_preview.is_empty(),
                    egui::Button::new("Back up and apply changes"),
                )
                .clicked()
            {
                let update_result = self.database.as_mut().expect("database is open")
                    .apply_preview_changes(&self.title_id, &self.metadata_preview);
                match update_result {
                    Ok(count) => {
                        let backup_status = self.database.as_ref()
                            .and_then(ContentDatabase::last_recovery_backup_path)
                            .map_or_else(String::new, |path| format!(" Recovery backup: {}.", path.display()));
                        self.db_status = format!("Updated {count} row(s).{backup_status}");
                        self.metadata_preview.clear();
                        self.refresh_database_page();
                    }
                    Err(error) => {
                        let backup_status = self.database.as_ref()
                            .and_then(ContentDatabase::last_recovery_backup_path)
                            .map_or_else(
                                || " No recovery backup was created.".to_owned(),
                                |path| format!(" Recovery backup retained at {}.", path.display()),
                            );
                        self.db_status = format!("Database update failed.{backup_status} {error}");
                    }
                }
            }
            self.metadata_batch_ui(ui);
            self.metadata_batch_ui(ui);
        });

        if let Some(backup_path) = self.database_restore_pending.clone() {
            let mut open = true;
            let mut restore = false;
            let mut cancel = false;
            egui::Window::new("Confirm database restore")
                .collapsible(false)
                .resizable(false)
                .open(&mut open)
                .show(ctx, |ui| {
                    ui.label("Restoring will replace the currently open content.db with the selected backup.");
                    ui.label(format!("Backup: {}", backup_path.display()));
                    ui.label("Aurorix will first create a verified recovery backup of the current database. This operation should only proceed when the current editor page has no unsaved changes.");
                    ui.horizontal(|ui| {
                        if ui.button("Cancel").clicked() {
                            cancel = true;
                        }
                        if ui.button("Restore database").clicked() {
                            restore = true;
                        }
                    });
                });
            if cancel || !open {
                self.database_restore_pending = None;
            } else if restore {
                self.database_restore_pending = None;
                if self.resolve_pending_changes(ctx, "restoring a database backup") {
                    self.restore_database_backup(&backup_path);
                }
            }
        }
    }

    fn restore_database_backup(&mut self, backup_path: &Path) {
        if self.table_has_unsaved_edits() {
            self.db_status =
                "Restore cancelled. Save or discard the current table edits first.".into();
            return;
        }
        let result = self
            .database
            .as_mut()
            .ok_or_else(|| "No database is open.".to_owned())
            .and_then(|database| {
                database
                    .restore_from_backup(backup_path)
                    .map_err(|error| error.to_string())
            });
        match result {
            Ok(rollback_path) => {
                let table_names = self
                    .database
                    .as_ref()
                    .map(ContentDatabase::table_names)
                    .unwrap_or_else(|| {
                        Err(aurora_core::AssetError::Database(
                            "No database is open.".into(),
                        ))
                    });
                match table_names {
                    Ok(names) => {
                        self.table_names = names;
                        if !self.table_names.contains(&self.selected_table) {
                            self.selected_table =
                                self.table_names.first().cloned().unwrap_or_default();
                        }
                        self.table_offset = 0;
                        self.refresh_database_page();
                        self.db_status = format!(
                            "Database restored and verified. Previous database retained at {}.",
                            rollback_path.display()
                        );
                    }
                    Err(error) => {
                        self.db_status = format!(
                            "Database restored, but table refresh failed. Recovery copy: {}. {error}",
                            rollback_path.display()
                        );
                    }
                }
                self.metadata_preview.clear();
                self.metadata_batch_preview.clear();
                self.metadata_batch_results.clear();
            }
            Err(error) => {
                self.db_status = format!("Database restore failed: {error}");
            }
        }
    }

    fn restore_database_backup(&mut self, backup_path: &Path) {
        if self.table_has_unsaved_edits() {
            self.db_status =
                "Restore cancelled. Save or discard the current table edits first.".into();
            return;
        }
        let result = self
            .database
            .as_mut()
            .ok_or_else(|| "No database is open.".to_owned())
            .and_then(|database| {
                database
                    .restore_from_backup(backup_path)
                    .map_err(|error| error.to_string())
            });
        match result {
            Ok(rollback_path) => {
                let table_names = self
                    .database
                    .as_ref()
                    .map(ContentDatabase::table_names)
                    .unwrap_or_else(|| {
                        Err(aurora_core::AssetError::Database(
                            "No database is open.".into(),
                        ))
                    });
                match table_names {
                    Ok(names) => {
                        self.table_names = names;
                        if !self.table_names.contains(&self.selected_table) {
                            self.selected_table =
                                self.table_names.first().cloned().unwrap_or_default();
                        }
                        self.table_offset = 0;
                        self.refresh_database_page();
                        self.db_status = format!(
                            "Database restored and verified. Previous database retained at {}.",
                            rollback_path.display()
                        );
                    }
                    Err(error) => {
                        self.db_status = format!(
                            "Database restored, but table refresh failed. Recovery copy: {}. {error}",
                            rollback_path.display()
                        );
                    }
                }
                self.metadata_preview.clear();
                self.metadata_batch_preview.clear();
                self.metadata_batch_results.clear();
            }
            Err(error) => {
                self.db_status = format!("Database restore failed: {error}");
            }
        }
    }
}

fn resize_cover_to_fit(
    source: &image::RgbaImage,
    target_width: u32,
    target_height: u32,
) -> image::RgbaImage {
    let scale = (target_width as f64 / source.width() as f64)
        .min(target_height as f64 / source.height() as f64);
    let width = ((source.width() as f64 * scale).round() as u32).max(1);
    let height = ((source.height() as f64 * scale).round() as u32).max(1);
    let resized = image::imageops::resize(
        source,
        width,
        height,
        image::imageops::FilterType::CatmullRom,
    );
    let mut canvas = image::RgbaImage::new(target_width, target_height);
    let x = i64::from((target_width - width) / 2);
    let y = i64::from((target_height - height) / 2);
    image::imageops::overlay(&mut canvas, &resized, x, y);
    canvas
}

#[cfg(test)]
mod cover_resize_tests {
    use super::resize_cover_to_fit;
    use image::{Rgba, RgbaImage};

    #[test]
    fn cover_resize_preserves_aspect_and_centers_on_transparent_canvas() {
        let source = RgbaImage::from_pixel(1000, 1000, Rgba([20, 40, 60, 255]));

        let output = resize_cover_to_fit(&source, 900, 600);

        assert_eq!((output.width(), output.height()), (900, 600));
        assert_eq!(*output.get_pixel(149, 300), Rgba([0, 0, 0, 0]));
        assert_eq!(*output.get_pixel(150, 300), Rgba([20, 40, 60, 255]));
        assert_eq!(*output.get_pixel(749, 300), Rgba([20, 40, 60, 255]));
        assert_eq!(*output.get_pixel(750, 300), Rgba([0, 0, 0, 0]));
    }

    #[test]
    fn cover_resize_can_upscale_a_small_source_like_the_csharp_implementation() {
        let source = RgbaImage::from_pixel(100, 50, Rgba([80, 90, 100, 255]));

        let output = resize_cover_to_fit(&source, 900, 600);

        assert_eq!((output.width(), output.height()), (900, 600));
        assert_eq!(*output.get_pixel(450, 300), Rgba([80, 90, 100, 255]));
        assert_eq!(*output.get_pixel(450, 0), Rgba([0, 0, 0, 0]));
    }
}

fn truncate_metadata_preview(value: Option<&str>, max_chars: usize) -> String {
    let Some(value) = value else {
        return "(NULL)".into();
    };
    let mut value = value.to_owned();
    if value.chars().count() > max_chars {
        value = value.chars().take(max_chars).collect::<String>() + "…";
    }
    value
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

fn slot_name(index: usize) -> &'static str {
    match index {
        0 => "Icon",
        1 => "Banner",
        2 => "Boxart",
        3 => "Slot",
        4 => "Background",
        5 => "Screenshot 1",
        6 => "Screenshot 2",
        7 => "Screenshot 3",
        8 => "Screenshot 4",
        9 => "Screenshot 5",
        10 => "Screenshot 6",
        11 => "Screenshot 7",
        12 => "Screenshot 8",
        13 => "Screenshot 9",
        14 => "Screenshot 10",
        15 => "Screenshot 11",
        16 => "Screenshot 12",
        17 => "Screenshot 13",
        18 => "Screenshot 14",
        19 => "Screenshot 15",
        20 => "Screenshot 16",
        21 => "Screenshot 17",
        22 => "Screenshot 18",
        23 => "Screenshot 19",
        _ => "Screenshot 20",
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
        time::{SystemTime, UNIX_EPOCH},
    };

    fn test_directory() -> PathBuf {
        let unique = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .unwrap()
            .as_nanos();
        let path = std::env::temp_dir().join(format!(
            "aurorix-gamedata-app-{}-{unique}",
            std::process::id()
        ));
        fs::create_dir_all(&path).unwrap();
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
    use std::fs;

    fn test_directory() -> std::path::PathBuf {
        let unique = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap()
            .as_nanos();
        let directory = std::env::temp_dir().join(format!(
            "aurorix-save-copy-path-{}-{unique}",
            std::process::id()
        ));
        fs::create_dir_all(&directory).unwrap();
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
    use std::sync::atomic::{AtomicBool, Ordering};

    #[test]
    fn cancellation_before_start_skips_the_network_operation() {
        let cancelled = AtomicBool::new(true);
        let called = std::cell::Cell::new(false);

        let result = run_online_operation(&cancelled, |_| {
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
        let cancelled = AtomicBool::new(false);

        let result = run_online_operation(&cancelled, |_| {
            cancelled.store(true, Ordering::Release);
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
        let cancelled = AtomicBool::new(false);

        let result = run_online_operation(&cancelled, |_| {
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
            title_id: 1,
            title_id: 1,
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
        let unique = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .expect("system clock should be after Unix epoch")
            .as_nanos();
        let directory = std::env::temp_dir().join(format!(
            "aurorix-replace-file-{}-{unique}",
            std::process::id()
        ));
        fs::create_dir_all(&directory).expect("create test directory");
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
mod unsaved_change_decision_tests {
    use super::{
        decision_allows_transition, unsaved_change_decision, AuroraApp, UnsavedChangeDecision,
    };
    use std::sync::{
        atomic::{AtomicBool, Ordering},
        Arc,
    };

    #[test]
    fn message_dialog_yes_no_cancel_map_to_save_discard_cancel() {
        assert_eq!(
            unsaved_change_decision(rfd::MessageDialogResult::Yes),
            UnsavedChangeDecision::Save
        );
        assert_eq!(
            unsaved_change_decision(rfd::MessageDialogResult::No),
            UnsavedChangeDecision::Discard
        );
        assert_eq!(
            unsaved_change_decision(rfd::MessageDialogResult::Cancel),
            UnsavedChangeDecision::Cancel
        );
    }

    #[test]
    fn save_only_allows_transition_after_successful_save() {
        assert!(decision_allows_transition(
            UnsavedChangeDecision::Save,
            true
        ));
        assert!(!decision_allows_transition(
            UnsavedChangeDecision::Save,
            false
        ));
    }

    #[test]
    fn discard_allows_transition_and_cancel_always_blocks_it() {
        assert!(decision_allows_transition(
            UnsavedChangeDecision::Discard,
            true
        ));
        assert!(decision_allows_transition(
            UnsavedChangeDecision::Discard,
            false
        ));
        assert!(!decision_allows_transition(
            UnsavedChangeDecision::Cancel,
            true
        ));
        assert!(!decision_allows_transition(
            UnsavedChangeDecision::Cancel,
            false
        ));
    }

    #[test]
    fn every_editable_draft_is_counted_as_pending_for_navigation() {
        let mut app = AuroraApp::default();
        assert!(!app.has_pending_changes());

        app.asset_dirty = true;
        assert!(app.has_pending_changes());
        app.asset_dirty = false;

        app.metadata_dirty = true;
        assert!(app.has_pending_changes());
        app.metadata_dirty = false;

        app.metadata_batch_preview.push(aurora_core::database::MetadataChange {
            table: "ContentItems".into(),
            row_id: 1,
            title_id: 0x53450001,
            field: "TitleName".into(),
            old_value: Some("Old".into()),
            new_value: Some("New".into()),
        });
        assert!(app.has_pending_changes());
    }

    #[test]
    fn active_batch_operation_is_cancelled_before_navigation_without_discarding_drafts() {
        let mut app = AuroraApp::default();
        let cancellation = Arc::new(AtomicBool::new(false));
        app.metadata_batch_busy = true;
        app.online_cancel = Some(Arc::clone(&cancellation));
        app.metadata_dirty = true;
        app.asset_dirty = true;

        let allowed =
            app.resolve_pending_changes(&eframe::egui::Context::default(), "switching tabs");

        assert!(!allowed);
        assert!(cancellation.load(Ordering::Acquire));
        assert!(app.metadata_batch_busy);
        assert!(app.metadata_dirty);
        assert!(app.asset_dirty);
        assert!(app.online_cancel.is_some());
    }
}


#[derive(Clone, Copy, Default, PartialEq, Eq)]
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

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum UnsavedChangeDecision {
    Save,
    Discard,
    Cancel,
}

fn unsaved_change_decision(result: rfd::MessageDialogResult) -> UnsavedChangeDecision {
    match result {
        rfd::MessageDialogResult::Yes => UnsavedChangeDecision::Save,
        rfd::MessageDialogResult::No => UnsavedChangeDecision::Discard,
        _ => UnsavedChangeDecision::Cancel,
    }
}

fn decision_allows_transition(decision: UnsavedChangeDecision, save_succeeded: bool) -> bool {
    match decision {
        UnsavedChangeDecision::Save => save_succeeded,
        UnsavedChangeDecision::Discard => true,
        UnsavedChangeDecision::Cancel => false,
    }
}

#[derive(Clone, Copy, Default, PartialEq, Eq)]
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
    fn new() -> Self {
        let mut app = Self::default();
        app.settings_path = AppSettings::default_path();
        let credential_manager = CredentialManager::new(OsCredentialBackend);
        if let Some(settings_path) = app.settings_path.as_deref() {
            match AppSettings::load_with_legacy(
                settings_path,
                AppSettings::legacy_windows_path().as_deref(),
                &credential_manager,
            ) {
                Ok((settings, secret, warning)) => {
                    app.settings = settings;
                    app.igdb_client_id = app.settings.igdb_client_id.clone();
                    app.igdb_client_secret = secret.unwrap_or_default();
                    app.compression = if app.settings.use_compression {
                        ImageCompression::Bc3
                    } else {
                        ImageCompression::Argb
                    };
                    if let Some(warning) = warning {
                        app.settings_status = format!("Preferences loaded. {warning}");
                    }
                }
                Err(error) => {
                    app.settings_status =
                        format!("Preferences could not be loaded. Defaults are active: {error}");
                }
            }
        } else {
            app.settings_status =
                "No per-user settings directory is available on this system.".into();
            if let Ok(secret) = credential_manager.load_igdb_secret() {
                app.igdb_client_secret = secret.unwrap_or_default();
            }
        }

        let stored_game_data = app
            .settings
            .game_data_path
            .as_deref()
            .map(PathBuf::from)
            .filter(|path| path.is_dir());
        if let Some(path) = stored_game_data {
            app.set_game_data_path(path);
        } else if let Some(settings_file) = game_data_ui::default_settings_file() {
        let credential_manager = CredentialManager::new(OsCredentialBackend);
        if let Some(settings_path) = app.settings_path.as_deref() {
            match AppSettings::load_with_legacy(
                settings_path,
                AppSettings::legacy_windows_path().as_deref(),
                &credential_manager,
            ) {
                Ok((settings, secret, warning)) => {
                    app.settings = settings;
                    app.igdb_client_id = app.settings.igdb_client_id.clone();
                    app.igdb_client_secret = secret.unwrap_or_default();
                    app.compression = if app.settings.use_compression {
                        ImageCompression::Bc3
                    } else {
                        ImageCompression::Argb
                    };
                    if let Some(warning) = warning {
                        app.settings_status = format!("Preferences loaded. {warning}");
                    }
                }
                Err(error) => {
                    app.settings_status =
                        format!("Preferences could not be loaded. Defaults are active: {error}");
                }
            }
        } else {
            app.settings_status =
                "No per-user settings directory is available on this system.".into();
            if let Ok(secret) = credential_manager.load_igdb_secret() {
                app.igdb_client_secret = secret.unwrap_or_default();
            }
        }

        let stored_game_data = app
            .settings
            .game_data_path
            .as_deref()
            .map(PathBuf::from)
            .filter(|path| path.is_dir());
        if let Some(path) = stored_game_data {
            app.set_game_data_path(path);
        } else if let Some(settings_file) = game_data_ui::default_settings_file() {
            if let Some(path) = game_data_ui::load_last_valid_game_data_path(&settings_file) {
                app.set_game_data_path(path);
            }
        }
        app
    }

    fn persist_settings(&mut self) {
        let Some(path) = self.settings_path.as_deref() else {
            self.settings_status =
                "Preferences cannot be saved because the user settings directory is unavailable."
                    .into();
            return;
        };
        match self.settings.save_to_path(path) {
            Ok(()) => {
                if self.settings_status.is_empty() || self.settings_status == "Settings saved." {
                    self.settings_status = "Settings saved.".into();
                }
            }
            Err(error) => {
                self.settings_status = format!("Could not save preferences: {error}");
            }
        }
    }

    fn save_igdb_credentials(&mut self) {
        self.settings.igdb_client_id = self.igdb_client_id.trim().to_owned();
        self.persist_settings();
        let secret = self.igdb_client_secret.trim().to_owned();
        let manager = CredentialManager::new(OsCredentialBackend);
        match manager.save_igdb_secret(&secret) {
            Ok(()) => {
                self.settings_status =
                    "IGDB Client ID saved to preferences. Client Secret saved to the OS credential vault."
                        .into();
            }
            Err(error) => {
                self.settings_status = format!(
                    "The Client ID was saved if the settings write succeeded, but the Client Secret was not saved: {error}"
                );
            }
        }
    }

    fn clear_igdb_credentials(&mut self) {
        let manager = CredentialManager::new(OsCredentialBackend);
        match manager.clear_igdb_secret() {
            Ok(_) => {
                self.igdb_client_secret.clear();
                self.settings_status =
                    "Saved IGDB Client Secret removed from the OS credential vault.".into();
            }
            Err(error) => {
                self.settings_status =
                    format!("Could not remove the saved IGDB Client Secret: {error}");
            }
        }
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
                            None => Err("Original Xbox/MobCat client could not be initialized".into()),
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
                    self.settings.game_data_path = Some(path.display().to_string());
                    self.persist_settings();
                    self.settings.game_data_path = Some(path.display().to_string());
                    self.persist_settings();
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
        let Some(kind) = artwork_kind_for_slot(self.selected_slot) else {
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
            &[self.selected_slot],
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
        self.preview = self.asset.as_ref().and_then(|asset| {
            asset
                .preview_image(self.selected_slot)
                .ok()
                .flatten()
                .map(|image| {
                    let size = [image.width() as usize, image.height() as usize];
                    let color = egui::ColorImage::from_rgba_unmultiplied(size, image.as_raw());
                    ctx.load_texture("asset-preview", color, egui::TextureOptions::LINEAR)
                })
        });
    }

    fn prompt_unsaved_change(title: &str, description: &str) -> UnsavedChangeDecision {
        unsaved_change_decision(
            rfd::MessageDialog::new()
                .set_title(title)
                .set_description(description)
                .set_buttons(rfd::MessageButtons::YesNoCancel)
                .show(),
        )
    }

    fn save_database_table_edits(&mut self) -> bool {
        if !self.table_has_unsaved_edits() {
            return true;
        }
        let (Some(original), Some(current)) = (
            self.original_table_page.clone(),
            self.table_page.clone(),
        ) else {
            self.db_status =
                "The current database page cannot be saved. Reload it before continuing.".into();
            return false;
        };
        if self.database.is_none() {
            self.db_status = "No database is open. The table edits were kept.".into();
            return false;
        }
        let result = self
            .database
            .as_mut()
            .expect("database was checked above")
            .save_changes(&self.selected_table, &original, &current);
        match result {
            Ok(count) => {
                let backup_status = self
                    .database
                    .as_ref()
                    .and_then(ContentDatabase::last_recovery_backup_path)
                    .map_or_else(String::new, |path| {
                        format!(" Recovery backup: {}.", path.display())
                    });
                self.original_table_page = Some(current);
                self.refresh_database_page();
                self.db_status = format!("Saved {count} changed row(s).{backup_status}");
                true
            }
            Err(error) => {
                let backup_status = self
                    .database
                    .as_ref()
                    .and_then(ContentDatabase::last_recovery_backup_path)
                    .map_or_else(
                        " No recovery backup was created.".to_owned(),
                        |path| format!(" Recovery backup retained at {}.", path.display()),
                    );
                self.db_status = format!("Save failed.{backup_status} {error}");
                false
            }
        }
    }

    fn discard_database_table_edits(&mut self) {
        if let Some(database) = &self.database {
            match database.page(&self.selected_table, 100, self.table_offset) {
                Ok(page) => {
                    self.original_table_page = Some(page.clone());
                    self.table_page = Some(page);
                    self.db_status =
                        "Unsaved database table edits were discarded. The current database rows were reloaded.".into();
                }
                Err(error) => {
                    self.table_page = self.original_table_page.clone();
                    self.db_status = format!(
                        "Unsaved database table edits were discarded, but the page could not be reloaded: {error}"
                    );
                }
            }
        } else {
            self.table_page = self.original_table_page.clone();
            self.db_status = "Unsaved database table edits were discarded.".into();
        }
    }

    fn save_metadata_edits(&mut self) -> bool {
        if !self.metadata_dirty {
            return true;
        }
        let Some(database) = self.database.as_ref() else {
            self.db_status =
                "Open content.db before saving the metadata edits. Your edits were kept.".into();
            return false;
        };
        let preview = match database.preview_metadata(&self.title_id, &self.metadata) {
            Ok(preview) => preview,
            Err(error) => {
                self.db_status = format!("Metadata preview failed. Your edits were kept: {error}");
                return false;
            }
        };
        if preview.is_empty() {
            self.metadata_preview.clear();
            self.metadata_dirty = false;
            self.db_status = "No database metadata changes were needed.".into();
            return true;
        }
        let summary = preview
            .iter()
            .take(12)
            .map(|change| format!("{} row {}: {}", change.table, change.row_id, change.field))
            .collect::<Vec<_>>()
            .join("\n");
        let confirmation = rfd::MessageDialog::new()
            .set_title("Apply metadata changes")
            .set_description(format!(
                "Apply {} reviewed metadata field change(s) to Title ID {}?\n\n{}{}",
                preview.len(),
                self.title_id,
                summary,
                if preview.len() > 12 { "\n…" } else { "" }
            ))
            .set_buttons(rfd::MessageButtons::YesNo)
            .show();
        if confirmation != rfd::MessageDialogResult::Yes {
            self.db_status = "Metadata save was cancelled. Your edits were kept.".into();
            return false;
        }

        let Some(path) = self.database_path.clone() else {
            self.db_status =
                "The database path is unavailable. Your metadata edits were kept.".into();
            return false;
        };
        let backup_path = unique_database_backup_path(&path);
        if let Err(error) = self
            .database
            .as_ref()
            .expect("database is open")
            .backup_to(&backup_path)
        {
            self.db_status = format!("Backup failed. Metadata was not applied: {error}");
            return false;
        }
        match self
            .database
            .as_mut()
            .expect("database is open")
            .apply_preview_changes(&self.title_id, &preview)
        {
            Ok(count) => {
                self.metadata_preview.clear();
                self.metadata_dirty = false;
                self.refresh_database_page();
                self.db_status = format!(
                    "Applied {count} metadata row update(s). Backup: {}.",
                    backup_path.display()
                );
                true
            }
            Err(error) => {
                self.db_status = format!(
                    "Metadata apply failed. Backup remains at {}. Your draft was kept: {error}",
                    backup_path.display()
                );
                false
            }
        }
    }

    fn discard_metadata_edits(&mut self) {
        self.metadata = GameMetadata::default();
        self.metadata_preview.clear();
        self.metadata_dirty = false;
        self.db_status = "Unsaved metadata edits were discarded.".into();
    }

    fn discard_asset_changes(&mut self, ctx: &egui::Context) -> bool {
        if !self.asset_dirty {
            return true;
        }
        let Some(path) = self
            .asset_saved_path
            .clone()
            .or_else(|| self.asset_path.clone())
        else {
            self.status = "The original asset path is unavailable. The edits were kept.".into();
            return false;
        };
        let restored = std::fs::File::open(&path)
            .map_err(aurora_core::AssetError::from)
            .and_then(AssetFile::read);
        match restored {
            Ok(asset) => {
                self.asset = Some(asset);
                self.asset_dirty = false;
                self.asset_generation = self.asset_generation.wrapping_add(1);
                self.refresh_preview(ctx);
                self.status =
                    "Unsaved asset edits were discarded. The original file was reloaded.".into();
                true
            }
            Err(error) => {
                self.status =
                    format!("Could not reload the original asset. Your edits were kept: {error}");
                false
            }
        }
    }

    fn resolve_database_table_edits(
        &mut self,
        ctx: &egui::Context,
        context: &str,
    ) -> bool {
        self.resolve_pending_changes(ctx, context)
    }

    fn has_pending_changes(&self) -> bool {
        self.table_has_unsaved_edits()
            || self.metadata_dirty
            || !self.metadata_batch_preview.is_empty()
            || self.asset_dirty
    }

    /// Gathers every decision before saving or discarding anything. This prevents a
    /// Cancel on the second prompt from silently discarding state accepted by the first.
    fn resolve_pending_changes(&mut self, ctx: &egui::Context, context: &str) -> bool {
        if self.metadata_batch_busy {
            if let Some(cancel) = &self.online_cancel {
                cancel.store(true, Ordering::Release);
            }
            self.metadata_batch_status =
                "Cancellation requested. Wait for the batch operation to finish before navigating or closing.".into();
            return false;
        }
        if !self.has_pending_changes() {
            return true;
        }

        let database_decision = if self.table_has_unsaved_edits() {
            Some(Self::prompt_unsaved_change(
                "Unsaved database changes",
                &format!(
                    "Save database table edits before {context}? Choose No to discard them, or Cancel to stay here."
                ),
            ))
        } else {
            None
        };
        if database_decision == Some(UnsavedChangeDecision::Cancel) {
            self.db_status = "Navigation cancelled. Your database edits were kept.".into();
            return false;
        }

        let metadata_decision = if self.metadata_dirty {
            Some(Self::prompt_unsaved_change(
                "Unsaved metadata changes",
                &format!(
                    "Apply the metadata draft to the currently open content.db before {context}? Choose No to discard it, or Cancel to stay here."
                ),
            ))
        } else {
            None
        };
        if metadata_decision == Some(UnsavedChangeDecision::Cancel) {
            self.db_status = "Navigation cancelled. Your metadata draft was kept.".into();
            return false;
        }

        let batch_decision = if !self.metadata_batch_preview.is_empty() {
            Some(Self::prompt_unsaved_change(
                "Unapplied batch metadata preview",
                &format!(
                    "Apply the {} reviewed batch metadata title(s) before {context}? Choose No to discard the preview, or Cancel to stay here.",
                    self.metadata_batch_preview.len()
                ),
            ))
        } else {
            None
        };
        if batch_decision == Some(UnsavedChangeDecision::Cancel) {
            self.metadata_batch_status = "Navigation cancelled. The batch preview was kept.".into();
            return false;
        }

        let asset_decision = if self.asset_dirty {
            Some(Self::prompt_unsaved_change(
                "Unsaved asset changes",
                &format!(
                    "Save a copy of the edited asset before {context}? Choose No to discard the edits, or Cancel to stay here."
                ),
            ))
        } else {
            None
        };
        if asset_decision == Some(UnsavedChangeDecision::Cancel) {
            self.status = "Navigation cancelled. Your asset edits were kept.".into();
            return false;
        }

        // A batch apply is asynchronous and must finish before navigation. Starting it is
        // equivalent to choosing Save, but the current view remains open until the report arrives.
        if batch_decision == Some(UnsavedChangeDecision::Save) {
            self.start_metadata_batch_apply();
            self.metadata_batch_status =
                "Batch apply started. Navigation will be available after its per-title results are reported.".into();
            return false;
        }

        if let Some(decision) = database_decision {
            let save_succeeded = if decision == UnsavedChangeDecision::Save {
                self.save_database_table_edits()
            } else {
                true
            };
            if !decision_allows_transition(decision, save_succeeded) {
                return false;
            }
        }
        if let Some(decision) = metadata_decision {
            let save_succeeded = if decision == UnsavedChangeDecision::Save {
                self.save_metadata_edits()
            } else {
                true
            };
            if !decision_allows_transition(decision, save_succeeded) {
                return false;
            }
        }
        if let Some(decision) = asset_decision {
            let save_succeeded = if decision == UnsavedChangeDecision::Save {
                self.save_asset_copy()
            } else {
                true
            };
            if !decision_allows_transition(decision, save_succeeded) {
                return false;
            }
        }

        if database_decision == Some(UnsavedChangeDecision::Discard) {
            self.discard_database_table_edits();
        }
        if metadata_decision == Some(UnsavedChangeDecision::Discard) {
            self.discard_metadata_edits();
        }
        if batch_decision == Some(UnsavedChangeDecision::Discard) {
            self.metadata_batch_preview.clear();
            self.metadata_batch_status = "The unapplied batch preview was discarded.".into();
        }
        if asset_decision == Some(UnsavedChangeDecision::Discard)
            && !self.discard_asset_changes(ctx)
        {
            return false;
        }
        true
    }

    fn cancel_background_work(&mut self) {
        self.cancel_current_online_request();
        self.cancel_game_data_name_lookup();
    }

    fn open_asset(&mut self, path: PathBuf, ctx: &egui::Context) {
        let asset = match std::fs::File::open(&path)
            .map_err(aurora_core::AssetError::from)
            .and_then(AssetFile::read)
        {
            Ok(asset) => asset,
            Err(error) => {
                self.status = format!("Could not open asset: {error}");
                return;
            }
        };
        if !self.resolve_pending_changes(ctx, "opening another asset") {
            self.status = "Opening another asset was cancelled. Your changes were kept.".into();
            return;
        }

        let canonical_path = std::fs::canonicalize(&path).unwrap_or_else(|_| path.clone());
        self.cancel_current_online_request();
        self.asset = Some(asset);
        self.asset_path = Some(canonical_path.clone());
        self.asset_saved_path = Some(canonical_path);
        self.asset_dirty = false;
        self.asset_generation = self.asset_generation.wrapping_add(1);
        self.status = format!("Loaded {}", path.display());
        self.refresh_preview(ctx);
    }

    fn save_asset_copy(&mut self) -> bool {
        if !self.asset_dirty {
            return true;
        }
        let Some(asset) = &self.asset else {
            self.status = "There is no edited asset to save.".into();
            return false;
        };
        let Some(path) = rfd::FileDialog::new()
            .add_filter("Aurora asset", &["asset"])
            .set_file_name("asset-copy.asset")
            .save_file()
        else {
            self.status = "Save cancelled. The asset edits were kept.".into();
            return false;
        };
        if self
            .asset_path
            .as_deref()
            .is_some_and(|source| same_existing_file(source, &path))
        {
            self.status =
                "Saving over the original asset is disabled. Choose a different destination."
                    .into();
            return false;
        }
        let (temp, mut file) = match create_temp_asset_file(&path) {
            Ok(created) => created,
            Err(error) => {
                self.status = format!("Save failed: {error}");
                return false;
            }
        };
        let result = asset
            .write(&mut file)
            .and_then(|()| file.sync_all().map_err(aurora_core::AssetError::from));
        drop(file);

        match result {
            Ok(()) => match replace_file(&temp, &path) {
                Ok(()) => {
                    self.asset_dirty = false;
                    self.asset_saved_path = Some(path.clone());
                    self.status = format!("Saved {}", path.display());
                    true
                }
                Err(error) => {
                    let _ = std::fs::remove_file(&temp);
                    self.status = format!("Save failed: {error}");
                    false
                }
            },
            Err(error) => {
                let _ = std::fs::remove_file(&temp);
                self.status = format!("Save failed: {error}");
                false
            }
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
        let resized = self.selected_slot == 2 && self.settings.auto_resize_cover_art;
        if resized {
            image = resize_cover_to_fit(&image, 900, 600);
        }
        let resized = self.selected_slot == 2 && self.settings.auto_resize_cover_art;
        if resized {
            image = resize_cover_to_fit(&image, 900, 600);
        }
        let Some(asset) = &mut self.asset else { return };
        match asset.replace_image(self.selected_slot, &image, self.compression.texture_mode()) {
            Ok(()) => {
                self.asset_dirty = true;
                self.asset_generation = self.asset_generation.wrapping_add(1);
                self.status = if resized {
                    format!(
                        "Resized and encoded cover to 900x600 in slot {}.",
                        self.selected_slot
                    )
                } else {
                    format!(
                        "Encoded {}x{} image into slot {}",
                        image.width(),
                        image.height(),
                        self.selected_slot
                    )
                };
                    format!(
                        "Encoded {}x{} image into slot {}",
                        image.width(),
                        image.height(),
                        self.selected_slot
                    )
                };
                self.refresh_preview(ctx);
            }
            Err(error) => self.status = format!("Image replacement failed: {error}"),
        }
    }

    fn open_database(&mut self, path: PathBuf, ctx: &egui::Context) {
        let database = match ContentDatabase::open(&path) {
            Ok(database) => database,
            Err(error) => {
                self.db_status = format!("Could not open database: {error}");
                return;
            }
        };
        let tables = match database.table_names() {
            Ok(tables) => tables,
            Err(error) => {
                self.db_status = format!("Could not list tables: {error}");
                return;
            }
        };
        if !self.resolve_pending_changes(ctx, "opening another database") {
            self.db_status =
                "Opening another database was cancelled. Your changes were kept.".into();
            return;
        }

        self.cancel_current_online_request();
        self.clear_metadata_preview();
        self.metadata_batch_preview.clear();
        self.metadata_batch_results.clear();
        self.metadata_dirty = false;
        self.metadata = GameMetadata::default();
        self.selected_table = tables.first().cloned().unwrap_or_default();
        self.table_names = tables;
        self.database = Some(database);
        self.database_path = Some(path.clone());
        self.table_offset = 0;
        self.original_table_page = None;
        self.table_page = None;
        self.db_status = format!("Opened {}", path.display());
        self.refresh_database_page();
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
        self.online_metadata = None;
        let id = self.title_id.trim().to_owned();
        let (rx, cancel) = spawn_online_worker(move |cancelled| {
            let original_result =
                OriginalXboxClient::new().and_then(|client| client.get_game_info(&id, cancelled));
            let original_error = original_result.as_ref().err().map(ToString::to_string);
            let original = original_result.ok().flatten();

            let fallback_result =
                if aurora_core::original_xbox::should_query_x360db_fallback(original.as_ref()) {
                    X360DbClient::new().and_then(|client| client.get_game_info(&id))
                } else {
                    Ok(None)
                };
            let fallback_error = fallback_result.as_ref().err().map(ToString::to_string);
            let fallback = fallback_result.ok().flatten();

            if original.is_none() && fallback.is_none() {
                let reason = original_error
                    .or(fallback_error)
                    .unwrap_or_else(|| "No exact Original Xbox or x360db match was found.".into());
                return Err(reason);
            }

            let merged = aurora_core::original_xbox::merge_metadata(
                &id,
                original.as_ref(),
                fallback.as_ref(),
            )
            .map_err(|error| error.to_string())?;
            Ok(OnlineResult::Info(Box::new(fallback), merged, id.clone()))
        });
        self.online_rx = Some(rx);
        self.online_cancel = Some(cancel);
        self.online_status = "Searching MobCat and the synopsis workbook, then supplementing missing fields and LiveRating from x360db...".into();
    }

    fn start_metadata_batch_lookup(&mut self) {
        self.cancel_current_online_request();
        if self.block_if_online_request_running() {
            return;
        }
        let Some(database) = self.database.as_ref() else {
            self.metadata_batch_status = "Open content.db before starting a batch lookup.".into();
            return;
        };
        let title_ids = match database.all_title_ids_hex() {
            Ok(ids) => ids,
            Err(error) => {
                self.metadata_batch_status =
                    format!("Could not enumerate content.db Title IDs: {error}");
                return;
            }
        };
        if title_ids.is_empty() {
            self.metadata_batch_status =
                "No valid Title IDs were found in ContentItems or DvdCache.".into();
            self.metadata_batch_items.clear();
            self.metadata_batch_preview.clear();
            self.metadata_batch_results.clear();
            self.metadata_batch_summary = None;
            return;
        }

        self.metadata_batch_items.clear();
        self.metadata_batch_preview.clear();
        self.metadata_batch_results.clear();
        self.metadata_batch_summary = None;
        self.metadata_batch_busy = true;
        self.metadata_batch_status = format!(
            "Looking up Original Xbox and x360db metadata for {} titles...",
            title_ids.len()
        );

        let (rx, cancel) = spawn_online_worker(move |cancelled| {
            let original_client = OriginalXboxClient::new().ok();
            let xbox360_client = X360DbClient::new().ok();
            let records = (0..title_ids.len())
                .map(|_| Mutex::new(MetadataBatchLookupRecord::default()))
                .collect::<Vec<_>>();

            let original_next = std::sync::atomic::AtomicUsize::new(0);
            thread::scope(|scope| {
                for _ in 0..3 {
                    let records = &records;
                    let title_ids = &title_ids;
                    let next = &original_next;
                    let client = original_client.as_ref();
                    scope.spawn(move || loop {
                        if cancelled.load(Ordering::Acquire) {
                            break;
                        }
                        let index = next.fetch_add(1, Ordering::Relaxed);
                        if index >= title_ids.len() {
                            break;
                        }
                        let result =
                            client.map(|client| client.get_game_info(&title_ids[index], cancelled));
                        let mut record = records[index]
                            .lock()
                            .unwrap_or_else(|poisoned| poisoned.into_inner());
                        match result {
                            Some(Ok(info)) => record.original = info,
                            Some(Err(error)) => {
                                record.original_error = true;
                                if error.to_string().to_ascii_lowercase().contains("cancelled") {
                                    break;
                                }
                            }
                            None => record.original_error = true,
                        }
                    });
                }
            });
            if cancelled.load(Ordering::Acquire) {
                return Err(
                    "Batch metadata lookup cancelled during Original Xbox requests.".into(),
                );
            }

            let xbox360_next = std::sync::atomic::AtomicUsize::new(0);
            thread::scope(|scope| {
                for _ in 0..5 {
                    let records = &records;
                    let title_ids = &title_ids;
                    let next = &xbox360_next;
                    let client = xbox360_client.as_ref();
                    scope.spawn(move || loop {
                        if cancelled.load(Ordering::Acquire) {
                            break;
                        }
                        let index = next.fetch_add(1, Ordering::Relaxed);
                        if index >= title_ids.len() {
                            break;
                        }
                        let result = client.map(|client| client.get_game_info(&title_ids[index]));
                        let mut record = records[index]
                            .lock()
                            .unwrap_or_else(|poisoned| poisoned.into_inner());
                        match result {
                            Some(Ok(info)) => record.xbox360 = info,
                            Some(Err(_)) | None => record.xbox360_error = true,
                        }
                    });
                }
            });

            let mut items = Vec::new();
            let mut summary = MetadataBatchLookupSummary {
                total: title_ids.len(),
                ..MetadataBatchLookupSummary::default()
            };
            for (index, record) in records.into_iter().enumerate() {
                let record = record
                    .into_inner()
                    .unwrap_or_else(|poisoned| poisoned.into_inner());
                if record.original.is_some() {
                    summary.original_found += 1;
                }
                if record.original.is_some() && record.xbox360.is_some() {
                    summary.xbox360_supplemented += 1;
                } else if record.original.is_none() && record.xbox360.is_some() {
                    summary.xbox360_only += 1;
                }
                if record
                    .xbox360
                    .as_ref()
                    .and_then(|info| {
                        aurora_core::original_xbox::parse_live_rating(info.user_rating.as_deref())
                    })
                    .is_some()
                {
                    summary.live_rated += 1;
                }
                summary.original_errors += usize::from(record.original_error);
                summary.xbox360_errors += usize::from(record.xbox360_error);
                let lookup_failed = record.original_error || record.xbox360_error;
                summary.lookup_error_games += usize::from(lookup_failed);

                if record.original.is_none() && record.xbox360.is_none() {
                    if lookup_failed {
                        summary.unresolved_error_games += 1;
                    } else {
                        summary.not_found += 1;
                    }
                    continue;
                }
                let metadata = aurora_core::original_xbox::merge_metadata(
                    &title_ids[index],
                    record.original.as_ref(),
                    record.xbox360.as_ref(),
                )
                .map_err(|error| {
                    format!("Could not merge metadata for {}: {error}", title_ids[index])
                })?;
                let source = match (record.original.is_some(), record.xbox360.is_some()) {
                    (true, true) => "Original Xbox + x360db",
                    (true, false) => "Original Xbox",
                    (false, true) => "Xbox 360",
                    (false, false) => unreachable!(),
                };
                items.push(MetadataBatchItem {
                    title_id: title_ids[index].clone(),
                    metadata,
                    source: source.into(),
                });
            }
            Ok(OnlineResult::MetadataBatch(items, summary))
        });
        self.online_rx = Some(rx);
        self.online_cancel = Some(cancel);
    }





    fn start_metadata_batch_apply(&mut self) {
        if self.metadata_batch_preview.is_empty() {
            self.metadata_batch_status = "Create a batch preview before applying changes.".into();
            return;
        }
        if self.block_if_online_request_running() {
            return;
        }
        let Some(path) = self.database_path.clone() else {
            self.metadata_batch_status = "Database path is unavailable. Reopen content.db.".into();
            return;
        };
        let previews = self.metadata_batch_preview.clone();
        self.metadata_batch_busy = true;
        self.metadata_batch_status =
            "Creating a consistent backup and applying reviewed title previews...".into();
        let (rx, cancel) = spawn_online_worker(move |cancelled| {
            let mut database = ContentDatabase::open(&path).map_err(|error| error.to_string())?;
            let backup_path = unique_database_backup_path(&path);
            database.backup_to(&backup_path).map_err(|error| {
                format!("Could not back up content.db. No changes were applied: {error}")
            })?;
            let results = database.apply_preview_batch(&previews, cancelled);
            Ok(OnlineResult::MetadataBatchApplied(results, backup_path))
        });
        self.online_rx = Some(rx);
        self.online_cancel = Some(cancel);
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
        let (rx, cancel) = spawn_online_worker(move |_| {
            X360DbClient::new()
                .and_then(|client| client.download_artwork(&id, kind))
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
        let (rx, cancel) = spawn_online_worker(move |_| {
            IgdbClient::new(client_id, client_secret)
                .and_then(|mut client| client.search_screenshots(&game_name, 10))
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
        let destination_slot = self.selected_slot;
        let asset_generation = self.asset_generation;
        let (rx, cancel) = spawn_online_worker(move |_| {
            IgdbClient::new(client_id, client_secret)
                .and_then(|client| client.download_screenshot(&image_id))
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
        let (rx, cancel) = spawn_online_worker(move |_| {
            XboxUnityClient::new()
                .and_then(|client| client.download_icon(&id))
                .map(|bytes| OnlineResult::Artwork(bytes, 0, asset_generation, id.clone(), None))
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
        let batch_apply_report =
            matches!(&received, Ok(Ok(OnlineResult::MetadataBatchApplied(_, _))));
        if cancellation_requested
            && !batch_apply_report
            && !matches!(&received, Err(mpsc::TryRecvError::Empty))
        {
            matches!(&received, Ok(Ok(OnlineResult::MetadataBatchApplied(_, _))));
        if cancellation_requested
            && !batch_apply_report
            && !matches!(&received, Err(mpsc::TryRecvError::Empty))
        {
            self.online_rx = None;
            self.online_cancel = None;
            self.metadata_batch_busy = false;
            self.metadata_batch_busy = false;
            self.online_status =
                "Online request cancelled. The active network operation has finished.".into();
            self.metadata_batch_status = self.online_status.clone();
            self.metadata_batch_status = self.online_status.clone();
            return;
        }
        match received {
            Ok(Ok(OnlineResult::Info(info, merged, request_title_id))) => {
                self.online_rx = None;
                self.online_cancel = None;
                if !request_title_id.eq_ignore_ascii_case(self.title_id.trim()) {
                    self.online_status = "The Title ID changed while the lookup was running. The result was discarded.".into();
                    return;
                }
                self.clear_metadata_preview();
                self.game_info = *info;
                self.metadata = merged.clone();
                self.online_metadata = Some(merged.clone());
                let title = merged.title_name.as_deref().unwrap_or(&request_title_id);
                self.online_status = if merged.live_rating.is_some() {
                    format!("Found Original Xbox metadata for {title}, with x360db LiveRating.")
            }
            Ok(Ok(OnlineResult::MetadataBatch(items, summary))) => {
                self.online_rx = None;
                self.online_cancel = None;
                self.metadata_batch_busy = false;
                self.metadata_batch_items = items;
                self.metadata_batch_preview.clear();
                self.metadata_batch_results.clear();
                self.metadata_batch_summary = Some(summary.clone());
                self.metadata_batch_status = format!(
                    "Lookup complete: {} titles scanned, {} Original Xbox matches, {} x360db-only matches, {} supplemented, {} with LiveRating, {} not found, {} unresolved with provider errors. Original Xbox errors: {}. x360db errors: {}.",
                    summary.total,
                    summary.original_found,
                    summary.xbox360_only,
                    summary.xbox360_supplemented,
                    summary.live_rated,
                    summary.not_found,
                    summary.unresolved_error_games,
                    summary.original_errors,
                    summary.xbox360_errors
                );
                self.metadata_batch_busy = false;
                self.metadata_batch_items = items;
                self.metadata_batch_preview.clear();
                self.metadata_batch_results.clear();
                self.metadata_batch_summary = Some(summary.clone());
                self.metadata_batch_status = format!(
                    "Lookup complete: {} titles scanned, {} Original Xbox matches, {} x360db-only matches, {} supplemented, {} with LiveRating, {} not found, {} unresolved with provider errors. Original Xbox errors: {}. x360db errors: {}.",
                    summary.total,
                    summary.original_found,
                    summary.xbox360_only,
                    summary.xbox360_supplemented,
                    summary.live_rated,
                    summary.not_found,
                    summary.unresolved_error_games,
                    summary.original_errors,
                    summary.xbox360_errors
                );
            }
            Ok(Ok(OnlineResult::MetadataBatchApplied(results, backup_path))) => {
                self.online_rx = None;
                self.online_cancel = None;
                self.metadata_batch_busy = false;
                let applied = results
                    .iter()
                    .filter(|result| result.state == MetadataBatchApplyState::Applied)
                    .count();
                let failed = results
                    .iter()
                    .filter(|result| result.state == MetadataBatchApplyState::Failed)
                    .count();
                let cancelled = results
                    .iter()
                    .filter(|result| result.state == MetadataBatchApplyState::Cancelled)
                    .count();
                let backup_failed = results
                    .iter()
                    .any(|result| result.message.contains("recovery backup failed"));
                self.metadata_batch_results = results;
                self.metadata_batch_preview.retain(|preview| {
                    self.metadata_batch_results.iter().any(|result| {
                        result.title_id.eq_ignore_ascii_case(&preview.title_id)
                            && matches!(
                                result.state,
                                MetadataBatchApplyState::Failed
                                    | MetadataBatchApplyState::Cancelled
                            )
                    })
                });
                let backup_status = match backup_path {
                    Some(path) => format!(" Recovery backup: {}.", path.display()),
                    None if backup_failed => {
                        " Recovery backup failed, so no database writes were attempted.".into()
                    }
                    None => " No recovery backup was needed.".into(),
                };
                self.metadata_batch_status = format!(
                    "Batch apply finished: {applied} title(s) updated, {failed} failed, {cancelled} cancelled.{backup_status}"
                );
                self.refresh_database_page();
            }
            Ok(Ok(OnlineResult::MetadataBatchApplied(results, backup_path))) => {
                self.online_rx = None;
                self.online_cancel = None;
                self.metadata_batch_busy = false;
                let applied = results
                    .iter()
                    .filter(|result| result.state == MetadataBatchApplyState::Applied)
                    .count();
                let failed = results
                    .iter()
                    .filter(|result| result.state == MetadataBatchApplyState::Failed)
                    .count();
                let cancelled = results
                    .iter()
                    .filter(|result| result.state == MetadataBatchApplyState::Cancelled)
                    .count();
                self.metadata_batch_results = results;
                self.metadata_batch_preview.retain(|preview| {
                    self.metadata_batch_results.iter().any(|result| {
                        result.title_id.eq_ignore_ascii_case(&preview.title_id)
                            && matches!(
                                result.state,
                                MetadataBatchApplyState::Failed
                                    | MetadataBatchApplyState::Cancelled
                            )
                    })
                });
                self.metadata_batch_status = format!(
                    "Batch apply finished: {applied} title(s) updated, {failed} failed, {cancelled} cancelled. Backup: {}.",
                    backup_path.display()
                );
                self.refresh_database_page();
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
                self.online_status = error.clone();
                self.metadata_batch_status = error;
                self.metadata_batch_busy = false;
                self.metadata_batch_status = error;
                self.metadata_batch_busy = false;
                self.online_rx = None;
                self.online_cancel = None;
            }
            Err(mpsc::TryRecvError::Disconnected) => {
                self.online_status = "Online request stopped unexpectedly.".into();
                self.metadata_batch_status = self.online_status.clone();
                self.metadata_batch_busy = false;
                self.metadata_batch_status = self.online_status.clone();
                self.metadata_batch_busy = false;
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
        if self.applied_dark_mode != Some(self.settings.dark_mode) {
            ctx.set_visuals(if self.settings.dark_mode {
                egui::Visuals::dark()
            } else {
                egui::Visuals::light()
            });
            self.applied_dark_mode = Some(self.settings.dark_mode);
        }
        if ctx.input(|input| input.viewport().close_requested()) {
            ctx.send_viewport_cmd(egui::ViewportCommand::CancelClose);
            if self.resolve_pending_changes(ctx, "closing Aurorix") {
                self.cancel_background_work();
                ctx.send_viewport_cmd(egui::ViewportCommand::Close);
            }
        }

        self.poll_online(ctx);
        self.poll_game_data_name_results(ctx);
        self.poll_multi_install_artwork();
        let game_data_titles = self.sorted_game_data_titles();
        let mut requested_tab = self.active_tab;
        egui::TopBottomPanel::top("top").show(ctx, |ui| {
            ui.horizontal(|ui| {
                ui.heading("Aurora Asset Tool");
                ui.separator();
                ui.selectable_value(&mut requested_tab, AppTab::Assets, "Asset editor");
                ui.selectable_value(&mut requested_tab, AppTab::Database, "content.db");
            });
            ui.separator();
            ui.horizontal_wrapped(|ui| {
                ui.label("GameData:");
                ui.add(egui::TextEdit::singleline(&mut self.game_data_path).desired_width(260.0));
                if ui.button("Browse…").clicked() {
                    if let Some(path) = rfd::FileDialog::new().pick_folder() {
                        if self.resolve_pending_changes(ctx, "changing the GameData folder") {
                            self.cancel_current_online_request();
                            self.set_game_data_path(path);
                        }
                    }
                }
                if ui.button("Auto-detect USB").clicked()
                    && self.resolve_pending_changes(ctx, "changing the GameData folder")
                {
                    self.cancel_current_online_request();
                    self.discover_game_data();
                }
                if ui.button("Scan").clicked()
                    && self.resolve_pending_changes(ctx, "rescanning the GameData folder")
                {
                    self.cancel_game_data_name_lookup();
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

        if requested_tab != self.active_tab {
            if self.resolve_pending_changes(ctx, "switching tabs") {
                self.cancel_current_online_request();
                self.active_tab = requested_tab;
            } else {
                self.status = "Tab switch cancelled. Your unsaved changes were kept.".into();
            }
        }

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
                if ui.button("Open .asset").clicked() {
                    if let Some(path) = rfd::FileDialog::new()
                        .add_filter("Aurora asset", &["asset"])
                        .pick_file()
                    {
                        self.open_asset(path, ctx);
                    }
                }
                if ui
                    .add_enabled(self.asset.is_some(), egui::Button::new("Import image"))
                    .clicked()
                {
                    self.import_image(ctx);
                }
                if ui
                    .add_enabled(self.asset.is_some(), egui::Button::new("Save copy"))
                    .clicked()
                {
                    self.save_asset_copy();
                }
            });
            ui.separator();
            ui.horizontal(|ui| {
                ui.label("Asset slot:");
                egui::ComboBox::from_id_salt("asset-slot")
                    .selected_text(slot_name(self.selected_slot))
                    .show_ui(ui, |ui| {
                        for index in 0..25 {
                            if ui
                                .selectable_value(&mut self.selected_slot, index, slot_name(index))
                                .changed()
                            {
                                self.refresh_preview(ctx);
                            }
                        }
                    });
            });
            ui.horizontal(|ui| {
                ui.label("Encoding:");
                let previous = self.compression;
                let previous = self.compression;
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
                if previous != self.compression {
                    self.settings.use_compression = self.compression == ImageCompression::Bc3;
                    self.persist_settings();
                }
                if previous != self.compression {
                    self.settings.use_compression = self.compression == ImageCompression::Bc3;
                    self.persist_settings();
                }
            });
            ui.collapsing("Preferences", |ui| {
                let mut changed = false;
                changed |= ui
                    .checkbox(&mut self.settings.dark_mode, "Dark mode")
                    .changed();
                changed |= ui
                    .checkbox(
                        &mut self.settings.auto_resize_cover_art,
                        "Auto-resize cover art to 900x600",
                    )
                    .changed();
                if changed {
                    self.persist_settings();
                }
            });
            ui.collapsing("Preferences", |ui| {
                let mut changed = false;
                changed |= ui
                    .checkbox(&mut self.settings.dark_mode, "Dark mode")
                    .changed();
                changed |= ui
                    .checkbox(
                        &mut self.settings.auto_resize_cover_art,
                        "Auto-resize cover art to 900x600",
                    )
                    .changed();
                if changed {
                    self.persist_settings();
                }
            });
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
                ui.label("Title ID");
                ui.text_edit_singleline(&mut self.title_id);
                if ui.button("Look up x360db").clicked() {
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
                ui.label("Game name");
                ui.text_edit_singleline(&mut self.igdb_game_name);
            });
            ui.horizontal(|ui| {
                ui.label("Twitch Client ID");
                if ui.text_edit_singleline(&mut self.igdb_client_id).changed() {
                    self.settings.igdb_client_id = self.igdb_client_id.trim().to_owned();
                    self.persist_settings();
                }
                    self.settings.igdb_client_id = self.igdb_client_id.trim().to_owned();
                    self.persist_settings();
                }
            });
            ui.horizontal_wrapped(|ui| {
                ui.label("Client Secret");
                ui.add(egui::TextEdit::singleline(&mut self.igdb_client_secret).password(true));
                if ui.button("Save securely").clicked() {
                    self.save_igdb_credentials();
                }
                if ui.button("Remove saved secret").clicked() {
                    self.clear_igdb_credentials();
                }
                if ui.button("Save securely").clicked() {
                    self.save_igdb_credentials();
                }
                if ui.button("Remove saved secret").clicked() {
                    self.clear_igdb_credentials();
                }
                if ui.button("Search IGDB").clicked() {
                    self.start_igdb_search();
                }
            });
            if !self.settings_status.is_empty() {
                ui.label(&self.settings_status);
            }
            if !self.settings_status.is_empty() {
                ui.label(&self.settings_status);
            }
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

    fn metadata_batch_ui(&mut self, ui: &mut egui::Ui) {
        ui.separator();
        ui.heading("Batch metadata update");
        ui.horizontal_wrapped(|ui| {
            if ui
                .add_enabled(
                    self.database.is_some() && self.online_rx.is_none(),
                    egui::Button::new("Look up metadata for every title in content.db"),
                )
                .clicked()
            {
                if self.resolve_pending_changes(
                    ui.ctx(),
                    "starting another batch metadata lookup",
                ) {
                    self.start_metadata_batch_lookup();
                }
            }
            if self.online_rx.is_some() && self.metadata_batch_busy {
                if ui.button("Cancel batch operation").clicked() {
                    if let Some(cancel) = &self.online_cancel {
                        cancel.store(true, Ordering::Release);
                    }
                    self.metadata_batch_status =
                        "Cancellation requested. Completed title updates will be retained and remaining titles will be skipped.".into();
                }
            }
        });
        if !self.metadata_batch_status.is_empty() {
            ui.label(&self.metadata_batch_status);
        }
        if let Some(summary) = &self.metadata_batch_summary {
            ui.label(format!(
                "Provider results: {} original Xbox, {} x360db-only, {} supplemented, {} rated, {} unresolved.",
                summary.original_found,
                summary.xbox360_only,
                summary.xbox360_supplemented,
                summary.live_rated,
                summary.not_found
            ));
        }
        if !self.metadata_batch_items.is_empty() {
            ui.separator();
            ui.strong(format!(
                "Select fields to preview for {} matching title(s)",
                self.metadata_batch_items.len()
            ));
            let mut selection = self.metadata_batch_selection;
            ui.horizontal_wrapped(|ui| {
                ui.checkbox(&mut selection.title_name, "Title name");
                ui.checkbox(&mut selection.description, "Description");
                ui.checkbox(&mut selection.publisher, "Publisher");
                ui.checkbox(&mut selection.developer, "Developer");
                ui.checkbox(&mut selection.release_date, "Release date");
                ui.checkbox(&mut selection.live_rating, "Live rating");
                let mut live_raters_unavailable = false;
                ui.add_enabled(
                    false,
                    egui::Checkbox::new(&mut live_raters_unavailable, "Live raters unavailable"),
                );
            });
            selection.live_raters = false;
            self.metadata_batch_selection = selection;
            ui.horizontal_wrapped(|ui| {
                if ui
                    .add_enabled(
                        selection.any() && self.online_rx.is_none(),
                        egui::Button::new("Preview selected fields"),
                    )
                    .clicked()
                {
                    match self.database.as_ref().map(|database| {
                        database.preview_metadata_batch(&self.metadata_batch_items, selection)
                    }) {
                        Some(Ok(previews)) => {
                            self.metadata_batch_status = format!(
                                "{} title(s) have changes across {} field(s). Review before applying.",
                                previews.len(),
                                previews.iter().map(|preview| preview.changes.len()).sum::<usize>()
                            );
                            self.metadata_batch_preview = previews;
                            self.metadata_batch_results.clear();
                        }
                        Some(Err(error)) => {
                            self.metadata_batch_preview.clear();
                            self.metadata_batch_status = error.to_string();
                        }
                        None => {
                            self.metadata_batch_status =
                                "Open content.db before creating a batch preview.".into();
                        }
                    }
                }
                if ui
                    .add_enabled(
                        !self.metadata_batch_preview.is_empty() && self.online_rx.is_none(),
                        egui::Button::new("Back up and apply reviewed batch"),
                    )
                    .clicked()
                {
                    self.start_metadata_batch_apply();
                }
            });
        }
        if !self.metadata_batch_preview.is_empty() {
            ui.collapsing(
                format!(
                    "Review {} title(s) and {} field change(s)",
                    self.metadata_batch_preview.len(),
                    self.metadata_batch_preview
                        .iter()
                        .map(|preview| preview.changes.len())
                        .sum::<usize>()
                ),
                |ui| {
                    egui::ScrollArea::vertical()
                        .max_height(240.0)
                        .show(ui, |ui| {
                            for preview in &self.metadata_batch_preview {
                                ui.strong(format!(
                                    "{} ({}) · {}",
                                    preview
                                        .current_title_name
                                        .as_deref()
                                        .unwrap_or("(no current title name)"),
                                    preview.title_id,
                                    preview.source
                                ));
                                for change in &preview.changes {
                                    ui.label(format!(
                                        "{}: {} → {}",
                                        change.field,
                                        truncate_metadata_preview(change.old_value.as_deref(), 60),
                                        truncate_metadata_preview(Some(&change.new_value), 60)
                                    ));
                                }
                                ui.separator();
                            }
                        });
                },
            );
        }
        if !self.metadata_batch_results.is_empty() {
            ui.collapsing("Per-title apply results", |ui| {
                for result in &self.metadata_batch_results {
                    ui.label(format!(
                        "{}: {:?}, {} row(s) · {}",
                        result.title_id, result.state, result.updated_rows, result.message
                    ));
                }
            });
        }
    }

    fn database_ui(&mut self, ctx: &egui::Context) {
        egui::CentralPanel::default().show(ctx, |ui| {
            ui.horizontal(|ui| {
                if ui.button("Open content.db").clicked() {
                    if let Some(path) = rfd::FileDialog::new()
                        .add_filter("SQLite database", &["db", "sqlite", "sqlite3"])
                        .pick_file()
                    {
                        self.open_database(path, ctx);
                    }
                }
                if ui
                    .add_enabled(
                        self.database.is_some(),
                        egui::Button::new("Restore from backup..."),
                    )
                    .clicked()
                {
                    self.database_restore_pending = rfd::FileDialog::new()
                        .add_filter("SQLite backup", &["db", "sqlite", "sqlite3", "bak"])
                        .pick_file();
                }
                if !self.table_names.is_empty() {
                    let mut requested_table = self.selected_table.clone();
                    egui::ComboBox::from_id_salt("database-table")
                        .selected_text(&self.selected_table)
                        .show_ui(ui, |ui| {
                            for table in &self.table_names {
                                ui.selectable_value(&mut requested_table, table.clone(), table);
                            }
                        });
                    if requested_table != self.selected_table
                        && self.resolve_database_table_edits(ctx, "changing tables")
                    {
                        self.selected_table = requested_table;
                        self.table_offset = 0;
                        self.refresh_database_page();
                    }
                }
            });
            ui.label(&self.db_status);
            let page_total = self
                .table_page
                .as_ref()
                .map(|page| page.total_rows)
                .unwrap_or(0);
            let page_len = self
                .table_page
                .as_ref()
                .map(|page| page.rows.len())
                .unwrap_or(0);
            let last_row = self.table_offset + page_len as u64;
            let mut requested_offset = None;
            if self.table_page.is_some() {
                ui.horizontal(|ui| {
                    let first = if page_len == 0 {
                        0
                    } else {
                        self.table_offset + 1
                    };
                    ui.label(format!("Rows {first}-{last_row} of {page_total}"));
                    if ui
                        .add_enabled(self.table_offset > 0, egui::Button::new("Previous"))
                        .clicked()
                    {
                        requested_offset = Some(self.table_offset.saturating_sub(100));
                    }
                    if ui
                        .add_enabled(last_row < page_total, egui::Button::new("Next"))
                        .clicked()
                    {
                        requested_offset = Some(self.table_offset.saturating_add(100));
                    }
                });
            }
            if let Some(offset) = requested_offset {
                if self.resolve_database_table_edits(ctx, "changing database pages") {
                    self.table_offset = offset;
                    self.refresh_database_page();
                }
            }
            let has_unsaved_edits = self.table_has_unsaved_edits();
            let mut save_table_clicked = false;
            let mut discard_table_clicked = false;
            if let Some(page) = &mut self.table_page {
                egui::ScrollArea::both().show(ui, |ui| {
                    egui::Grid::new("db-grid").striped(true).show(ui, |ui| {
                        for column in &page.columns {
                            ui.strong(column);
                        }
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
                                        ui.add_sized(
                                            [100.0, 24.0],
                                            egui::TextEdit::singleline(text),
                                        );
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
                        discard_table_clicked = ui
                            .button("Discard edits and reload from database")
                            .clicked();
                    }
                });
            }
            if discard_table_clicked {
                self.discard_database_table_edits();
            }
            if save_table_clicked {
                if let (Some(original), Some(current)) = (
                    self.original_table_page.clone(),
                    self.table_page.clone(),
                ) {
                    let save_result = self.database.as_mut().expect("database is open")
                        .save_changes(&self.selected_table, &original, &current);
                    match save_result {
                        Ok(count) => {
                            let backup_status = self.database.as_ref()
                                .and_then(ContentDatabase::last_recovery_backup_path)
                                .map_or_else(String::new, |path| format!(" Recovery backup: {}.", path.display()));
                            self.db_status = format!("Saved {count} changed row(s).{backup_status}");
                            self.original_table_page = self.table_page.clone();
                            self.refresh_database_page();
                        }
                        Err(error) => {
                            let backup_status = self.database.as_ref()
                                .and_then(ContentDatabase::last_recovery_backup_path)
                                .map_or_else(
                                    || " No recovery backup was created.".to_owned(),
                                    |path| format!(" Recovery backup retained at {}.", path.display()),
                                );
                            self.db_status = format!("Save failed.{backup_status} {error}");
                        }
                    }
                }
            }
            ui.separator();
            ui.heading("Update game metadata");
            let mut metadata_changed = false;
            ui.horizontal(|ui| {
                ui.label("Title ID");
                metadata_changed |= ui.text_edit_singleline(&mut self.title_id).changed();
                if ui.button("Look up online metadata").clicked() {
                    self.start_online_lookup();
                }
            });
            if let Some(merged) = self.online_metadata.as_ref() {
                ui.label(format!(
                    "Merged provider result: {}",
                    merged.title_name.as_deref().unwrap_or(self.title_id.trim())
                ));
                if let Some(rating) = merged.live_rating {
                    ui.label(format!("x360db LiveRating: {rating:.2}"));
                }
                if ui.button("Reload merged online metadata").clicked() {
                    self.metadata = merged.clone();
                    self.metadata_preview.clear();
                    self.metadata_dirty = true;
                }
            }
            ui.horizontal(|ui| {
                ui.label("Title");
                metadata_changed |= ui
                    .text_edit_singleline(self.metadata.title_name.get_or_insert_with(String::new))
                    .changed();
            });
            ui.horizontal(|ui| {
                ui.label("Publisher");
                metadata_changed |= ui
                    .text_edit_singleline(self.metadata.publisher.get_or_insert_with(String::new))
                    .changed();
            });
            ui.horizontal(|ui| {
                ui.label("Developer");
                metadata_changed |= ui
                    .text_edit_singleline(self.metadata.developer.get_or_insert_with(String::new))
                    .changed();
            });
            ui.horizontal(|ui| {
                ui.label("Release date");
                metadata_changed |= ui
                    .text_edit_singleline(
                        self.metadata.release_date.get_or_insert_with(String::new),
                    )
                    .changed();
            });
            ui.label("Description");
            metadata_changed |= ui
                .text_edit_multiline(self.metadata.description.get_or_insert_with(String::new))
                .changed();
            if metadata_changed {
                self.metadata_preview.clear();
                self.metadata_dirty = true;
            }
            if ui
                .add_enabled(
                    self.database.is_some(),
                    egui::Button::new("Preview database changes"),
                )
                .clicked()
            {
                if let Some(database) = &self.database {
                    match database.preview_metadata(&self.title_id, &self.metadata) {
                        Ok(changes) => {
                            self.db_status = if changes.is_empty() {
                                "No metadata changes found. Confirm the Title ID and existing rows."
                                    .into()
                            } else {
                                format!(
                                    "{} metadata field(s) would change: {}",
                                    changes.len(),
                                    changes
                                        .iter()
                                        .map(|c| format!(
                                            "{} row {}: {} {:?} → {}",
                                            c.table, c.row_id, c.field, c.old_value, c.new_value
                                        ))
                                        .collect::<Vec<_>>()
                                        .join(" | ")
                                )
                            };
                            self.metadata_preview = changes;
                        }
                        Err(error) => {
                            self.metadata_preview.clear();
                            self.db_status = error.to_string();
                        }
                    }
                }
            }
            if ui
                .add_enabled(
                    self.database.is_some() && !self.metadata_preview.is_empty(),
                    egui::Button::new("Back up and apply changes"),
                )
                .clicked()
            {
                let update_result = self.database.as_mut().expect("database is open")
                    .apply_preview_changes(&self.title_id, &self.metadata_preview);
                match update_result {
                    Ok(count) => {
                        let backup_status = self.database.as_ref()
                            .and_then(ContentDatabase::last_recovery_backup_path)
                            .map_or_else(String::new, |path| format!(" Recovery backup: {}.", path.display()));
                        self.db_status = format!("Updated {count} row(s).{backup_status}");
                        self.metadata_preview.clear();
                        self.refresh_database_page();
                    }
                    Err(error) => {
                        let backup_status = self.database.as_ref()
                            .and_then(ContentDatabase::last_recovery_backup_path)
                            .map_or_else(
                                || " No recovery backup was created.".to_owned(),
                                |path| format!(" Recovery backup retained at {}.", path.display()),
                            );
                        self.db_status = format!("Database update failed.{backup_status} {error}");
                    }
                }
            }
            self.metadata_batch_ui(ui);
            self.metadata_batch_ui(ui);
        });

        if let Some(backup_path) = self.database_restore_pending.clone() {
            let mut open = true;
            let mut restore = false;
            let mut cancel = false;
            egui::Window::new("Confirm database restore")
                .collapsible(false)
                .resizable(false)
                .open(&mut open)
                .show(ctx, |ui| {
                    ui.label("Restoring will replace the currently open content.db with the selected backup.");
                    ui.label(format!("Backup: {}", backup_path.display()));
                    ui.label("Aurorix will first create a verified recovery backup of the current database. This operation should only proceed when the current editor page has no unsaved changes.");
                    ui.horizontal(|ui| {
                        if ui.button("Cancel").clicked() {
                            cancel = true;
                        }
                        if ui.button("Restore database").clicked() {
                            restore = true;
                        }
                    });
                });
            if cancel || !open {
                self.database_restore_pending = None;
            } else if restore {
                self.database_restore_pending = None;
                if self.resolve_pending_changes(ctx, "restoring a database backup") {
                    self.restore_database_backup(&backup_path);
                }
            }
        }
    }

    fn restore_database_backup(&mut self, backup_path: &Path) {
        if self.table_has_unsaved_edits() {
            self.db_status =
                "Restore cancelled. Save or discard the current table edits first.".into();
            return;
        }
        let result = self
            .database
            .as_mut()
            .ok_or_else(|| "No database is open.".to_owned())
            .and_then(|database| {
                database
                    .restore_from_backup(backup_path)
                    .map_err(|error| error.to_string())
            });
        match result {
            Ok(rollback_path) => {
                let table_names = self
                    .database
                    .as_ref()
                    .map(ContentDatabase::table_names)
                    .unwrap_or_else(|| {
                        Err(aurora_core::AssetError::Database(
                            "No database is open.".into(),
                        ))
                    });
                match table_names {
                    Ok(names) => {
                        self.table_names = names;
                        if !self.table_names.contains(&self.selected_table) {
                            self.selected_table =
                                self.table_names.first().cloned().unwrap_or_default();
                        }
                        self.table_offset = 0;
                        self.refresh_database_page();
                        self.db_status = format!(
                            "Database restored and verified. Previous database retained at {}.",
                            rollback_path.display()
                        );
                    }
                    Err(error) => {
                        self.db_status = format!(
                            "Database restored, but table refresh failed. Recovery copy: {}. {error}",
                            rollback_path.display()
                        );
                    }
                }
                self.metadata_preview.clear();
                self.metadata_batch_preview.clear();
                self.metadata_batch_results.clear();
            }
            Err(error) => {
                self.db_status = format!("Database restore failed: {error}");
            }
        }
    }


}

fn resize_cover_to_fit(
    source: &image::RgbaImage,
    target_width: u32,
    target_height: u32,
) -> image::RgbaImage {
    let scale = (target_width as f64 / source.width() as f64)
        .min(target_height as f64 / source.height() as f64);
    let width = ((source.width() as f64 * scale).round() as u32).max(1);
    let height = ((source.height() as f64 * scale).round() as u32).max(1);
    let resized = image::imageops::resize(
        source,
        width,
        height,
        image::imageops::FilterType::CatmullRom,
    );
    let mut canvas = image::RgbaImage::new(target_width, target_height);
    let x = i64::from((target_width - width) / 2);
    let y = i64::from((target_height - height) / 2);
    image::imageops::overlay(&mut canvas, &resized, x, y);
    canvas
}

#[cfg(test)]
mod cover_resize_tests {
    use super::resize_cover_to_fit;
    use image::{Rgba, RgbaImage};

    #[test]
    fn cover_resize_preserves_aspect_and_centers_on_transparent_canvas() {
        let source = RgbaImage::from_pixel(1000, 1000, Rgba([20, 40, 60, 255]));

        let output = resize_cover_to_fit(&source, 900, 600);

        assert_eq!((output.width(), output.height()), (900, 600));
        assert_eq!(*output.get_pixel(149, 300), Rgba([0, 0, 0, 0]));
        assert_eq!(*output.get_pixel(150, 300), Rgba([20, 40, 60, 255]));
        assert_eq!(*output.get_pixel(749, 300), Rgba([20, 40, 60, 255]));
        assert_eq!(*output.get_pixel(750, 300), Rgba([0, 0, 0, 0]));
    }

    #[test]
    fn cover_resize_can_upscale_a_small_source_like_the_csharp_implementation() {
        let source = RgbaImage::from_pixel(100, 50, Rgba([80, 90, 100, 255]));

        let output = resize_cover_to_fit(&source, 900, 600);

        assert_eq!((output.width(), output.height()), (900, 600));
        assert_eq!(*output.get_pixel(450, 300), Rgba([80, 90, 100, 255]));
        assert_eq!(*output.get_pixel(450, 0), Rgba([0, 0, 0, 0]));
    }
}

fn truncate_metadata_preview(value: Option<&str>, max_chars: usize) -> String {
    let Some(value) = value else {
        return "(NULL)".into();
    };
    let mut value = value.to_owned();
    if value.chars().count() > max_chars {
        value = value.chars().take(max_chars).collect::<String>() + "…";
    }
    value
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

fn slot_name(index: usize) -> &'static str {
    match index {
        0 => "Icon",
        1 => "Banner",
        2 => "Boxart",
        3 => "Slot",
        4 => "Background",
        5 => "Screenshot 1",
        6 => "Screenshot 2",
        7 => "Screenshot 3",
        8 => "Screenshot 4",
        9 => "Screenshot 5",
        10 => "Screenshot 6",
        11 => "Screenshot 7",
        12 => "Screenshot 8",
        13 => "Screenshot 9",
        14 => "Screenshot 10",
        15 => "Screenshot 11",
        16 => "Screenshot 12",
        17 => "Screenshot 13",
        18 => "Screenshot 14",
        19 => "Screenshot 15",
        20 => "Screenshot 16",
        21 => "Screenshot 17",
        22 => "Screenshot 18",
        23 => "Screenshot 19",
        _ => "Screenshot 20",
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
        time::{SystemTime, UNIX_EPOCH},
    };

    fn test_directory() -> PathBuf {
        let unique = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .unwrap()
            .as_nanos();
        let path = std::env::temp_dir().join(format!(
            "aurorix-gamedata-app-{}-{unique}",
            std::process::id()
        ));
        fs::create_dir_all(&path).unwrap();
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
    use std::fs;

    fn test_directory() -> std::path::PathBuf {
        let unique = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap()
            .as_nanos();
        let directory = std::env::temp_dir().join(format!(
            "aurorix-save-copy-path-{}-{unique}",
            std::process::id()
        ));
        fs::create_dir_all(&directory).unwrap();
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
    use std::sync::atomic::{AtomicBool, Ordering};

    #[test]
    fn cancellation_before_start_skips_the_network_operation() {
        let cancelled = AtomicBool::new(true);
        let called = std::cell::Cell::new(false);

        let result = run_online_operation(&cancelled, |_| {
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
        let cancelled = AtomicBool::new(false);

        let result = run_online_operation(&cancelled, |_| {
            cancelled.store(true, Ordering::Release);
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
        let cancelled = AtomicBool::new(false);

        let result = run_online_operation(&cancelled, |_| {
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
            title_id: 1,
            title_id: 1,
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
        let unique = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .expect("system clock should be after Unix epoch")
            .as_nanos();
        let directory = std::env::temp_dir().join(format!(
            "aurorix-replace-file-{}-{unique}",
            std::process::id()
        ));
        fs::create_dir_all(&directory).expect("create test directory");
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
mod unsaved_change_decision_tests {
    use super::{
        decision_allows_transition, unsaved_change_decision, AuroraApp, UnsavedChangeDecision,
    };
    use std::sync::{
        atomic::{AtomicBool, Ordering},
        Arc,
    };

    #[test]
    fn message_dialog_yes_no_cancel_map_to_save_discard_cancel() {
        assert_eq!(
            unsaved_change_decision(rfd::MessageDialogResult::Yes),
            UnsavedChangeDecision::Save
        );
        assert_eq!(
            unsaved_change_decision(rfd::MessageDialogResult::No),
            UnsavedChangeDecision::Discard
        );
        assert_eq!(
            unsaved_change_decision(rfd::MessageDialogResult::Cancel),
            UnsavedChangeDecision::Cancel
        );
    }

    #[test]
    fn save_only_allows_transition_after_successful_save() {
        assert!(decision_allows_transition(
            UnsavedChangeDecision::Save,
            true
        ));
        assert!(!decision_allows_transition(
            UnsavedChangeDecision::Save,
            false
        ));
    }

    #[test]
    fn discard_allows_transition_and_cancel_always_blocks_it() {
        assert!(decision_allows_transition(
            UnsavedChangeDecision::Discard,
            true
        ));
        assert!(decision_allows_transition(
            UnsavedChangeDecision::Discard,
            false
        ));
        assert!(!decision_allows_transition(
            UnsavedChangeDecision::Cancel,
            true
        ));
        assert!(!decision_allows_transition(
            UnsavedChangeDecision::Cancel,
            false
        ));
    }

    #[test]
    fn every_editable_draft_is_counted_as_pending_for_navigation() {
        let mut app = AuroraApp::default();
        assert!(!app.has_pending_changes());

        app.asset_dirty = true;
        assert!(app.has_pending_changes());
        app.asset_dirty = false;

        app.metadata_dirty = true;
        assert!(app.has_pending_changes());
        app.metadata_dirty = false;

        app.metadata_batch_preview.push(aurora_core::database::MetadataChange {
            table: "ContentItems".into(),
            row_id: 1,
            title_id: 0x53450001,
            field: "TitleName".into(),
            old_value: Some("Old".into()),
            new_value: Some("New".into()),
        });
        assert!(app.has_pending_changes());
    }

    #[test]
    fn active_batch_operation_is_cancelled_before_navigation_without_discarding_drafts() {
        let mut app = AuroraApp::default();
        let cancellation = Arc::new(AtomicBool::new(false));
        app.metadata_batch_busy = true;
        app.online_cancel = Some(Arc::clone(&cancellation));
        app.metadata_dirty = true;
        app.asset_dirty = true;

        let allowed =
            app.resolve_pending_changes(&eframe::egui::Context::default(), "switching tabs");

        assert!(!allowed);
        assert!(cancellation.load(Ordering::Acquire));
        assert!(app.metadata_batch_busy);
        assert!(app.metadata_dirty);
        assert!(app.asset_dirty);
        assert!(app.online_cancel.is_some());
    }
}
