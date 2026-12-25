//! Bounded download and on-disk cache for the two metadata source files.
//!
//! A file replaces the cached copy only after it has passed size and content validation, so a
//! failed refresh never damages the last known-good copy.

use super::OriginalXboxError;
use sha2::{Digest, Sha256};
use std::{
    fs::{self, File},
    io::{Read, Write},
    path::{Path, PathBuf},
    sync::atomic::{AtomicBool, AtomicU64, Ordering},
    thread,
    time::{Duration, Instant, SystemTime},
};

const MAX_RETRY_DELAY: Duration = Duration::from_secs(30);
const MAX_REDIRECTS: usize = 5;
const ATTEMPTS: u32 = 2;

static TEMP_SEQUENCE: AtomicU64 = AtomicU64::new(0);

#[derive(Clone, Debug)]
pub(super) struct CachePolicy {
    pub max_age: Duration,
    pub max_bytes: u64,
    pub attempt_timeout: Duration,
    /// Attempt number times this is the delay used without a `Retry-After` header.
    pub retry_unit: Duration,
}

impl Default for CachePolicy {
    fn default() -> Self {
        Self {
            max_age: Duration::from_secs(7 * 24 * 60 * 60),
            max_bytes: 64 * 1024 * 1024,
            attempt_timeout: Duration::from_secs(45),
            retry_unit: Duration::from_secs(1),
        }
    }
}

pub(super) struct Source<'a> {
    pub file_name: &'static str,
    pub url: &'a str,
}

type Validator<'a> = dyn FnMut(&Path) -> Result<(), String> + 'a;

struct Failure {
    error: OriginalXboxError,
    retry: Option<Option<Duration>>,
}

impl Failure {
    fn permanent(error: impl Into<OriginalXboxError>) -> Self {
        Self {
            error: error.into(),
            retry: None,
        }
    }

    fn transient(error: OriginalXboxError, delay: Option<Duration>) -> Self {
        Self {
            error,
            retry: Some(delay),
        }
    }
}

/// Removes the temporary download on every exit path.
struct TempFile(PathBuf);

impl Drop for TempFile {
    fn drop(&mut self) {
        let _ = fs::remove_file(&self.0);
    }
}

/// Redirects are followed only within the original scheme, host and port.
pub(super) fn http_client(
    policy: &CachePolicy,
) -> Result<reqwest::blocking::Client, OriginalXboxError> {
    let redirects = reqwest::redirect::Policy::custom(|attempt| {
        let same_origin = attempt
            .previous()
            .first()
            .is_some_and(|original| original.origin() == attempt.url().origin());
        if same_origin && attempt.previous().len() <= MAX_REDIRECTS {
            attempt.follow()
        } else {
            attempt.stop()
        }
    });
    reqwest::blocking::Client::builder()
        .redirect(redirects)
        .timeout(policy.attempt_timeout)
        .user_agent("AuroraAssetTool-Rust/0.1")
        .build()
        .map_err(|error| OriginalXboxError::Download {
            file: "HTTP client",
            host: String::new(),
            detail: error.to_string(),
        })
}

pub(super) fn check_cancelled(cancelled: &AtomicBool) -> Result<(), OriginalXboxError> {
    if cancelled.load(Ordering::Acquire) {
        Err(OriginalXboxError::Cancelled)
    } else {
        Ok(())
    }
}

pub(super) fn read_bounded(path: &Path, max_bytes: u64) -> std::io::Result<Vec<u8>> {
    let mut bytes = Vec::new();
    File::open(path)?
        .take(max_bytes.saturating_add(1))
        .read_to_end(&mut bytes)?;
    if bytes.len() as u64 > max_bytes {
        return Err(std::io::Error::new(
            std::io::ErrorKind::InvalidData,
            format!("file exceeds the {max_bytes}-byte size limit"),
        ));
    }
    Ok(bytes)
}

/// Returns the path of a usable copy of `source`, downloading it when missing or expired.
/// An expired but valid copy is returned if the refresh fails for any reason except
/// cancellation.
pub(super) fn ensure(
    http: &reqwest::blocking::Client,
    source: &Source<'_>,
    directory: &Path,
    policy: &CachePolicy,
    cancelled: &AtomicBool,
    validate: &mut Validator<'_>,
) -> Result<PathBuf, OriginalXboxError> {
    check_cancelled(cancelled)?;
    fs::create_dir_all(directory)?;
    let path = directory.join(source.file_name);

    let mut has_stale_copy = false;
    if path.is_file() {
        let fresh = is_fresh(&path, policy.max_age);
        if is_intact(&path, policy.max_bytes) && validate(&path).is_ok() {
            if fresh {
                return Ok(path);
            }
            has_stale_copy = true;
        } else if fresh {
            fs::remove_file(&path)?;
            let _ = fs::remove_file(digest_path(&path));
        }
    }

    match download(http, source, &path, policy, cancelled, validate) {
        Ok(()) => Ok(path),
        Err(OriginalXboxError::Cancelled) => Err(OriginalXboxError::Cancelled),
        Err(_) if has_stale_copy => Ok(path),
        Err(error) => Err(error),
    }
}

/// A modification time in the future counts as expired.
fn is_fresh(path: &Path, max_age: Duration) -> bool {
    fs::metadata(path)
        .and_then(|metadata| metadata.modified())
        .ok()
        .and_then(|modified| SystemTime::now().duration_since(modified).ok())
        .is_some_and(|age| age < max_age)
}

fn digest_path(path: &Path) -> PathBuf {
    let mut name = path.as_os_str().to_owned();
    name.push(".sha256");
    PathBuf::from(name)
}

fn file_digest(path: &Path, max_bytes: u64) -> std::io::Result<String> {
    let digest = Sha256::digest(read_bounded(path, max_bytes)?);
    Ok(digest.iter().map(|byte| format!("{byte:02x}")).collect())
}

/// Detects a cached file that changed after it was validated. A missing or unreadable
/// record is ignored, because content validation still applies.
fn is_intact(path: &Path, max_bytes: u64) -> bool {
    if fs::metadata(path).map_or(true, |metadata| metadata.len() > max_bytes) {
        return false;
    }
    let Ok(recorded) = fs::read_to_string(digest_path(path)) else {
        return true;
    };
    let recorded = recorded.trim();
    if recorded.len() != 64 || !recorded.bytes().all(|byte| byte.is_ascii_hexdigit()) {
        return true;
    }
    file_digest(path, max_bytes).is_ok_and(|actual| actual.eq_ignore_ascii_case(recorded))
}

fn download(
    http: &reqwest::blocking::Client,
    source: &Source<'_>,
    path: &Path,
    policy: &CachePolicy,
    cancelled: &AtomicBool,
    validate: &mut Validator<'_>,
) -> Result<(), OriginalXboxError> {
    let mut attempt = 1;
    loop {
        check_cancelled(cancelled)?;
        let failure = match attempt_download(http, source, path, policy, cancelled, validate) {
            Ok(()) => return Ok(()),
            Err(failure) => failure,
        };
        check_cancelled(cancelled)?;
        match failure.retry {
            Some(delay) if attempt < ATTEMPTS => {
                let delay = delay.unwrap_or(policy.retry_unit * attempt);
                sleep_unless_cancelled(delay, cancelled)?;
                attempt += 1;
            }
            _ => return Err(failure.error),
        }
    }
}

fn sleep_unless_cancelled(
    delay: Duration,
    cancelled: &AtomicBool,
) -> Result<(), OriginalXboxError> {
    let deadline = Instant::now() + delay.min(MAX_RETRY_DELAY);
    loop {
        check_cancelled(cancelled)?;
        let remaining = deadline.saturating_duration_since(Instant::now());
        if remaining.is_zero() {
            return Ok(());
        }
        thread::sleep(remaining.min(Duration::from_millis(50)));
    }
}

fn retry_after(response: &reqwest::blocking::Response) -> Option<Duration> {
    let value = response
        .headers()
        .get(reqwest::header::RETRY_AFTER)?
        .to_str()
        .ok()?
        .trim();
    let delay = match value.parse::<u64>() {
        Ok(seconds) => Duration::from_secs(seconds),
        Err(_) => httpdate::parse_http_date(value)
            .ok()?
            .duration_since(SystemTime::now())
            .unwrap_or_default(),
    };
    Some(delay.min(MAX_RETRY_DELAY))
}

fn attempt_download(
    http: &reqwest::blocking::Client,
    source: &Source<'_>,
    path: &Path,
    policy: &CachePolicy,
    cancelled: &AtomicBool,
    validate: &mut Validator<'_>,
) -> Result<(), Failure> {
    let file = source.file_name;
    let host = reqwest::Url::parse(source.url)
        .ok()
        .and_then(|url| url.host_str().map(str::to_owned))
        .unwrap_or_default();
    let started = Instant::now();
    let timeout = || OriginalXboxError::Timeout {
        file,
        host: host.clone(),
    };

    let mut response = match http.get(source.url).send() {
        Ok(response) => response,
        Err(error) if error.is_timeout() => return Err(Failure::transient(timeout(), None)),
        Err(error) => {
            return Err(Failure::transient(
                OriginalXboxError::Download {
                    file,
                    host: host.clone(),
                    detail: error.without_url().to_string(),
                },
                None,
            ));
        }
    };

    let status = response.status();
    let mut final_url = response.url().clone();
    final_url.set_query(None);
    let content_type = response
        .headers()
        .get(reqwest::header::CONTENT_TYPE)
        .and_then(|value| value.to_str().ok())
        .unwrap_or("(not supplied)")
        .to_owned();
    let declared = response.content_length();
    let diagnostics = format!(
        "HTTP {status}; final URL '{final_url}'; content type '{content_type}'; content length '{}'.",
        declared.map_or_else(|| "(not supplied)".to_owned(), |length| length.to_string())
    );

    if !status.is_success() {
        let delay = retry_after(&response);
        let error = OriginalXboxError::Download {
            file,
            host: host.clone(),
            detail: diagnostics,
        };
        return Err(
            if matches!(status.as_u16(), 408 | 425 | 429) || status.is_server_error() {
                Failure::transient(error, delay)
            } else {
                Failure::permanent(error)
            },
        );
    }

    let too_large = || OriginalXboxError::TooLarge {
        file,
        host: host.clone(),
        limit: policy.max_bytes,
    };
    if declared.is_some_and(|length| length > policy.max_bytes) {
        return Err(Failure::permanent(too_large()));
    }

    let sequence = TEMP_SEQUENCE.fetch_add(1, Ordering::Relaxed);
    let temp =
        TempFile(path.with_file_name(format!("{file}.{}-{sequence}.download", std::process::id())));
    let mut output = File::create(&temp.0).map_err(Failure::permanent)?;
    let mut buffer = vec![0_u8; 64 * 1024];
    let mut received = 0_u64;
    let mut hasher = Sha256::new();
    loop {
        check_cancelled(cancelled).map_err(Failure::permanent)?;
        // The client timeout limits each read, so the whole body needs its own deadline.
        if started.elapsed() > policy.attempt_timeout {
            return Err(Failure::transient(timeout(), None));
        }
        let read = match response.read(&mut buffer) {
            Ok(0) => break,
            Ok(read) => read,
            Err(error) => {
                return Err(Failure::transient(
                    OriginalXboxError::Download {
                        file,
                        host: host.clone(),
                        detail: format!("{diagnostics} The response body failed: {error}"),
                    },
                    None,
                ));
            }
        };
        received += read as u64;
        if received > policy.max_bytes {
            return Err(Failure::permanent(too_large()));
        }
        output
            .write_all(&buffer[..read])
            .map_err(Failure::permanent)?;
        hasher.update(&buffer[..read]);
    }
    if declared.is_some_and(|length| length != received) {
        return Err(Failure::transient(
            OriginalXboxError::Download {
                file,
                host: host.clone(),
                detail: format!("{diagnostics} Only {received} bytes arrived."),
            },
            None,
        ));
    }
    output.sync_all().map_err(Failure::permanent)?;
    drop(output);

    if let Err(reason) = validate(&temp.0) {
        return Err(Failure::transient(
            OriginalXboxError::InvalidDownload {
                file,
                host: host.clone(),
                detail: format!("{reason}. {diagnostics} {}", describe_signature(&temp.0)),
            },
            Some(Duration::ZERO),
        ));
    }

    // Drop the old record first: a crash between these steps must not leave a record that
    // rejects a good file.
    let _ = fs::remove_file(digest_path(path));
    fs::rename(&temp.0, path).map_err(Failure::permanent)?;
    let digest: String = hasher
        .finalize()
        .iter()
        .map(|byte| format!("{byte:02x}"))
        .collect();
    let _ = fs::write(digest_path(path), digest);
    Ok(())
}

fn describe_signature(path: &Path) -> String {
    let mut header = Vec::new();
    if let Ok(file) = File::open(path) {
        let _ = file.take(16).read_to_end(&mut header);
    }
    let hex: String = header.iter().map(|byte| format!("{byte:02X}")).collect();
    let kind = if header.starts_with(b"SQLite format 3\0") {
        "SQLite database header"
    } else {
        "non-SQLite/unknown header"
    };
    format!(
        "File signature: {kind}; first {} bytes (hex): {hex}.",
        header.len()
    )
}
