//! Original Xbox metadata lookup.
//!
//! Port of `AuroraAssetTool/AssetFormat/OriginalXboxMetadataClient.cs` on `main`. MobCat's
//! Title ID database supplies the English game name and the XBMC4Gamers worldwide synopsis
//! workbook supplies descriptive metadata, matched only on an exact normalized title.
//!
//! This module only reads provider data. It never writes to `content.db` or any other user
//! file outside its own cache directory.

mod cache;
mod metadata;
mod mobcat;
mod titles;
mod workbook;

#[cfg(test)]
mod tests;

use cache::{CachePolicy, Source};
use sha2::{Digest, Sha256};
use std::{
    path::{Path, PathBuf},
    sync::{atomic::AtomicBool, Arc, Mutex},
};

const MOBCAT_URL: &str = "https://mobcat.zip/XboxIDs/titleIDs.db";
const SYNOPSIS_URL: &str = "https://raw.githubusercontent.com/jazzycian/XBMC4Gamers-Synopsis-Information/master/Xbox%20Worldwide%20Game%20Info%20XBMC4Gamers.xlsx";
const MOBCAT_FILE: &str = "MobCatsOGXboxTitleIDs-v2.db";
const SYNOPSIS_FILE: &str = "XboxWorldwideGameInfo.xlsx";

pub use metadata::{
    merge_metadata, normalize_release_date, parse_live_rating, should_query_x360db_fallback,
};

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct OriginalXboxGameInfo {
    pub title_id: String,
    pub title_name: Option<String>,
    pub description: Option<String>,
    pub publisher: Option<String>,
    pub developer: Option<String>,
    /// The workbook's value as stored, for example `26 Mar 2002`. Not normalized.
    pub release_date: Option<String>,
    pub genre: Option<String>,
}

#[derive(Debug, thiserror::Error)]
pub enum OriginalXboxError {
    #[error("Title ID must be eight hexadecimal characters")]
    InvalidTitleId,
    #[error("Original Xbox metadata lookup was cancelled")]
    Cancelled,
    #[error("no local data directory is available for the metadata cache")]
    NoCacheDirectory,
    #[error(
        "Original Xbox metadata provider '{host}' failed while downloading '{file}': {detail}"
    )]
    Download {
        file: &'static str,
        host: String,
        detail: String,
    },
    #[error("timed out downloading '{file}' from Original Xbox metadata provider '{host}'")]
    Timeout { file: &'static str, host: String },
    #[error("'{file}' from '{host}' exceeded the {limit}-byte size limit")]
    TooLarge {
        file: &'static str,
        host: String,
        limit: u64,
    },
    #[error("Original Xbox metadata provider '{host}' returned invalid '{file}': {detail}")]
    InvalidDownload {
        file: &'static str,
        host: String,
        detail: String,
    },
    #[error("invalid Original Xbox metadata in '{file}': {detail}")]
    InvalidData { file: &'static str, detail: String },
    #[error("Original Xbox metadata cache error: {0}")]
    Io(#[from] std::io::Error),
}

struct SynopsisMemo {
    digest: [u8; 32],
    index: Arc<workbook::SynopsisIndex>,
}

/// Blocking client. Call it from a worker thread.
pub struct OriginalXboxClient {
    http: reqwest::blocking::Client,
    cache_directory: PathBuf,
    mobcat_url: String,
    synopsis_url: String,
    policy: CachePolicy,
    // Also serializes lookups so concurrent callers cannot replace a shared cache file.
    memo: Mutex<Option<SynopsisMemo>>,
}

impl OriginalXboxClient {
    pub fn new() -> Result<Self, OriginalXboxError> {
        let directory = dirs::data_local_dir()
            .ok_or(OriginalXboxError::NoCacheDirectory)?
            .join("Aurorix")
            .join("MetadataCache");
        Self::with_cache_directory(directory)
    }

    pub fn with_cache_directory(directory: impl Into<PathBuf>) -> Result<Self, OriginalXboxError> {
        Self::with_sources(
            directory.into(),
            MOBCAT_URL.into(),
            SYNOPSIS_URL.into(),
            CachePolicy::default(),
        )
    }

    fn with_sources(
        cache_directory: PathBuf,
        mobcat_url: String,
        synopsis_url: String,
        policy: CachePolicy,
    ) -> Result<Self, OriginalXboxError> {
        Ok(Self {
            http: cache::http_client(&policy)?,
            cache_directory,
            mobcat_url,
            synopsis_url,
            policy,
            memo: Mutex::new(None),
        })
    }

    /// Looks up one Title ID. Returns `Ok(None)` when MobCat has no entry for it.
    ///
    /// Setting `cancelled` stops the lookup between network reads and retries. A connection
    /// attempt already in progress runs until it returns or times out.
    pub fn get_game_info(
        &self,
        title_id: &str,
        cancelled: &AtomicBool,
    ) -> Result<Option<OriginalXboxGameInfo>, OriginalXboxError> {
        let id = crate::online::normalize_title_id(title_id)
            .map_err(|_| OriginalXboxError::InvalidTitleId)?;
        let mut memo = self
            .memo
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner());

        let database = cache::ensure(
            &self.http,
            &Source {
                file_name: MOBCAT_FILE,
                url: &self.mobcat_url,
            },
            &self.cache_directory,
            &self.policy,
            cancelled,
            &mut |path| mobcat::validate(path),
        )?;
        let Some(title) =
            mobcat::lookup(&database, &id).map_err(|detail| OriginalXboxError::InvalidData {
                file: MOBCAT_FILE,
                detail,
            })?
        else {
            return Ok(None);
        };
        let game_name = titles::clean_display_name(&title.name);

        let max_bytes = self.policy.max_bytes;
        let workbook_path = cache::ensure(
            &self.http,
            &Source {
                file_name: SYNOPSIS_FILE,
                url: &self.synopsis_url,
            },
            &self.cache_directory,
            &self.policy,
            cancelled,
            &mut |path| load_index(path, max_bytes, &mut memo).map(|_| ()),
        )?;
        let index = load_index(&workbook_path, max_bytes, &mut memo).map_err(|detail| {
            OriginalXboxError::InvalidData {
                file: SYNOPSIS_FILE,
                detail,
            }
        })?;
        cache::check_cancelled(cancelled)?;

        let fields = index
            .get(&titles::normalize_synopsis_title(&game_name))
            .cloned()
            .unwrap_or_default();
        Ok(Some(OriginalXboxGameInfo {
            title_id: id,
            title_name: Some(game_name),
            description: fields.description,
            publisher: fields.publisher.or(title.publisher),
            developer: fields.developer,
            release_date: fields.release_date,
            genre: fields.genre,
        }))
    }
}

/// Parses the workbook, reusing the previous index while the file's bytes are unchanged.
fn load_index(
    path: &Path,
    max_bytes: u64,
    memo: &mut Option<SynopsisMemo>,
) -> Result<Arc<workbook::SynopsisIndex>, String> {
    let bytes = cache::read_bounded(path, max_bytes).map_err(|error| error.to_string())?;
    let digest: [u8; 32] = Sha256::digest(&bytes).into();
    if let Some(memo) = memo.as_ref().filter(|memo| memo.digest == digest) {
        return Ok(Arc::clone(&memo.index));
    }
    let index = Arc::new(workbook::parse(&bytes)?);
    *memo = Some(SynopsisMemo {
        digest,
        index: Arc::clone(&index),
    });
    Ok(index)
}
