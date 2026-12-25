//! GameData folder validation, removable-drive discovery, and location persistence.

use aurora_core::game_data::{scan_game_data, GameDataEntry};
use std::{
    fs,
    path::{Path, PathBuf},
};

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum GameDataFolderState {
    Empty,
    NoRecognizedTitles,
    Ready,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct GameDataFolder {
    pub entries: Vec<GameDataEntry>,
    pub state: GameDataFolderState,
}

/// Validates a selected GameData root and scans its immediate title directories.
/// Empty and non-empty-but-unrecognized folders are distinct states.
pub fn inspect_game_data_folder(path: impl AsRef<Path>) -> Result<GameDataFolder, String> {
    let path = path.as_ref();
    let metadata = fs::metadata(path).map_err(|error| {
        format!(
            "GameData folder is missing or inaccessible ({}): {error}",
            path.display()
        )
    })?;
    if !metadata.is_dir() {
        return Err(format!(
            "The selected GameData path is not a folder: {}",
            path.display()
        ));
    }

    let mut has_entries = false;
    let directory = fs::read_dir(path)
        .map_err(|error| format!("Cannot read GameData folder {}: {error}", path.display()))?;
    for entry in directory {
        entry.map_err(|error| format!("Cannot read an entry in {}: {error}", path.display()))?;
        has_entries = true;
    }

    let entries = scan_game_data(path)
        .map_err(|error| format!("Cannot scan GameData folder {}: {error}", path.display()))?;
    let state = if !has_entries {
        GameDataFolderState::Empty
    } else if entries.is_empty() {
        GameDataFolderState::NoRecognizedTitles
    } else {
        GameDataFolderState::Ready
    };

    Ok(GameDataFolder { entries, state })
}

/// Searches drive/mount roots using the same two Aurora layouts as the C# app.
pub fn discover_game_data_in_roots(roots: &[PathBuf]) -> Option<PathBuf> {
    const RELATIVE_PATHS: [&str; 2] = ["Apps/Aurora/Data/GameData", "Aurora/Data/GameData"];

    for root in roots {
        for relative in RELATIVE_PATHS {
            let candidate = root.join(relative);
            if candidate.is_dir() {
                return Some(candidate);
            }
        }
    }
    None
}

/// Resolves a Title ID using the C# provider order. Provider failures and empty
/// names fall through without blocking the local GameData scan.
pub fn resolve_title_name_with<X, M, U>(
    title_id: &str,
    x360db: X,
    mobcat: M,
    xboxunity: U,
) -> Option<String>
where
    X: FnOnce(&str) -> Result<Option<String>, String>,
    M: FnOnce(&str) -> Result<Option<String>, String>,
    U: FnOnce(&str) -> Result<Option<String>, String>,
{
    fn usable_name(result: Result<Option<String>, String>) -> Option<String> {
        result
            .ok()
            .flatten()
            .map(|name| name.trim().to_string())
            .filter(|name| !name.is_empty())
    }

    usable_name(x360db(title_id))
        .or_else(|| usable_name(mobcat(title_id)))
        .or_else(|| usable_name(xboxunity(title_id)))
}

/// Returns likely drive and removable-volume roots for the current platform.
pub fn system_search_roots() -> Vec<PathBuf> {
    #[cfg(windows)]
    {
        return ('A'..='Z')
            .map(|letter| PathBuf::from(format!("{letter}:\\")))
            .collect();
    }

    #[cfg(target_os = "macos")]
    let mount_parents = [PathBuf::from("/Volumes")];

    #[cfg(all(unix, not(target_os = "macos")))]
    let mount_parents = [
        PathBuf::from("/media"),
        PathBuf::from("/mnt"),
        PathBuf::from("/run/media"),
    ];

    #[cfg(unix)]
    {
        fn add_directory_and_children(roots: &mut Vec<PathBuf>, parent: &Path, depth: usize) {
            if depth == 0 || !parent.is_dir() {
                return;
            }
            if let Ok(children) = fs::read_dir(parent) {
                for child in children
                    .flatten()
                    .map(|entry| entry.path())
                    .filter(|path| path.is_dir())
                {
                    roots.push(child.clone());
                    add_directory_and_children(roots, &child, depth - 1);
                }
            }
        }

        let mut roots = Vec::new();
        for parent in mount_parents {
            if !parent.is_dir() {
                continue;
            }
            roots.push(parent.clone());
            // Linux removable volumes commonly mount at /media/<user>/<label>.
            add_directory_and_children(&mut roots, &parent, 2);
        }
        roots
    }

    #[cfg(not(any(unix, windows)))]
    {
        Vec::new()
    }
}

/// Returns the per-user configuration file used only for the last GameData path.
pub fn default_settings_file() -> Option<PathBuf> {
    #[cfg(windows)]
    let root = std::env::var_os("APPDATA").map(PathBuf::from);

    #[cfg(target_os = "macos")]
    let root = std::env::var_os("HOME")
        .map(PathBuf::from)
        .map(|home| home.join("Library").join("Application Support"));

    #[cfg(all(unix, not(target_os = "macos")))]
    let root = std::env::var_os("XDG_CONFIG_HOME")
        .map(PathBuf::from)
        .or_else(|| {
            std::env::var_os("HOME")
                .map(PathBuf::from)
                .map(|home| home.join(".config"))
        });

    root.map(|directory| directory.join("Aurorix").join("game-data-path.txt"))
}

pub fn load_last_valid_game_data_path(settings_file: &Path) -> Option<PathBuf> {
    let stored = fs::read_to_string(settings_file).ok()?;
    let path = PathBuf::from(stored.trim());
    if path.as_os_str().is_empty() || !path.is_dir() {
        return None;
    }
    Some(path)
}

/// Writes a validated directory path atomically. Invalid paths are never persisted.
pub fn save_game_data_path(settings_file: &Path, path: &Path) -> Result<(), String> {
    if !path.is_dir() {
        return Err(format!(
            "Refusing to save an invalid GameData path: {}",
            path.display()
        ));
    }
    let parent = settings_file
        .parent()
        .ok_or_else(|| "The GameData settings path has no parent directory.".to_string())?;
    fs::create_dir_all(parent).map_err(|error| {
        format!(
            "Cannot create settings directory {}: {error}",
            parent.display()
        )
    })?;

    let temporary = settings_file.with_extension(format!("{}.tmp", std::process::id()));
    fs::write(&temporary, path.to_string_lossy().as_bytes())
        .map_err(|error| format!("Cannot write GameData settings: {error}"))?;
    crate::replace_file(&temporary, settings_file).map_err(|error| {
        let _ = fs::remove_file(&temporary);
        format!("Cannot save GameData settings: {error}")
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::{SystemTime, UNIX_EPOCH};

    struct TestDirectory(PathBuf);

    impl TestDirectory {
        fn new() -> Self {
            let unique = SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .unwrap()
                .as_nanos();
            let path = std::env::temp_dir().join(format!(
                "aurorix-gamedata-ui-{}-{unique}",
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

    #[test]
    fn title_name_resolution_prefers_x360db_and_stops_after_a_match() {
        let calls = std::cell::RefCell::new(Vec::new());
        let name = resolve_title_name_with(
            "4D5307E6",
            |id| {
                calls.borrow_mut().push(format!("x360db:{id}"));
                Ok(Some(" Halo 2 ".into()))
            },
            |id| {
                calls.borrow_mut().push(format!("mobcat:{id}"));
                Ok(Some("Original Xbox title".into()))
            },
            |id| {
                calls.borrow_mut().push(format!("xboxunity:{id}"));
                Ok(Some("Unity title".into()))
            },
        );

        assert_eq!(name.as_deref(), Some("Halo 2"));
        assert_eq!(calls.into_inner(), vec!["x360db:4D5307E6"]);
    }

    #[test]
    fn title_name_resolution_falls_back_to_mobcat_after_x360db_failure() {
        let calls = std::cell::RefCell::new(Vec::new());
        let name = resolve_title_name_with(
            "4D5307E6",
            |id| {
                calls.borrow_mut().push(format!("x360db:{id}"));
                Err("provider unavailable".into())
            },
            |id| {
                calls.borrow_mut().push(format!("mobcat:{id}"));
                Ok(Some("Original Xbox game".into()))
            },
            |id| {
                calls.borrow_mut().push(format!("xboxunity:{id}"));
                Ok(Some("Unity title".into()))
            },
        );

        assert_eq!(name.as_deref(), Some("Original Xbox game"));
        assert_eq!(
            calls.into_inner(),
            vec!["x360db:4D5307E6", "mobcat:4D5307E6"]
        );
    }

    #[test]
    fn title_name_resolution_uses_xboxunity_after_empty_and_failed_results() {
        let calls = std::cell::RefCell::new(Vec::new());
        let name = resolve_title_name_with(
            "4D5307E6",
            |id| {
                calls.borrow_mut().push(format!("x360db:{id}"));
                Ok(Some("  ".into()))
            },
            |id| {
                calls.borrow_mut().push(format!("mobcat:{id}"));
                Err("database unavailable".into())
            },
            |id| {
                calls.borrow_mut().push(format!("xboxunity:{id}"));
                Ok(Some("Unity fallback".into()))
            },
        );

        assert_eq!(name.as_deref(), Some("Unity fallback"));
        assert_eq!(
            calls.into_inner(),
            vec![
                "x360db:4D5307E6",
                "mobcat:4D5307E6",
                "xboxunity:4D5307E6"
            ]
        );
    }

    #[test]
    fn title_name_resolution_keeps_unknown_fallback_when_all_sources_fail() {
        let name = resolve_title_name_with(
            "4D5307E6",
            |_| Err("x360db unavailable".into()),
            |_| Ok(None),
            |_| Err("XboxUnity unavailable".into()),
        );
        assert_eq!(name, None);
    }

    #[test]
    fn rejects_missing_paths_and_regular_files() {
        let temp = TestDirectory::new();
        let missing = temp.path().join("missing");
        assert!(inspect_game_data_folder(&missing)
            .unwrap_err()
            .contains("missing or inaccessible"));

        let file = temp.path().join("not-a-folder");
        fs::write(&file, b"data").unwrap();
        assert!(inspect_game_data_folder(&file)
            .unwrap_err()
            .contains("not a folder"));
    }

    #[test]
    fn distinguishes_empty_unrecognized_and_valid_folders() {
        let temp = TestDirectory::new();
        assert_eq!(
            inspect_game_data_folder(temp.path()).unwrap().state,
            GameDataFolderState::Empty
        );

        fs::create_dir(temp.path().join("not-a-title")).unwrap();
        assert_eq!(
            inspect_game_data_folder(temp.path()).unwrap().state,
            GameDataFolderState::NoRecognizedTitles
        );

        fs::create_dir(temp.path().join("4D5307E6_00000001")).unwrap();
        let inspected = inspect_game_data_folder(temp.path()).unwrap();
        assert_eq!(inspected.state, GameDataFolderState::Ready);
        assert_eq!(inspected.entries.len(), 1);
        assert_eq!(inspected.entries[0].title_id, "4D5307E6");
    }

    #[test]
    fn discovers_both_supported_aurora_layouts() {
        let temp = TestDirectory::new();
        let first = temp.path().join("usb-one");
        let second = temp.path().join("usb-two");
        fs::create_dir_all(first.join("Apps/Aurora/Data/GameData")).unwrap();
        fs::create_dir_all(second.join("Aurora/Data/GameData")).unwrap();

        assert_eq!(
            discover_game_data_in_roots(&[first.clone(), second.clone()]),
            Some(first.join("Apps/Aurora/Data/GameData"))
        );
        assert_eq!(
            discover_game_data_in_roots(std::slice::from_ref(&second)),
            Some(second.join("Aurora/Data/GameData"))
        );
    }

    #[test]
    fn discovery_reflects_removed_and_newly_attached_roots() {
        let temp = TestDirectory::new();
        let usb = temp.path().join("usb");
        fs::create_dir_all(usb.join("Aurora/Data/GameData")).unwrap();

        assert_eq!(
            discover_game_data_in_roots(std::slice::from_ref(&usb)),
            Some(usb.join("Aurora/Data/GameData"))
        );
        assert_eq!(discover_game_data_in_roots(&[]), None);
    }

    #[test]
    fn persists_only_valid_paths_and_loads_existing_locations() {
        let temp = TestDirectory::new();
        let settings = temp.path().join("config/Aurorix/game-data-path.txt");
        let game_data = temp.path().join("GameData");
        fs::create_dir(&game_data).unwrap();

        save_game_data_path(&settings, &game_data).unwrap();
        assert_eq!(
            load_last_valid_game_data_path(&settings),
            Some(game_data.clone())
        );

        let invalid = temp.path().join("missing");
        assert!(save_game_data_path(&settings, &invalid).is_err());
        assert_eq!(load_last_valid_game_data_path(&settings), Some(game_data));
    }

    #[test]
    fn ignores_a_persisted_path_that_was_removed() {
        let temp = TestDirectory::new();
        let settings = temp.path().join("game-data-path.txt");
        fs::write(
            &settings,
            temp.path().join("removed").to_string_lossy().as_bytes(),
        )
        .unwrap();
        assert_eq!(load_last_valid_game_data_path(&settings), None);
    }
}
