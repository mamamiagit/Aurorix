//! Offline discovery of Aurora GameData installations.
//!
//! Aurora stores each installed title in a directory named
//! `TITLEID_CONTENTID`, where TITLEID is exactly eight hexadecimal digits.
//! A title can have more than one installation directory, so scanning groups
//! directories by Title ID instead of silently selecting only one.

use std::{
    collections::BTreeMap,
    fs, io,
    path::{Path, PathBuf},
};

/// One unique title discovered under a GameData directory.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct GameDataEntry {
    /// Normalized eight-character uppercase hexadecimal Title ID.
    pub title_id: String,
    /// Every matching install directory for this title, in path sort order.
    pub install_directories: Vec<PathBuf>,
}

/// Scans one GameData directory without making any network requests.
///
/// Invalid directory names and non-directory entries are ignored. Multiple
/// installs with the same Title ID are retained in one entry. An I/O error
/// while enumerating the selected root is returned to the caller so the UI can
/// report the inaccessible path instead of presenting a misleading empty list.
pub fn scan_game_data(root: impl AsRef<Path>) -> io::Result<Vec<GameDataEntry>> {
    let root = root.as_ref();
    let mut by_title: BTreeMap<String, Vec<PathBuf>> = BTreeMap::new();

    for entry in fs::read_dir(root)? {
        let entry = entry?;
        let file_type = entry.file_type()?;
        if !file_type.is_dir() {
            continue;
        }

        let name = entry.file_name();
        let name = name.to_string_lossy();
        let Some(title_id) = title_id_from_directory_name(&name) else {
            continue;
        };

        by_title.entry(title_id).or_default().push(entry.path());
    }

    Ok(by_title
        .into_iter()
        .map(|(title_id, mut install_directories)| {
            install_directories.sort();
            GameDataEntry {
                title_id,
                install_directories,
            }
        })
        .collect())
}

/// Extracts a Title ID from an Aurora install directory name.
///
/// The first eight characters must be hexadecimal and the ninth character
/// must be an underscore. The content ID suffix must be non-empty, matching
/// the directory naming convention used by the C# production app.
pub fn title_id_from_directory_name(name: &str) -> Option<String> {
    let bytes = name.as_bytes();
    if bytes.len() <= 9 || bytes[8] != b'_' || !bytes[..8].iter().all(u8::is_ascii_hexdigit) {
        return None;
    }

    Some(name[..8].to_ascii_uppercase())
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{
        fs,
        sync::atomic::{AtomicUsize, Ordering},
        time::{SystemTime, UNIX_EPOCH},
    };

    static NEXT_TEMP: AtomicUsize = AtomicUsize::new(0);

    struct TempDir(PathBuf);

    impl TempDir {
        fn new() -> Self {
            let nonce = SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .expect("system clock should be after epoch")
                .as_nanos();
            let sequence = NEXT_TEMP.fetch_add(1, Ordering::Relaxed);
            let path = std::env::temp_dir().join(format!(
                "aurorix-game-data-test-{}-{nonce}-{sequence}",
                std::process::id()
            ));
            fs::create_dir_all(&path).expect("create temporary directory");
            Self(path)
        }

        fn path(&self) -> &Path {
            &self.0
        }
    }

    impl Drop for TempDir {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn title_id_parser_requires_eight_hex_digits_and_nonempty_content_id() {
        assert_eq!(
            title_id_from_directory_name("4D5307E6_00000001"),
            Some("4D5307E6".into())
        );
        assert_eq!(
            title_id_from_directory_name("4d5307e6_content"),
            Some("4D5307E6".into())
        );
        assert_eq!(title_id_from_directory_name("4D5307E_00000001"), None);
        assert_eq!(title_id_from_directory_name("4D5307E6_"), None);
        assert_eq!(title_id_from_directory_name("4D5307E6"), None);
        assert_eq!(title_id_from_directory_name("NOTHEX00_00000001"), None);
    }

    #[test]
    fn scan_ignores_unrelated_entries_and_sorts_unique_title_ids() {
        let temp = TempDir::new();
        for name in [
            "4D5307E6_00000001",
            "584108B4_00000002",
            "not-a-title",
            "4D5307E_00000003",
        ] {
            fs::create_dir(temp.path().join(name)).expect("create install directory");
        }
        fs::write(temp.path().join("4D5307E6_00000004"), b"not a directory")
            .expect("create unrelated file");

        let entries = scan_game_data(temp.path()).expect("scan GameData");

        assert_eq!(
            entries
                .iter()
                .map(|entry| entry.title_id.as_str())
                .collect::<Vec<_>>(),
            vec!["4D5307E6", "584108B4"]
        );
        assert_eq!(entries[0].install_directories.len(), 1);
        assert_eq!(entries[1].install_directories.len(), 1);
    }

    #[test]
    fn scan_preserves_every_duplicate_install_for_a_title() {
        let temp = TempDir::new();
        for name in [
            "4D5307E6_00000002",
            "4D5307E6_00000001",
            "4d5307e6_00000003",
        ] {
            fs::create_dir(temp.path().join(name)).expect("create install directory");
        }

        let entries = scan_game_data(temp.path()).expect("scan GameData");

        assert_eq!(entries.len(), 1);
        assert_eq!(entries[0].title_id, "4D5307E6");
        assert_eq!(entries[0].install_directories.len(), 3);
        assert!(entries[0]
            .install_directories
            .windows(2)
            .all(|pair| pair[0] <= pair[1]));
    }

    #[test]
    fn scan_returns_an_error_for_a_missing_root() {
        let temp = TempDir::new();
        let missing = temp.path().join("missing");

        assert_eq!(
            scan_game_data(&missing)
                .expect_err("missing root must be reported")
                .kind(),
            io::ErrorKind::NotFound
        );
    }
}
