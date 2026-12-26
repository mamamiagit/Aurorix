//! Safe multi-install artwork planning and application for Aurora GameData.
use aurora_core::{
    game_data::scan_game_data, AssetFile, EncodedTexture, TextureHeader, ASSET_HEADER_SIZE,
};
use std::{
    fs::{self, File, OpenOptions},
    io::{self, Cursor, Read, Write},
    path::{Path, PathBuf},
    sync::atomic::{AtomicBool, AtomicU64, Ordering},
};

static TEMP_SEQUENCE: AtomicU64 = AtomicU64::new(0);

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ArtworkAssetKind {
    Cover,
    Background,
    IconBanner,
    Screenshots,
}

impl ArtworkAssetKind {
    pub fn file_name(self, title_id: &str) -> String {
        let prefix = match self {
            Self::Cover => "GC",
            Self::Background => "BK",
            Self::IconBanner => "GL",
            Self::Screenshots => "SS",
        };
        format!("{prefix}{title_id}.asset")
    }
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ArtworkTarget {
    pub install_directory: PathBuf,
    pub asset_path: PathBuf,
    pub existed_before: bool,
    pub occupied_slots: Vec<usize>,
    pub selected: bool,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct MultiInstallArtworkPlan {
    pub game_data_root: PathBuf,
    pub title_id: String,
    pub kind: ArtworkAssetKind,
    pub slots: Vec<usize>,
    pub targets: Vec<ArtworkTarget>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum InstallUpdateState {
    Applied,
    Failed,
    RolledBack,
    RollbackFailed,
    Cancelled,
    NotAttempted,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct InstallUpdateResult {
    pub install_directory: PathBuf,
    pub state: InstallUpdateState,
    pub message: String,
    /// Kept when rollback failed so the user has a recovery copy.
    pub recovery_backup: Option<PathBuf>,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct MultiInstallArtworkReport {
    pub title_id: String,
    pub results: Vec<InstallUpdateResult>,
    pub cancelled: bool,
}

impl MultiInstallArtworkReport {
    pub fn succeeded(&self) -> bool {
        !self.results.is_empty()
            && self
                .results
                .iter()
                .all(|result| result.state == InstallUpdateState::Applied)
    }

    pub fn applied_count(&self) -> usize {
        self.results
            .iter()
            .filter(|result| result.state == InstallUpdateState::Applied)
            .count()
    }
}

#[derive(Debug)]
struct StagedTarget {
    target: ArtworkTarget,
    staged_path: PathBuf,
    backup_path: Option<PathBuf>,
}

fn validate_title_id(title_id: &str) -> Result<String, String> {
    let title_id = title_id.trim();
    if title_id.len() != 8 || !title_id.bytes().all(|byte| byte.is_ascii_hexdigit()) {
        return Err("Title ID must contain exactly eight hexadecimal characters.".into());
    }
    Ok(title_id.to_ascii_uppercase())
}

fn validate_slots(slots: &[usize]) -> Result<Vec<usize>, String> {
    if slots.is_empty() {
        return Err("Select at least one artwork slot to apply.".into());
    }
    let mut normalized = slots.to_vec();
    normalized.sort_unstable();
    normalized.dedup();
    if normalized.len() != slots.len() {
        return Err("The artwork slot list contains duplicates.".into());
    }
    if normalized.iter().any(|slot| *slot >= 25 || *slot == 3) {
        return Err("The artwork slot list contains an invalid or reserved slot.".into());
    }
    Ok(normalized)
}

/// Builds a complete target list and reads every existing asset before any write occurs.
pub fn plan_multi_install_artwork(
    game_data_root: &Path,
    title_id: &str,
    kind: ArtworkAssetKind,
    slots: &[usize],
) -> Result<MultiInstallArtworkPlan, String> {
    let title_id = validate_title_id(title_id)?;
    let slots = validate_slots(slots)?;
    let canonical_root = fs::canonicalize(game_data_root).map_err(|error| {
        format!(
            "Cannot access GameData folder {}: {error}",
            game_data_root.display()
        )
    })?;
    if !canonical_root.is_dir() {
        return Err("The selected GameData path is not a folder.".into());
    }

    let entries = scan_game_data(&canonical_root)
        .map_err(|error| format!("Cannot scan GameData folder: {error}"))?;
    let entry = entries
        .into_iter()
        .find(|entry| entry.title_id.eq_ignore_ascii_case(&title_id))
        .ok_or_else(|| format!("No install folders were found for Title ID {title_id}."))?;

    let file_name = kind.file_name(&title_id);
    let mut targets = Vec::with_capacity(entry.install_directories.len());
    for install_directory in entry.install_directories {
        let canonical_install = fs::canonicalize(&install_directory).map_err(|error| {
            format!(
                "Cannot access install folder {}: {error}",
                install_directory.display()
            )
        })?;
        if !canonical_install.starts_with(&canonical_root) || canonical_install == canonical_root {
            return Err(format!(
                "Install folder is outside the selected GameData root: {}",
                canonical_install.display()
            ));
        }
        if !canonical_install.is_dir() {
            return Err(format!(
                "Install folder is no longer available: {}",
                canonical_install.display()
            ));
        }

        let asset_path = canonical_install.join(&file_name);
        let existed_before = match fs::symlink_metadata(&asset_path) {
            Ok(metadata) => {
                if !metadata.file_type().is_file() {
                    return Err(format!(
                        "Artwork destination is not a regular file: {}",
                        asset_path.display()
                    ));
                }
                true
            }
            Err(error) if error.kind() == io::ErrorKind::NotFound => false,
            Err(error) => {
                return Err(format!(
                    "Cannot inspect {}: {error}",
                    asset_path.display()
                ));
            }
        };
        let mut occupied_slots = Vec::new();
        if existed_before {
            let target_asset = AssetFile::read(
                File::open(&asset_path)
                    .map_err(|error| format!("Cannot read {}: {error}", asset_path.display()))?,
            )
            .map_err(|error| {
                format!(
                    "Cannot safely read existing artwork {}: {error}",
                    asset_path.display()
                )
            })?;
            occupied_slots = slots
                .iter()
                .copied()
                .filter(|slot| {
                    target_asset
                        .slots()
                        .get(*slot)
                        .is_some_and(|entry| entry.has_image)
                })
                .collect();
        }
        targets.push(ArtworkTarget {
            install_directory: canonical_install,
            asset_path,
            existed_before,
            occupied_slots,
            selected: true,
        });
    }

    if targets.is_empty() {
        return Err(format!(
            "No install folders were found for Title ID {title_id}."
        ));
    }

    Ok(MultiInstallArtworkPlan {
        game_data_root: canonical_root,
        title_id,
        kind,
        slots,
        targets,
    })
}

fn empty_asset() -> Result<AssetFile, String> {
    let mut bytes = vec![0u8; ASSET_HEADER_SIZE];
    bytes[0..4].copy_from_slice(&0x5258_4541u32.to_be_bytes());
    bytes[4..8].copy_from_slice(&1u32.to_be_bytes());
    AssetFile::read(Cursor::new(bytes))
        .map_err(|error| format!("Cannot create an empty Aurora asset: {error}"))
}

fn copy_slots(source: &AssetFile, target: &mut AssetFile, slots: &[usize]) -> Result<(), String> {
    for slot_index in slots {
        let source_slot = source
            .slots()
            .get(*slot_index)
            .ok_or_else(|| format!("Source asset does not contain slot {slot_index}."))?;
        if !source_slot.has_image {
            return Err(format!(
                "Source asset has no image in slot {slot_index}. No install was changed."
            ));
        }
        let data = source
            .image_bytes(*slot_index)
            .map_err(|error| error.to_string())?
            .ok_or_else(|| format!("Source image slot {slot_index} is empty."))?;
        let header: [u8; 52] = source_slot.raw_entry()[12..64]
            .try_into()
            .map_err(|_| format!("Source slot {slot_index} has an invalid texture header."))?;
        target
            .replace_texture(
                *slot_index,
                EncodedTexture {
                    header: TextureHeader::from_bytes(header),
                    data: data.to_vec(),
                },
            )
            .map_err(|error| format!("Cannot copy source slot {slot_index}: {error}"))?;
    }
    Ok(())
}

fn create_unique_temp(destination: &Path, purpose: &str) -> io::Result<(PathBuf, File)> {
    let parent = destination
        .parent()
        .filter(|parent| !parent.as_os_str().is_empty())
        .unwrap_or_else(|| Path::new("."));
    for _ in 0..100 {
        let sequence = TEMP_SEQUENCE.fetch_add(1, Ordering::Relaxed);
        let path = parent.join(format!(
            ".aurorix-{purpose}-{}-{sequence}.tmp",
            std::process::id()
        ));
        match OpenOptions::new().write(true).create_new(true).open(&path) {
            Ok(file) => return Ok((path, file)),
            Err(error) if error.kind() == io::ErrorKind::AlreadyExists => continue,
            Err(error) => return Err(error),
        }
    }
    Err(io::Error::new(
        io::ErrorKind::AlreadyExists,
        "could not allocate a unique temporary artwork file",
    ))
}

fn files_equal(left: &Path, right: &Path) -> io::Result<bool> {
    let left_file = File::open(left)?;
    let right_file = File::open(right)?;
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

fn empty_results(plan: &MultiInstallArtworkPlan, message: &str) -> MultiInstallArtworkReport {
    MultiInstallArtworkReport {
        title_id: plan.title_id.clone(),
        cancelled: false,
        results: plan
            .targets
            .iter()
            .map(|target| InstallUpdateResult {
                install_directory: target.install_directory.clone(),
                state: InstallUpdateState::NotAttempted,
                message: message.into(),
                recovery_backup: None,
            })
            .collect(),
    }
}

fn cleanup_staged(staged: &[StagedTarget]) {
    for target in staged {
        let _ = fs::remove_file(&target.staged_path);
        if let Some(backup) = &target.backup_path {
            let _ = fs::remove_file(backup);
        }
    }
}

fn rollback_committed(staged: &[StagedTarget]) -> Vec<InstallUpdateResult> {
    let mut results = Vec::with_capacity(staged.len());
    for staged_target in staged.iter().rev() {
        let rollback = if let Some(backup) = &staged_target.backup_path {
            match create_unique_temp(&staged_target.target.asset_path, "restore") {
                Ok((restore_path, restore_file)) => {
                    let copied = fs::copy(backup, &restore_path);
                    let synced = if copied.is_ok() {
                        restore_file.sync_all()
                    } else {
                        copied.map(|_| ())
                    };
                    drop(restore_file);
                    match synced {
                        Ok(()) => {
                            crate::replace_file(&restore_path, &staged_target.target.asset_path)
                        }
                        Err(error) => {
                            let _ = fs::remove_file(&restore_path);
                            Err(error)
                        }
                    }
                }
                Err(error) => Err(error),
            }
        } else {
            match fs::remove_file(&staged_target.target.asset_path) {
                Ok(()) => Ok(()),
                Err(error) if error.kind() == io::ErrorKind::NotFound => Ok(()),
                Err(error) => Err(error),
            }
        };

        let (state, mut message, mut recovery_backup) = match rollback {
            Ok(()) => (
                InstallUpdateState::RolledBack,
                "The update was rolled back.".into(),
                None,
            ),
            Err(error) => (
                InstallUpdateState::RollbackFailed,
                format!("Rollback failed: {error}"),
                staged_target.backup_path.clone(),
            ),
        };
        if state == InstallUpdateState::RolledBack {
            if let Some(backup) = &staged_target.backup_path {
                if let Err(error) = fs::remove_file(backup) {
                    message = format!("The update was rolled back, but its recovery copy could not be removed: {error}");
                    recovery_backup = Some(backup.clone());
                }
            }
        }
        results.push(InstallUpdateResult {
            install_directory: staged_target.target.install_directory.clone(),
            state,
            message,
            recovery_backup,
        });
    }
    results.reverse();
    results
}

/// Applies selected encoded slots to every install. Existing target files are staged and backed
/// up first. A commit failure or cancellation rolls back all installs already committed.
pub fn apply_multi_install_artwork(
    plan: &MultiInstallArtworkPlan,
    source: &AssetFile,
    cancelled: &AtomicBool,
) -> Result<MultiInstallArtworkReport, String> {
    let mut fresh_plan =
        plan_multi_install_artwork(&plan.game_data_root, &plan.title_id, plan.kind, &plan.slots)?;
    if fresh_plan.targets.len() != plan.targets.len()
        || fresh_plan
            .targets
            .iter()
            .zip(&plan.targets)
            .any(|(current, original)| current.asset_path != original.asset_path)
    {
        return Err("The GameData install list changed after confirmation. Review the targets and try again.".into());
    }
    let selected_paths: Vec<_> = plan
        .targets
        .iter()
        .filter(|target| target.selected)
        .map(|target| &target.asset_path)
        .collect();
    if selected_paths.is_empty() {
        return Err("Select at least one install folder to update.".into());
    }
    fresh_plan
        .targets
        .retain(|target| selected_paths.contains(&&target.asset_path));

    for slot in &fresh_plan.slots {
        let source_slot = source
            .slots()
            .get(*slot)
            .ok_or_else(|| format!("Source asset does not contain slot {slot}."))?;
        if !source_slot.has_image {
            return Err(format!(
                "Source asset has no image in slot {slot}. No install was changed."
            ));
        }
    }

    let mut staged = Vec::with_capacity(fresh_plan.targets.len());
    for target in &fresh_plan.targets {
        if cancelled.load(Ordering::Acquire) {
            cleanup_staged(&staged);
            let mut report = empty_results(&fresh_plan, "Cancelled before any files were changed.");
            report.cancelled = true;
            for result in &mut report.results {
                result.state = InstallUpdateState::Cancelled;
            }
            return Ok(report);
        }

        // Capture the recovery snapshot before deriving the replacement. The staged asset is
        // built from these exact bytes, so a concurrent edit cannot slip between the read and
        // backup phases and then be overwritten as though it were unchanged.
        let backup_path = if target.existed_before {
            let (backup_path, backup_file) = match create_unique_temp(&target.asset_path, "backup")
            {
                Ok(value) => value,
                Err(error) => {
                    cleanup_staged(&staged);
                    return Err(format!(
                        "Cannot reserve a recovery copy for {}: {error}",
                        target.asset_path.display()
                    ));
                }
            };
            let mut backup_file = backup_file;
            let backup_result = (|| -> io::Result<()> {
                let mut original = File::open(&target.asset_path)?;
                io::copy(&mut original, &mut backup_file)?;
                backup_file.flush()?;
                backup_file.sync_all()
            })();
            drop(backup_file);
            if let Err(error) = backup_result {
                let _ = fs::remove_file(&backup_path);
                cleanup_staged(&staged);
                return Err(format!(
                    "Cannot back up {}: {error}",
                    target.asset_path.display()
                ));
            }
            Some(backup_path)
        } else {
            None
        };

        let target_asset_result = if let Some(backup) = &backup_path {
            (|| -> Result<AssetFile, String> {
                let file = File::open(backup).map_err(|error| {
                    format!("Cannot read recovery snapshot {}: {error}", backup.display())
                })?;
                AssetFile::read(file).map_err(|error| {
                    format!(
                        "Cannot safely update {}: {error}",
                        target.asset_path.display()
                    )
                })
            })()
        } else {
            empty_asset()
        };
        let mut target_asset = match target_asset_result {
            Ok(asset) => asset,
            Err(error) => {
                if let Some(backup) = &backup_path {
                    let _ = fs::remove_file(backup);
                }
                cleanup_staged(&staged);
                return Err(error);
            }
        };
        if let Err(error) = copy_slots(source, &mut target_asset, &fresh_plan.slots) {
            if let Some(backup) = &backup_path {
                let _ = fs::remove_file(backup);
            }
            cleanup_staged(&staged);
            return Err(error);
        }

        let (staged_path, mut staged_file) = match create_unique_temp(&target.asset_path, "stage") {
            Ok(value) => value,
            Err(error) => {
                if let Some(backup) = &backup_path {
                    let _ = fs::remove_file(backup);
                }
                cleanup_staged(&staged);
                return Err(format!(
                    "Cannot stage {}: {error}",
                    target.asset_path.display()
                ));
            }
        };
        let write_result = target_asset
            .write(&mut staged_file)
            .map_err(|error| error.to_string())
            .and_then(|()| staged_file.flush().map_err(|error| error.to_string()))
            .and_then(|()| staged_file.sync_all().map_err(|error| error.to_string()));
        drop(staged_file);
        if let Err(error) = write_result {
            let _ = fs::remove_file(&staged_path);
            if let Some(backup) = &backup_path {
                let _ = fs::remove_file(backup);
            }
            cleanup_staged(&staged);
            return Err(format!(
                "Cannot prepare {}: {error}",
                target.asset_path.display()
            ));
        }

        staged.push(StagedTarget {
            target: target.clone(),
            staged_path,
            backup_path,
        });
    }

    for (committed, (index, staged_target)) in staged.iter().enumerate().enumerate() {
        if cancelled.load(Ordering::Acquire) {
            let rolled_back = rollback_committed(&staged[..committed]);
            cleanup_staged(&staged[committed..]);
            let mut results = rolled_back;
            results.extend(staged[index..].iter().map(|entry| InstallUpdateResult {
                install_directory: entry.target.install_directory.clone(),
                state: InstallUpdateState::Cancelled,
                message: "Cancelled. This install was not changed.".into(),
                recovery_backup: None,
            }));
            return Ok(MultiInstallArtworkReport {
                title_id: fresh_plan.title_id.clone(),
                results,
                cancelled: true,
            });
        }

        let unchanged = if let Some(backup) = &staged_target.backup_path {
            files_equal(&staged_target.target.asset_path, backup).unwrap_or(false)
        } else {
            !staged_target.target.asset_path.exists()
        };
        if !unchanged {
            let rolled_back = rollback_committed(&staged[..committed]);
            cleanup_staged(&staged[committed..]);
            let mut results = rolled_back;
            results.push(InstallUpdateResult {
                install_directory: staged_target.target.install_directory.clone(),
                state: InstallUpdateState::Failed,
                message: "The destination changed or disappeared after preflight. No newer data was overwritten.".into(),
                recovery_backup: None,
            });
            results.extend(staged[index + 1..].iter().map(|entry| InstallUpdateResult {
                install_directory: entry.target.install_directory.clone(),
                state: InstallUpdateState::NotAttempted,
                message:
                    "Not attempted because another install changed during the operation.".into(),
                recovery_backup: None,
            }));
            return Ok(MultiInstallArtworkReport {
                title_id: fresh_plan.title_id.clone(),
                results,
                cancelled: false,
            });
        }

        if let Err(error) =
            crate::replace_file(&staged_target.staged_path, &staged_target.target.asset_path)
        {
            let rolled_back = rollback_committed(&staged[..committed]);
            cleanup_staged(&staged[committed..]);
            let mut results = rolled_back;
            results.push(InstallUpdateResult {
                install_directory: staged_target.target.install_directory.clone(),
                state: InstallUpdateState::Failed,
                message: format!("Cannot commit this install: {error}"),
                recovery_backup: None,
            });
            results.extend(staged[index + 1..].iter().map(|entry| InstallUpdateResult {
                install_directory: entry.target.install_directory.clone(),
                state: InstallUpdateState::NotAttempted,
                message: "Not attempted because another install failed.".into(),
                recovery_backup: None,
            }));
            return Ok(MultiInstallArtworkReport {
                title_id: fresh_plan.title_id.clone(),
                results,
                cancelled: false,
            });
        }
    }

    let results = staged
        .iter()
        .map(|entry| {
            let backup_cleanup = entry.backup_path.as_ref().and_then(|path| {
                fs::remove_file(path)
                    .err()
                    .map(|error| (path.clone(), error.to_string()))
            });
            InstallUpdateResult {
                install_directory: entry.target.install_directory.clone(),
                state: InstallUpdateState::Applied,
                message: backup_cleanup.as_ref().map_or_else(
                    || "Applied successfully.".into(),
                    |(path, error)| {
                        format!(
                            "Applied. Could not remove recovery copy {}: {error}",
                            path.display()
                        )
                    },
                ),
                recovery_backup: backup_cleanup.map(|(path, _)| path),
            }
        })
        .collect();
    Ok(MultiInstallArtworkReport {
        title_id: fresh_plan.title_id,
        results,
        cancelled: false,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use image::RgbaImage;
    use std::{
        fs,
        time::{SystemTime, UNIX_EPOCH},
    };

    struct TestDirectory(PathBuf);

    impl TestDirectory {
        fn new() -> Self {
            let nonce = SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .unwrap()
                .as_nanos();
            let path = std::env::temp_dir().join(format!(
                "aurorix-multi-install-{}-{nonce}",
                std::process::id()
            ));
            fs::create_dir_all(&path).unwrap();
            Self(path)
        }

        fn path(&self) -> &Path {
            &self.0
        }
    }

    impl Drop for TestDirectory {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    fn empty_asset_bytes() -> Vec<u8> {
        let mut bytes = vec![0u8; ASSET_HEADER_SIZE];
        bytes[0..4].copy_from_slice(&0x5258_4541u32.to_be_bytes());
        bytes[4..8].copy_from_slice(&1u32.to_be_bytes());
        bytes
    }

    fn source_asset() -> AssetFile {
        let mut asset = AssetFile::read(Cursor::new(empty_asset_bytes())).unwrap();
        asset
            .replace_image(
                2,
                &RgbaImage::from_pixel(4, 4, image::Rgba([10, 20, 30, 255])),
                aurora_core::Compression::None,
            )
            .unwrap();
        asset
    }

    fn install(root: &Path, name: &str) -> PathBuf {
        let path = root.join(name);
        fs::create_dir_all(&path).unwrap();
        path
    }

    #[test]
    fn plans_every_duplicate_install_and_reports_occupied_slots() {
        let root = TestDirectory::new();
        let first = install(root.path(), "4D5307E6_00000001");
        let second = install(root.path(), "4D5307E6_00000002");
        let occupied = source_asset();
        let mut bytes = Vec::new();
        occupied.write(&mut bytes).unwrap();
        fs::write(first.join("GC4D5307E6.asset"), &bytes).unwrap();
        fs::write(second.join("GC4D5307E6.asset"), empty_asset_bytes()).unwrap();

        let plan =
            plan_multi_install_artwork(root.path(), "4d5307e6", ArtworkAssetKind::Cover, &[2])
                .unwrap();

        assert_eq!(plan.targets.len(), 2);
        assert_eq!(plan.targets[0].occupied_slots, vec![2]);
        assert!(plan.targets[1].occupied_slots.is_empty());
    }

    #[test]
    fn applies_only_selected_install_folders() {
        let root = TestDirectory::new();
        let first = install(root.path(), "4D5307E6_00000001");
        let second = install(root.path(), "4D5307E6_00000002");
        let source = source_asset();
        let unselected_original = empty_asset_bytes();
        let unselected_path = first.join("GC4D5307E6.asset");
        fs::write(&unselected_path, &unselected_original).unwrap();
        let mut plan =
            plan_multi_install_artwork(root.path(), "4D5307E6", ArtworkAssetKind::Cover, &[2])
                .unwrap();
        let selected_path = plan.targets[1].asset_path.clone();
        plan.targets[0].selected = false;

        let report = apply_multi_install_artwork(&plan, &source, &AtomicBool::new(false)).unwrap();

        assert_eq!(report.results.len(), 1);
        assert!(report.succeeded());
        assert!(selected_path.exists());
        assert_eq!(fs::read(&unselected_path).unwrap(), unselected_original);
        assert!(first.exists());
        assert!(second.exists());
    }

    #[test]
    fn rejects_multi_install_apply_when_no_targets_are_selected() {
        let root = TestDirectory::new();
        install(root.path(), "4D5307E6_00000001");
        let source = source_asset();
        let mut plan =
            plan_multi_install_artwork(root.path(), "4D5307E6", ArtworkAssetKind::Cover, &[2])
                .unwrap();
        plan.targets[0].selected = false;

        let result = apply_multi_install_artwork(&plan, &source, &AtomicBool::new(false));

        assert!(matches!(result, Err(error) if error.contains("Select at least one install")));
    }

    #[test]
    fn applies_selected_slot_to_every_install_and_preserves_other_slots_and_source() {
        let root = TestDirectory::new();
        let first = install(root.path(), "4D5307E6_00000001");
        let second = install(root.path(), "4D5307E6_00000002");
        let source = source_asset();
        let mut original = AssetFile::read(Cursor::new(empty_asset_bytes())).unwrap();
        original
            .replace_image(
                4,
                &RgbaImage::from_pixel(4, 4, image::Rgba([1, 2, 3, 255])),
                aurora_core::Compression::None,
            )
            .unwrap();
        let mut original_bytes = Vec::new();
        original.write(&mut original_bytes).unwrap();
        fs::write(first.join("GC4D5307E6.asset"), &original_bytes).unwrap();
        fs::write(second.join("unrelated.txt"), b"leave me alone").unwrap();

        let mut source_before = Vec::new();
        source.write(&mut source_before).unwrap();
        let plan =
            plan_multi_install_artwork(root.path(), "4D5307E6", ArtworkAssetKind::Cover, &[2])
                .unwrap();
        let report = apply_multi_install_artwork(&plan, &source, &AtomicBool::new(false)).unwrap();

        assert!(report.succeeded());
        assert_eq!(report.applied_count(), 2);
        assert_eq!(
            fs::read(second.join("unrelated.txt")).unwrap(),
            b"leave me alone"
        );
        assert_eq!(fs::read(first.join("GC4D5307E6.asset")).unwrap(), {
            let mut expected = AssetFile::read(Cursor::new(original_bytes)).unwrap();
            expected
                .replace_image(
                    2,
                    &RgbaImage::from_pixel(4, 4, image::Rgba([10, 20, 30, 255])),
                    aurora_core::Compression::None,
                )
                .unwrap();
            let mut bytes = Vec::new();
            expected.write(&mut bytes).unwrap();
            bytes
        });
        let mut source_after = Vec::new();
        source.write(&mut source_after).unwrap();
        assert_eq!(source_before, source_after);
    }

    #[cfg(unix)]
    #[test]
    fn rejects_symlink_artwork_destinations() {
        use std::os::unix::fs::symlink;

        let root = TestDirectory::new();
        let install_directory = install(root.path(), "4D5307E6_00000001");
        let external = root.path().join("external.asset");
        fs::write(&external, empty_asset_bytes()).unwrap();
        symlink(&external, install_directory.join("GC4D5307E6.asset")).unwrap();

        let result = plan_multi_install_artwork(
            root.path(),
            "4D5307E6",
            ArtworkAssetKind::Cover,
            &[2],
        );

        assert!(matches!(result, Err(error) if error.contains("not a regular file")));
        assert_eq!(fs::read(external).unwrap(), empty_asset_bytes());
    }

    #[test]
    fn rejects_a_damaged_destination_before_changing_any_install() {
        let root = TestDirectory::new();
        let first = install(root.path(), "4D5307E6_00000001");
        let second = install(root.path(), "4D5307E6_00000002");
        fs::write(first.join("GC4D5307E6.asset"), b"damaged").unwrap();
        fs::write(second.join("GC4D5307E6.asset"), empty_asset_bytes()).unwrap();

        let error =
            plan_multi_install_artwork(root.path(), "4D5307E6", ArtworkAssetKind::Cover, &[2])
                .unwrap_err();

        assert!(error.contains("Cannot safely read existing artwork"));
        assert_eq!(
            fs::read(second.join("GC4D5307E6.asset")).unwrap(),
            empty_asset_bytes()
        );
    }

    #[test]
    fn refuses_to_apply_if_the_target_set_changed_after_the_plan() {
        let root = TestDirectory::new();
        install(root.path(), "4D5307E6_00000001");
        let plan =
            plan_multi_install_artwork(root.path(), "4D5307E6", ArtworkAssetKind::Cover, &[2])
                .unwrap();
        install(root.path(), "4D5307E6_00000002");
        let report = apply_multi_install_artwork(&plan, &source_asset(), &AtomicBool::new(false))
            .unwrap_err();

        assert!(report.contains("install list changed"));
    }

    #[test]
    fn cancellation_before_staging_changes_no_install() {
        let root = TestDirectory::new();
        let first = install(root.path(), "4D5307E6_00000001");
        let plan =
            plan_multi_install_artwork(root.path(), "4D5307E6", ArtworkAssetKind::Cover, &[2])
                .unwrap();
        let cancelled = AtomicBool::new(true);

        let report = apply_multi_install_artwork(&plan, &source_asset(), &cancelled).unwrap();

        assert!(report.cancelled);
        assert_eq!(report.results[0].state, InstallUpdateState::Cancelled);
        assert!(!first.join("GC4D5307E6.asset").exists());
    }

    #[test]
    fn validates_title_id_slots_and_existing_asset_names() {
        let root = TestDirectory::new();
        install(root.path(), "4D5307E6_00000001");
        assert!(
            plan_multi_install_artwork(root.path(), "../bad", ArtworkAssetKind::Cover, &[2])
                .is_err()
        );
        assert!(
            plan_multi_install_artwork(root.path(), "4D5307E6", ArtworkAssetKind::Cover, &[3])
                .is_err()
        );
        assert!(
            plan_multi_install_artwork(root.path(), "4D5307E6", ArtworkAssetKind::Cover, &[])
                .is_err()
        );
    }
    #[test]
    fn rollback_restores_existing_install_and_removes_new_install_output() {
        let root = TestDirectory::new();
        let existing_dir = install(root.path(), "4D5307E6_00000001");
        let new_dir = install(root.path(), "4D5307E6_00000002");
        let existing_path = existing_dir.join("GC4D5307E6.asset");
        let new_path = new_dir.join("GC4D5307E6.asset");
        let backup_path = existing_dir.join(".aurorix-backup.test");
        let staged_path = existing_dir.join(".aurorix-stage.test");
        fs::write(&existing_path, b"new contents").unwrap();
        fs::write(&backup_path, b"original contents").unwrap();
        fs::write(&new_path, b"newly created contents").unwrap();

        let staged = [
            StagedTarget {
                target: ArtworkTarget {
                    install_directory: existing_dir,
                    asset_path: existing_path.clone(),
                    existed_before: true,
                    occupied_slots: vec![2],
                    selected: true,
                },
                staged_path: staged_path.clone(),
                backup_path: Some(backup_path.clone()),
            },
            StagedTarget {
                target: ArtworkTarget {
                    install_directory: new_dir,
                    asset_path: new_path.clone(),
                    existed_before: false,
                    occupied_slots: Vec::new(),
                    selected: true,
                },
                staged_path,
                backup_path: None,
            },
        ];

        let results = rollback_committed(&staged);

        assert_eq!(results[0].state, InstallUpdateState::RolledBack);
        assert_eq!(results[1].state, InstallUpdateState::RolledBack);
        assert_eq!(fs::read(existing_path).unwrap(), b"original contents");
        assert!(!new_path.exists());
        assert!(!backup_path.exists());
    }

    #[test]
    fn refuses_to_commit_when_an_install_disappears_after_confirmation() {
        let root = TestDirectory::new();
        let first = install(root.path(), "4D5307E6_00000001");
        let second = install(root.path(), "4D5307E6_00000002");
        let plan =
            plan_multi_install_artwork(root.path(), "4D5307E6", ArtworkAssetKind::Cover, &[2])
                .unwrap();
        fs::remove_dir_all(second).unwrap();

        let error = apply_multi_install_artwork(&plan, &source_asset(), &AtomicBool::new(false))
            .unwrap_err();

        assert!(
            error.contains("install folders were found") || error.contains("install list changed")
        );
        assert!(!first.join("GC4D5307E6.asset").exists());
    }

    #[test]
    fn artwork_kinds_map_to_the_csharp_asset_file_prefixes() {
        assert_eq!(
            ArtworkAssetKind::Cover.file_name("4D5307E6"),
            "GC4D5307E6.asset"
        );
        assert_eq!(
            ArtworkAssetKind::Background.file_name("4D5307E6"),
            "BK4D5307E6.asset"
        );
        assert_eq!(
            ArtworkAssetKind::IconBanner.file_name("4D5307E6"),
            "GL4D5307E6.asset"
        );
        assert_eq!(
            ArtworkAssetKind::Screenshots.file_name("4D5307E6"),
            "SS4D5307E6.asset"
        );
    }
}
