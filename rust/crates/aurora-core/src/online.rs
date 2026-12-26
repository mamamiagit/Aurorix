use crate::{AssetError, Result};
use reqwest::blocking::Client;
use serde_json::Value;
#[cfg(test)]
use std::io::Read;
use std::time::Duration;

const MAX_METADATA_RESPONSE_BYTES: usize = 4 * 1024 * 1024;
const MAX_TOKEN_RESPONSE_BYTES: usize = 64 * 1024;
const MAX_ARTWORK_RESPONSE_BYTES: usize = 32 * 1024 * 1024;

#[cfg(test)]
fn read_limited<R: Read>(reader: R, max_bytes: usize) -> Result<Vec<u8>> {
    let mut bytes = Vec::with_capacity(max_bytes.min(64 * 1024));
    reader
        .take(max_bytes as u64 + 1)
        .read_to_end(&mut bytes)
        .map_err(|error| AssetError::Online(error.to_string()))?;
    if bytes.len() > max_bytes {
        return Err(AssetError::Online(format!(
            "response exceeded the {max_bytes}-byte size limit"
        )));
    }
    Ok(bytes)
}

fn response_bytes(response: reqwest::blocking::Response, max_bytes: usize) -> Result<Vec<u8>> {
    crate::http_policy::read_response_limited(response, max_bytes)
}

#[derive(Clone, Debug, Default)]
pub struct GameInfo {
    pub title_id: String,
    pub title: Option<String>,
    pub description: Option<String>,
    pub developer: Option<String>,
    pub publisher: Option<String>,
    pub release_date: Option<String>,
    pub user_rating: Option<String>,
    pub genre: Vec<String>,
    pub background_url: Option<String>,
    pub banner_url: Option<String>,
    pub boxart_url: Option<String>,
    pub icon_url: Option<String>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ArtworkKind {
    Background,
    Banner,
    Boxart,
    Icon,
}

impl ArtworkKind {
    /// Returns the asset-file slot assigned to this artwork type.
    pub fn asset_slot(self) -> usize {
        match self {
            Self::Icon => 0,
            Self::Banner => 1,
            Self::Boxart => 2,
            Self::Background => 4,
        }
    }

    fn file_name(self) -> &'static str {
        match self {
            Self::Background => "background.jpg",
            Self::Banner => "banner.png",
            Self::Boxart => "boxart.jpg",
            Self::Icon => "icon.png",
        }
    }
    fn marketplace_url(self, info: &GameInfo) -> Option<&str> {
        match self {
            Self::Background => info.background_url.as_deref(),
            Self::Banner => info.banner_url.as_deref(),
            Self::Boxart => info.boxart_url.as_deref(),
            Self::Icon => info.icon_url.as_deref(),
        }
    }
}

fn secure_marketplace_url(value: &str) -> Result<reqwest::Url> {
    let mut url = reqwest::Url::parse(value).map_err(|e| AssetError::Online(e.to_string()))?;
    let is_xbox_cdn = url
        .host_str()
        .is_some_and(|host| host.eq_ignore_ascii_case("download.xbox.com"));
    if !is_xbox_cdn || !url.username().is_empty() || url.password().is_some() {
        return Err(AssetError::Online(
            "artwork URLs must use the Xbox CDN host without user-info".into(),
        ));
    }

    match url.scheme() {
        "http" => {
            // Only the provider's documented plaintext default port is eligible for upgrade.
            if url.port().is_some_and(|port| port != 80) {
                return Err(AssetError::Online(
                    "legacy Xbox artwork URLs must not specify a custom port".into(),
                ));
            }
            url.set_scheme("https").map_err(|_| {
                AssetError::Online("could not upgrade Xbox artwork URL to HTTPS".into())
            })?;
            url.set_port(None).map_err(|_| {
                AssetError::Online("could not remove the HTTP port from Xbox artwork URL".into())
            })?;
        }
        "https" => {
            if url.port().is_some_and(|port| port != 443) {
                return Err(AssetError::Online(
                    "Xbox artwork URLs must use the default HTTPS port".into(),
                ));
            }
        }
        _ => {
            return Err(AssetError::Online(
                "artwork URLs must use HTTPS and the Xbox CDN host".into(),
            ));
        }
    }

    Ok(url)
}

pub struct X360DbClient {
    http: Client,
    base_urls: [String; 2],
    // Marketplace URLs originate in external metadata. This client never follows redirects,
    // preventing a trusted Xbox CDN URL from redirecting requests to arbitrary hosts.
    marketplace_http: Client,
}

impl Default for X360DbClient {
    fn default() -> Self {
        Self::new().expect("valid HTTP client defaults")
    }
}

impl X360DbClient {
    pub fn new() -> Result<Self> {
        Self::with_bases(
            "https://xenia-manager.github.io/x360db".into(),
            "https://raw.githubusercontent.com/xenia-manager/x360db/main".into(),
            Duration::from_secs(15),
        )
    }

    fn with_bases(primary: String, fallback: String, timeout: Duration) -> Result<Self> {
        let http = crate::http_policy::build_client(
            timeout.min(Duration::from_secs(5)),
            timeout,
            "AuroraAssetTool-Rust/0.1",
        )?;
        let marketplace_http = crate::http_policy::build_client(
            timeout.min(Duration::from_secs(5)),
            timeout,
            "AuroraAssetTool-Rust/0.1",
        )?;
        Ok(Self {
            http,
            base_urls: [
                primary.trim_end_matches('/').into(),
                fallback.trim_end_matches('/').into(),
            ],
            marketplace_http,
        })
    }

    pub fn get_game_info(&self, title_id: &str) -> Result<Option<GameInfo>> {
        self.get_game_info_with_cancel(title_id, &crate::http_policy::CancellationFlag::new())
    }

    pub fn get_game_info_with_cancel(
        &self,
        title_id: &str,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<Option<GameInfo>> {
        cancelled.check()?;
        let id = normalize_title_id(title_id)?;
        let path = format!("titles/{id}/info.json");
        let Some(json) = self.get_json_fallback(&path, cancelled)? else {
            return Ok(None);
        };
        let title = json
            .get("title")
            .and_then(|v| v.get("full"))
            .and_then(Value::as_str)
            .map(str::to_owned);
        let description = json
            .get("description")
            .and_then(|v| v.get("full"))
            .and_then(Value::as_str)
            .map(str::to_owned);
        let genre = json
            .get("genre")
            .and_then(Value::as_array)
            .map(|values| {
                values
                    .iter()
                    .filter_map(Value::as_str)
                    .map(str::to_owned)
                    .collect()
            })
            .unwrap_or_default();
        let artwork = json.get("artwork");
        let art = |key: &str| {
            artwork
                .and_then(|v| v.get(key))
                .and_then(Value::as_str)
                .map(str::to_owned)
        };
        Ok(Some(GameInfo {
            title_id: id,
            title,
            description,
            developer: json
                .get("developer")
                .and_then(Value::as_str)
                .map(str::to_owned),
            publisher: json
                .get("publisher")
                .and_then(Value::as_str)
                .map(str::to_owned),
            release_date: json
                .get("release_date")
                .and_then(Value::as_str)
                .map(str::to_owned),
            user_rating: json
                .get("user_rating")
                .and_then(Value::as_str)
                .map(str::to_owned),
            genre,
            background_url: art("background"),
            banner_url: art("banner"),
            boxart_url: art("boxart"),
            icon_url: art("icon"),
        }))
    }

    pub fn download_artwork(&self, title_id: &str, kind: ArtworkKind) -> Result<Option<Vec<u8>>> {
        self.download_artwork_with_cancel(
            title_id,
            kind,
            &crate::http_policy::CancellationFlag::new(),
        )
    }

    pub fn download_artwork_with_cancel(
        &self,
        title_id: &str,
        kind: ArtworkKind,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<Option<Vec<u8>>> {
        cancelled.check()?;
        let id = normalize_title_id(title_id)?;
        let path = format!("titles/{id}/artwork/{}", kind.file_name());
        if let Some(bytes) = self.get_bytes_fallback(&path, cancelled)? {
            return Ok(Some(bytes));
        }
        let Some(info) = self.get_game_info_with_cancel(&id, cancelled)? else {
            return Ok(None);
        };
        let Some(url) = kind.marketplace_url(&info) else {
            return Ok(None);
        };
        let parsed = secure_marketplace_url(url)?;
        let response = crate::http_policy::send_get_with_retry(
            &self.marketplace_http,
            &parsed,
            crate::http_policy::RetryPolicy::default(),
            cancelled,
        );
        match response {
            Ok(response) if response.status().is_success() => {
                response_bytes(response, MAX_ARTWORK_RESPONSE_BYTES).map(Some)
            }
            Ok(_) => Ok(None),
            Err(error) if cancelled.is_cancelled() => Err(error),
            Err(_) => Ok(None),
        }
    }

    fn get_json_fallback(
        &self,
        path: &str,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<Option<Value>> {
        for base in &self.base_urls {
            cancelled.check()?;
            let url = match reqwest::Url::parse(&format!("{base}/{path}")) {
                Ok(url) => url,
                Err(_) => continue,
            };
            let response = crate::http_policy::send_get_with_retry(
                &self.http,
                &url,
                crate::http_policy::RetryPolicy::default(),
                cancelled,
            );
            let response = match response {
                Ok(response) => response,
                Err(error) if cancelled.is_cancelled() => return Err(error),
                Err(_) => continue,
            };
            if !response.status().is_success() {
                continue;
            }
            let Ok(bytes) = response_bytes(response, MAX_METADATA_RESPONSE_BYTES) else {
                continue;
            };
            if let Ok(json) = serde_json::from_slice::<Value>(&bytes) {
                if is_valid_x360db_metadata(&json) {
                    return Ok(Some(json));
                }
            }
        }
        Ok(None)
    }

    fn get_bytes_fallback(
        &self,
        path: &str,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<Option<Vec<u8>>> {
        for base in &self.base_urls {
            cancelled.check()?;
            let url = match reqwest::Url::parse(&format!("{base}/{path}")) {
                Ok(url) => url,
                Err(_) => continue,
            };
            let response = crate::http_policy::send_get_with_retry(
                &self.http,
                &url,
                crate::http_policy::RetryPolicy::default(),
                cancelled,
            );
            match response {
                Ok(response) if response.status().is_success() => {
                    if let Ok(bytes) = response_bytes(response, MAX_ARTWORK_RESPONSE_BYTES) {
                        return Ok(Some(bytes));
                    }
                }
                Ok(_) => {}
                Err(error) if cancelled.is_cancelled() => return Err(error),
                Err(_) => {}
            }
        }
        Ok(None)
    }
}

fn is_valid_x360db_metadata(json: &Value) -> bool {
    if !json.is_object() {
        return false;
    }

    let valid_nested_text = |key: &str| {
        json.get(key).is_none_or(|value| {
            value.is_null()
                || (value.is_object()
                    && value
                        .get("full")
                        .is_none_or(|full| full.is_null() || full.is_string()))
        })
    };
    let valid_text = |key: &str| {
        json.get(key)
            .is_none_or(|value| value.is_null() || value.is_string())
    };

    valid_nested_text("title")
        && valid_nested_text("description")
        && valid_text("developer")
        && valid_text("publisher")
        && valid_text("release_date")
        && valid_text("user_rating")
        && json.get("genre").is_none_or(|value| {
            value.is_null()
                || value
                    .as_array()
                    .is_some_and(|items| items.iter().all(Value::is_string))
        })
        && json.get("artwork").is_none_or(|value| {
            value.is_null()
                || (value.is_object()
                    && ["background", "banner", "boxart", "icon"]
                        .iter()
                        .all(|key| {
                            value
                                .get(key)
                                .is_none_or(|url| url.is_null() || url.is_string())
                        }))
        })
}

pub(crate) fn normalize_title_id(value: &str) -> Result<String> {
    let trimmed = value.trim();
    let without_prefix = trimmed
        .strip_prefix("0x")
        .or_else(|| trimmed.strip_prefix("0X"))
        .unwrap_or(trimmed);
    let id = without_prefix.to_ascii_uppercase();
    if id.len() != 8 || !id.bytes().all(|b| b.is_ascii_hexdigit()) {
        return Err(AssetError::Online(
            "Title ID must contain exactly eight hexadecimal characters".into(),
        ));
    }
    Ok(id)
}

#[cfg(test)]
fn exact_title_name(items: &[Value], title_id: &str) -> Option<String> {
    items
        .iter()
        .find(|item| {
            item.get("TitleID")
                .and_then(Value::as_str)
                .is_some_and(|value| value.eq_ignore_ascii_case(title_id))
        })
        .and_then(|item| item.get("Name").and_then(Value::as_str))
        .map(str::to_owned)
}

/// XboxUnity's public artwork endpoints. The community service and archive are optional.
const XBOXUNITY_RESOURCES_BASE: &str = "https://xboxunity.net/Resources/Lib/";
const XBOXUNITY_ARCHIVE_BASE: &str =
    "https://archive.org/download/xboxunity-covers-fulldump_202311/xboxunity-covers-fulldump/";
const XBOXUNITY_MAX_COVERS: usize = 100;
const XBOXUNITY_MAX_ARCHIVE_VARIANTS: usize = 100;
const XBOXUNITY_MAX_REDIRECTS: usize = 5;

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct CoverInfo {
    pub cover_id: String,
    pub rating: i32,
    pub official: bool,
    pub username: String,
    pub file_size_kb: i32,
    pub uploaded_date: String,
    pub is_archive: bool,
    pub image_url: Option<String>,
}

impl CoverInfo {
    fn xboxunity(cover_id: String, value: &Value) -> Self {
        Self {
            cover_id,
            rating: json_integer(value, "Rating"),
            official: json_truthy(value, "Official"),
            username: json_scalar(value, "Username").unwrap_or_default(),
            file_size_kb: json_integer(value, "FileSize"),
            uploaded_date: json_scalar(value, "UploadedDate").unwrap_or_default(),
            is_archive: false,
            image_url: None,
        }
    }

    fn archive(cover_id: String, image_url: String) -> Self {
        Self {
            cover_id,
            rating: 0,
            official: false,
            username: "Internet Archive".into(),
            file_size_kb: 0,
            uploaded_date: String::new(),
            is_archive: true,
            image_url: Some(image_url),
        }
    }
}

fn json_scalar(value: &Value, key: &str) -> Option<String> {
    value.get(key).and_then(|field| match field {
        Value::String(text) => Some(text.clone()),
        Value::Number(number) => Some(number.to_string()),
        _ => None,
    })
}

fn json_integer(value: &Value, key: &str) -> i32 {
    value
        .get(key)
        .and_then(|field| match field {
            Value::Number(number) => number.as_i64().and_then(|value| i32::try_from(value).ok()),
            Value::String(text) => text.parse::<i32>().ok(),
            _ => None,
        })
        .unwrap_or_default()
}

fn json_truthy(value: &Value, key: &str) -> bool {
    value.get(key).is_some_and(|field| match field {
        Value::Bool(value) => *value,
        Value::Number(number) => number.as_i64().is_some_and(|value| value != 0),
        Value::String(value) => matches!(value.as_str(), "1" | "true" | "True"),
        _ => false,
    })
}

fn valid_cover_id(value: &str) -> bool {
    !value.is_empty()
        && value.len() <= 20
        && value.bytes().all(|byte| byte.is_ascii_digit())
        && value.parse::<u64>().is_ok_and(|number| number > 0)
}

fn normalize_xboxunity_title_id(value: &str) -> Result<String> {
    if value.len() != 8 || !value.bytes().all(|byte| byte.is_ascii_hexdigit()) {
        return Err(AssetError::Online(
            "Title ID must contain exactly eight hexadecimal characters".into(),
        ));
    }
    Ok(value.to_ascii_uppercase())
}

/// Parses the simple directory anchors emitted by the Internet Archive listing.
/// A folder is accepted only when its href and visible label are the same positive decimal ID.
fn parse_archive_cover_ids(html: &str) -> Vec<String> {
    let lower = html.to_ascii_lowercase();
    let mut results = Vec::new();
    let mut offset = 0;
    while let Some(relative_start) = lower[offset..].find("href=\"") {
        let start = offset + relative_start + "href=\"".len();
        let Some(href_end) = html[start..].find('"') else {
            break;
        };
        let href = &html[start..start + href_end];
        let after_href = start + href_end + 1;
        let Some(open_end) = html[after_href..].find('>') else {
            break;
        };
        let label_start = after_href + open_end + 1;
        let Some(label_end) = lower[label_start..].find("</a>") else {
            break;
        };
        let label = &html[label_start..label_start + label_end];
        let id = href.strip_suffix('/');
        let visible = label.strip_suffix('/');
        if let (Some(id), Some(visible)) = (id, visible) {
            if id == visible && valid_cover_id(id) && !results.iter().any(|existing| existing == id)
            {
                results.push(id.to_owned());
                if results.len() >= XBOXUNITY_MAX_ARCHIVE_VARIANTS {
                    break;
                }
            }
        }
        offset = label_start + label_end + "</a>".len();
    }
    results
}

fn normalize_redirect_location(value: &str) -> String {
    let value = value.trim();
    if value
        .get(..6)
        .is_some_and(|prefix| prefix.eq_ignore_ascii_case("http:/"))
        && !value
            .get(..7)
            .is_some_and(|prefix| prefix.eq_ignore_ascii_case("http://"))
    {
        return format!("http://{}", value[6..].trim_start_matches('/'));
    }
    if value
        .get(..7)
        .is_some_and(|prefix| prefix.eq_ignore_ascii_case("https:/"))
        && !value
            .get(..8)
            .is_some_and(|prefix| prefix.eq_ignore_ascii_case("https://"))
    {
        return format!("https://{}", value[7..].trim_start_matches('/'));
    }
    value.to_owned()
}

fn trusted_redirect_root(initial_host: &str, archive: bool) -> String {
    if archive
        && (initial_host.eq_ignore_ascii_case("archive.org")
            || initial_host.to_ascii_lowercase().ends_with(".archive.org"))
    {
        "archive.org".into()
    } else {
        initial_host.to_ascii_lowercase()
    }
}

fn is_loopback_host(host: &str) -> bool {
    host.eq_ignore_ascii_case("localhost")
        || host
            .parse::<std::net::IpAddr>()
            .is_ok_and(|address| address.is_loopback())
}

fn is_allowed_provider_redirect(target: &reqwest::Url, initial: &reqwest::Url) -> bool {
    let Some(target_host) = target.host_str() else {
        return false;
    };
    let Some(initial_host) = initial.host_str() else {
        return false;
    };
    if !matches!(target.scheme(), "http" | "https")
        || !target.username().is_empty()
        || target.password().is_some()
    {
        return false;
    }
    let ports_match = target.port() == initial.port()
        && (target.port().is_none()
            || (target_host.eq_ignore_ascii_case(initial_host) && is_loopback_host(target_host)));
    if !ports_match {
        return false;
    }
    let initial_is_archive = initial_host.eq_ignore_ascii_case("archive.org")
        || initial_host.to_ascii_lowercase().ends_with(".archive.org");
    let root = trusted_redirect_root(initial_host, initial_is_archive);
    target_host.eq_ignore_ascii_case(&root)
        || target_host
            .to_ascii_lowercase()
            .ends_with(&format!(".{root}"))
}

pub struct XboxUnityClient {
    http: Client,
    base_url: reqwest::Url,
    archive_base_url: reqwest::Url,
}

impl XboxUnityClient {
    pub fn new() -> Result<Self> {
        Self::with_bases(
            XBOXUNITY_RESOURCES_BASE.into(),
            XBOXUNITY_ARCHIVE_BASE.into(),
            Duration::from_secs(60),
        )
    }

    fn with_bases(base_url: String, archive_base_url: String, timeout: Duration) -> Result<Self> {
        let base_url = reqwest::Url::parse(&base_url)
            .map_err(|error| AssetError::Online(format!("invalid XboxUnity base URL: {error}")))?;
        let archive_base_url = reqwest::Url::parse(&archive_base_url).map_err(|error| {
            AssetError::Online(format!("invalid XboxUnity archive URL: {error}"))
        })?;
        for url in [&base_url, &archive_base_url] {
            if !matches!(url.scheme(), "http" | "https")
                || url.host_str().is_none()
                || !url.username().is_empty()
                || url.password().is_some()
                || (url.port().is_some() && !url.host_str().is_some_and(is_loopback_host))
            {
                return Err(AssetError::Online(
                    "provider base URLs must be absolute HTTP(S) URLs without credentials or non-loopback custom ports"
                        .into(),
                ));
            }
        }
        let http = crate::http_policy::build_client(
            timeout.min(Duration::from_secs(5)),
            timeout,
            "AuroraAssetTool/1.0",
        )?;
        Ok(Self {
            http,
            base_url,
            archive_base_url,
        })
    }

    fn send_get_following_redirects_with_cancel(
        &self,
        initial: reqwest::Url,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<reqwest::blocking::Response> {
        let mut current = initial.clone();
        for redirects in 0..=XBOXUNITY_MAX_REDIRECTS {
            cancelled.check()?;
            let response = crate::http_policy::send_get_with_retry(
                &self.http,
                &current,
                crate::http_policy::RetryPolicy::default(),
                cancelled,
            )?;
            cancelled.check()?;
            if !matches!(response.status().as_u16(), 301 | 302 | 303 | 307 | 308) {
                return Ok(response);
            }
            if redirects == XBOXUNITY_MAX_REDIRECTS {
                return Err(AssetError::Online(format!(
                    "XboxUnity exceeded {XBOXUNITY_MAX_REDIRECTS} redirects while loading {initial}"
                )));
            }
            let location = response
                .headers()
                .get(reqwest::header::LOCATION)
                .and_then(|value| value.to_str().ok())
                .ok_or_else(|| {
                    AssetError::Online(format!(
                        "XboxUnity returned a redirect without a valid Location header for {current}"
                    ))
                })?;
            let normalized = normalize_redirect_location(location);
            let next = current.join(&normalized).map_err(|error| {
                AssetError::Online(format!(
                    "XboxUnity returned invalid redirect URL '{location}' for {current}: {error}"
                ))
            })?;
            if !is_allowed_provider_redirect(&next, &initial) {
                return Err(AssetError::Online(format!(
                    "XboxUnity redirected to unsupported URL '{next}'. The target must remain on the originating provider host or trusted subdomain."
                )));
            }
            current = next;
        }
        Err(AssetError::Online("XboxUnity redirect loop".into()))
    }

    fn download_bytes_with_cancel(
        &self,
        url: reqwest::Url,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<Vec<u8>> {
        let response = self.send_get_following_redirects_with_cancel(url.clone(), cancelled)?;
        if !response.status().is_success() {
            return Err(AssetError::Online(format!(
                "XboxUnity download returned {} for {url}",
                response.status()
            )));
        }
        let media_type = response
            .headers()
            .get(reqwest::header::CONTENT_TYPE)
            .and_then(|value| value.to_str().ok())
            .unwrap_or_default()
            .split(';')
            .next()
            .unwrap_or_default()
            .trim()
            .to_ascii_lowercase();
        if media_type == "text/html"
            || media_type == "application/json"
            || media_type.ends_with("+json")
        {
            return Err(AssetError::Online(format!(
                "XboxUnity returned {media_type} instead of image data for {url}"
            )));
        }
        let bytes = response_bytes(response, MAX_ARTWORK_RESPONSE_BYTES)?;
        if bytes.is_empty() {
            return Err(AssetError::Online(format!(
                "XboxUnity returned an empty image response for {url}"
            )));
        }
        cancelled.check()?;
        Ok(bytes)
    }

    fn download_cover_url_with_cancel(
        &self,
        cover: &CoverInfo,
        size: &str,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<Vec<u8>> {
        cancelled.check()?;
        if !matches!(size, "small" | "medium" | "large") {
            return Err(AssetError::Online(
                "cover size must be small, medium, or large".into(),
            ));
        }
        if let Some(image_url) = &cover.image_url {
            let url = reqwest::Url::parse(image_url).map_err(|error| {
                AssetError::Online(format!("invalid archive cover URL: {error}"))
            })?;
            if !is_allowed_provider_redirect(&url, &self.archive_base_url) {
                return Err(AssetError::Online(
                    "archive cover URL must use the configured Internet Archive host".into(),
                ));
            }
            return self.download_bytes_with_cancel(url, cancelled);
        }
        if !valid_cover_id(&cover.cover_id) {
            return Err(AssetError::Online(
                "XboxUnity cover ID must be a positive decimal number".into(),
            ));
        }
        let mut url = self
            .base_url
            .join("Cover.php")
            .map_err(|error| AssetError::Online(format!("invalid XboxUnity cover URL: {error}")))?;
        url.query_pairs_mut()
            .append_pair("size", size)
            .append_pair("cid", &cover.cover_id);
        self.download_bytes_with_cancel(url, cancelled)
    }

    /// Lists up to one hundred XboxUnity covers for an eight-character hexadecimal Title ID.
    pub fn get_covers(&self, title_id: &str) -> Result<Vec<CoverInfo>> {
        self.get_covers_with_cancel(title_id, &crate::http_policy::CancellationFlag::new())
    }

    pub fn get_covers_with_cancel(
        &self,
        title_id: &str,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<Vec<CoverInfo>> {
        cancelled.check()?;
        let id = normalize_xboxunity_title_id(title_id)?;
        let mut url = self.base_url.join("CoverInfo.php").map_err(|error| {
            AssetError::Online(format!("invalid XboxUnity cover search URL: {error}"))
        })?;
        url.query_pairs_mut().append_pair("titleid", &id);
        let response = self.send_get_following_redirects_with_cancel(url, cancelled)?;
        if !response.status().is_success() {
            return Err(AssetError::Online(format!(
                "XboxUnity cover search returned {}",
                response.status()
            )));
        }
        let bytes = response_bytes(response, MAX_METADATA_RESPONSE_BYTES)?;
        cancelled.check()?;
        let json: Value = serde_json::from_slice(&bytes).map_err(|error| {
            AssetError::Online(format!("invalid XboxUnity cover JSON: {error}"))
        })?;
        let Some(covers) = json.get("Covers").and_then(Value::as_array) else {
            return Ok(Vec::new());
        };
        let mut results = Vec::new();
        for value in covers {
            cancelled.check()?;
            if results.len() >= XBOXUNITY_MAX_COVERS {
                break;
            }
            let Some(cover_id) = json_scalar(value, "CoverID") else {
                continue;
            };
            if !valid_cover_id(&cover_id) {
                continue;
            }
            results.push(CoverInfo::xboxunity(cover_id, value));
        }
        Ok(results)
    }

    /// Reads the Internet Archive directory and returns matching cover variants.
    pub fn get_archive_covers(&self, title_id: &str) -> Result<Vec<CoverInfo>> {
        self.get_archive_covers_with_cancel(title_id, &crate::http_policy::CancellationFlag::new())
    }

    pub fn get_archive_covers_with_cancel(
        &self,
        title_id: &str,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<Vec<CoverInfo>> {
        cancelled.check()?;
        let id = normalize_xboxunity_title_id(title_id)?;
        let url = self
            .archive_base_url
            .join(&format!("{id}/"))
            .map_err(|error| {
                AssetError::Online(format!("invalid XboxUnity archive URL: {error}"))
            })?;
        let response = self.send_get_following_redirects_with_cancel(url, cancelled)?;
        if response.status() == reqwest::StatusCode::NOT_FOUND {
            return Ok(Vec::new());
        }
        if !response.status().is_success() {
            return Err(AssetError::Online(format!(
                "Internet Archive cover listing returned {}",
                response.status()
            )));
        }
        let bytes = response_bytes(response, MAX_METADATA_RESPONSE_BYTES)?;
        cancelled.check()?;
        let html = String::from_utf8_lossy(&bytes);
        let mut covers = Vec::new();
        for cover_id in parse_archive_cover_ids(&html) {
            cancelled.check()?;
            let image_url = self
                .archive_base_url
                .join(&format!("{id}/{cover_id}/boxart.png"))
                .map_err(|error| AssetError::Online(error.to_string()))?
                .to_string();
            covers.push(CoverInfo::archive(cover_id, image_url));
        }
        Ok(covers)
    }

    /// Downloads a selected XboxUnity or Internet Archive cover image.
    pub fn download_cover(&self, cover: &CoverInfo, size: &str) -> Result<Vec<u8>> {
        self.download_cover_with_cancel(cover, size, &crate::http_policy::CancellationFlag::new())
    }

    pub fn download_cover_with_cancel(
        &self,
        cover: &CoverInfo,
        size: &str,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<Vec<u8>> {
        self.download_cover_url_with_cancel(cover, size, cancelled)
    }

    /// Downloads an XboxUnity cover by its decimal cover ID.
    pub fn download_cover_by_id(&self, cover_id: &str, size: &str) -> Result<Vec<u8>> {
        self.download_cover_by_id_with_cancel(
            cover_id,
            size,
            &crate::http_policy::CancellationFlag::new(),
        )
    }

    pub fn download_cover_by_id_with_cancel(
        &self,
        cover_id: &str,
        size: &str,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<Vec<u8>> {
        let cover = CoverInfo {
            cover_id: cover_id.into(),
            rating: 0,
            official: false,
            username: String::new(),
            file_size_kb: 0,
            uploaded_date: String::new(),
            is_archive: false,
            image_url: None,
        };
        self.download_cover_url_with_cancel(&cover, size, cancelled)
    }

    /// Downloads the public 64x64 PNG icon for a Title ID.
    pub fn download_icon(&self, title_id: &str) -> Result<Option<Vec<u8>>> {
        self.download_icon_with_cancel(title_id, &crate::http_policy::CancellationFlag::new())
    }

    pub fn download_icon_with_cancel(
        &self,
        title_id: &str,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<Option<Vec<u8>>> {
        cancelled.check()?;
        let id = normalize_xboxunity_title_id(title_id)?;
        let mut url = self
            .base_url
            .join("Icon.php")
            .map_err(|error| AssetError::Online(format!("invalid XboxUnity icon URL: {error}")))?;
        url.query_pairs_mut().append_pair("tid", &id);
        match self.download_bytes_with_cancel(url, cancelled) {
            Ok(bytes) => Ok(Some(bytes)),
            Err(AssetError::Online(message)) if message.contains("returned 404") => Ok(None),
            Err(error) => Err(error),
        }
    }

    /// Resolves the display name for a Title ID, preferring an exact ID match.
    pub fn lookup_title_name(&self, title_id: &str) -> Result<Option<String>> {
        self.lookup_title_name_with_cancel(title_id, &crate::http_policy::CancellationFlag::new())
    }

    pub fn lookup_title_name_with_cancel(
        &self,
        title_id: &str,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<Option<String>> {
        cancelled.check()?;
        let id = normalize_xboxunity_title_id(title_id)?;
        let mut url = self
            .base_url
            .join("TitleList.php")
            .map_err(|error| AssetError::Online(format!("invalid XboxUnity title URL: {error}")))?;
        url.query_pairs_mut()
            .append_pair("page", "0")
            .append_pair("count", "5")
            .append_pair("search", &id)
            .append_pair("sort", "0")
            .append_pair("direction", "0")
            .append_pair("category", "0")
            .append_pair("filter", "0");
        let response = self.send_get_following_redirects_with_cancel(url, cancelled)?;
        if !response.status().is_success() {
            return Err(AssetError::Online(format!(
                "XboxUnity title lookup returned {}",
                response.status()
            )));
        }
        let bytes = response_bytes(response, MAX_METADATA_RESPONSE_BYTES)?;
        let json: Value = serde_json::from_slice(&bytes)
            .map_err(|error| AssetError::Online(format!("invalid XboxUnity JSON: {error}")))?;
        let Some(items) = json.get("Items").and_then(Value::as_array) else {
            return Ok(None);
        };
        cancelled.check()?;
        Ok(items
            .iter()
            .find(|item| {
                json_scalar(item, "TitleID").is_some_and(|value| value.eq_ignore_ascii_case(&id))
            })
            .and_then(|item| json_scalar(item, "Name")))
    }

    fn probe_cover_image_with_cancel(
        &self,
        cover: &CoverInfo,
        size: &str,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<()> {
        let bytes = self.download_cover_with_cancel(cover, size, cancelled)?;
        cancelled.check()?;
        crate::image_input::decode_image_bytes(&bytes)
            .map(|_| ())
            .map_err(|error| {
                AssetError::Online(format!("XboxUnity cover was not a valid image: {error}"))
            })
    }

    /// Prefers a working XboxUnity cover. Uses the public archive dump when the provider or its
    /// image CDN fails, and moves the first verified archive image to the front of the results.
    pub fn get_covers_with_fallback(&self, title_id: &str) -> Result<(Vec<CoverInfo>, bool)> {
        self.get_covers_with_fallback_with_cancel(
            title_id,
            &crate::http_policy::CancellationFlag::new(),
        )
    }

    pub fn get_covers_with_fallback_with_cancel(
        &self,
        title_id: &str,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<(Vec<CoverInfo>, bool)> {
        cancelled.check()?;
        let id = normalize_xboxunity_title_id(title_id)?;
        let mut xbox_covers = Vec::new();
        let mut xbox_error = None;
        match self.get_covers_with_cancel(&id, cancelled) {
            Ok(covers) => {
                xbox_covers = covers;
                if let Some(first) = xbox_covers.first() {
                    match self.probe_cover_image_with_cancel(first, "small", cancelled) {
                        Ok(()) => return Ok((xbox_covers, false)),
                        Err(error) => xbox_error = Some(error),
                    }
                }
            }
            Err(error) => xbox_error = Some(error),
        }

        cancelled.check()?;
        let mut archive_covers = match self.get_archive_covers_with_cancel(&id, cancelled) {
            Ok(covers) => covers,
            Err(archive_error) => {
                if let Some(xbox_error) = xbox_error {
                    return Err(AssetError::Online(format!(
                        "XboxUnity images failed and the Internet Archive backup could not be searched for Title ID {id}: {xbox_error}; {archive_error}"
                    )));
                }
                return Err(archive_error);
            }
        };
        if archive_covers.is_empty() {
            if let Some(xbox_error) = xbox_error {
                return Err(AssetError::Online(format!(
                    "XboxUnity images are unavailable and the Internet Archive has no cover backup for Title ID {id}: {xbox_error}"
                )));
            }
            return Ok((xbox_covers, false));
        }

        let mut last_archive_error = None;
        for index in 0..archive_covers.len() {
            cancelled.check()?;
            match self.probe_cover_image_with_cancel(&archive_covers[index], "large", cancelled) {
                Ok(()) => {
                    if index > 0 {
                        let working = archive_covers.remove(index);
                        archive_covers.insert(0, working);
                    }
                    return Ok((archive_covers, true));
                }
                Err(error) => last_archive_error = Some(error),
            }
        }
        Err(AssetError::Online(format!(
            "XboxUnity images are unavailable and none of the Internet Archive images could be downloaded for Title ID {id}: {}",
            last_archive_error
                .or(xbox_error)
                .map_or_else(|| "no working cover image was found".into(), |error| error.to_string())
        )))
    }
}

/// IGDB screenshot search. Requires a Twitch application Client ID and Client Secret.
fn build_twitch_token_request(
    client: &Client,
    token_url: &reqwest::Url,
    client_id: &str,
    client_secret: &str,
) -> Result<reqwest::blocking::Request> {
    client
        .post(token_url.clone())
        .form(&[
            ("client_id", client_id),
            ("client_secret", client_secret),
            ("grant_type", "client_credentials"),
        ])
        .build()
        .map_err(|e| AssetError::Online(format!("Twitch token request failed: {e}")))
}

fn parse_igdb_endpoint(value: &str, label: &str) -> Result<reqwest::Url> {
    let url = reqwest::Url::parse(value)
        .map_err(|error| AssetError::Online(format!("invalid IGDB {label} URL: {error}")))?;
    let Some(host) = url.host_str() else {
        return Err(AssetError::Online(format!("IGDB {label} URL has no host")));
    };
    if !matches!(url.scheme(), "http" | "https")
        || !url.username().is_empty()
        || url.password().is_some()
        || (url.port().is_some() && !is_loopback_host(host))
    {
        return Err(AssetError::Online(format!(
            "IGDB {label} URL must be HTTP(S), contain no credentials, and use only the default port outside loopback tests"
        )));
    }
    Ok(url)
}

fn normalize_igdb_search_name(game_name: &str) -> String {
    let without_controls = game_name
        .chars()
        .map(|character| {
            if character.is_control() {
                ' '
            } else {
                character
            }
        })
        .collect::<String>();
    without_controls
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ")
}

fn valid_igdb_image_component(value: &str) -> bool {
    !value.is_empty()
        && value
            .bytes()
            .all(|byte| byte.is_ascii_alphanumeric() || byte == b'_' || byte == b'-')
}

fn build_igdb_search_query(game_name: &str, max_results: usize) -> Result<String> {
    let normalized = normalize_igdb_search_name(game_name);
    if normalized.is_empty() {
        return Err(AssetError::Online("IGDB game name cannot be empty".into()));
    }
    if !(1..=500).contains(&max_results) {
        return Err(AssetError::Online(
            "IGDB screenshot result limits must be between 1 and 500".into(),
        ));
    }
    let escaped = normalized.replace('\\', "\\\\").replace('"', "\\\"");
    Ok(format!(
        "search \"{escaped}\"; fields name, screenshots.image_id; where platforms = (12); limit {max_results};"
    ))
}

pub struct IgdbClient {
    http: Client,
    client_id: String,
    client_secret: String,
    token_url: reqwest::Url,
    games_url: reqwest::Url,
    image_base_url: reqwest::Url,
    token: Option<(String, std::time::Instant)>,
}

impl IgdbClient {
    pub fn new(client_id: impl Into<String>, client_secret: impl Into<String>) -> Result<Self> {
        Self::with_endpoints(
            client_id.into(),
            client_secret.into(),
            "https://id.twitch.tv/oauth2/token".into(),
            "https://api.igdb.com/v4/games".into(),
            "https://images.igdb.com/igdb/image/upload/".into(),
            Duration::from_secs(20),
        )
    }

    fn with_endpoints(
        client_id: String,
        client_secret: String,
        token_url: String,
        games_url: String,
        image_base_url: String,
        timeout: Duration,
    ) -> Result<Self> {
        if client_id.trim().is_empty() || client_secret.trim().is_empty() {
            return Err(AssetError::Online(
                "IGDB requires a Twitch Client ID and Client Secret".into(),
            ));
        }
        let token_url = parse_igdb_endpoint(&token_url, "token")?;
        let games_url = parse_igdb_endpoint(&games_url, "games")?;
        let mut image_base_url = parse_igdb_endpoint(&image_base_url, "image")?;
        if !image_base_url.path().ends_with('/') {
            image_base_url.set_path(&format!("{}/", image_base_url.path()));
        }
        let http = crate::http_policy::build_client(
            Duration::from_secs(5),
            timeout,
            "AuroraAssetTool-Rust/0.1",
        )?;
        Ok(Self {
            http,
            client_id,
            client_secret,
            token_url,
            games_url,
            image_base_url,
            token: None,
        })
    }

    fn access_token(&mut self, cancelled: &crate::http_policy::CancellationFlag) -> Result<String> {
        cancelled.check()?;
        if let Some((token, expires)) = &self.token {
            if std::time::Instant::now() < *expires {
                return Ok(token.clone());
            }
        }
        let request = build_twitch_token_request(
            &self.http,
            &self.token_url,
            &self.client_id,
            &self.client_secret,
        )?;
        let response = self
            .http
            .execute(request)
            .map_err(|error| AssetError::Online(format!("Twitch token request failed: {error}")))?;
        cancelled.check()?;
        if !response.status().is_success() {
            return Err(AssetError::Online(format!(
                "Twitch token request returned {}",
                response.status()
            )));
        }
        let bytes = response_bytes(response, MAX_TOKEN_RESPONSE_BYTES)?;
        let json: Value = serde_json::from_slice(&bytes).map_err(|error| {
            AssetError::Online(format!("invalid Twitch token response: {error}"))
        })?;
        let token = json
            .get("access_token")
            .and_then(Value::as_str)
            .ok_or_else(|| {
                AssetError::Online("Twitch token response did not contain access_token".into())
            })?
            .to_owned();
        let expires_in = json
            .get("expires_in")
            .and_then(Value::as_u64)
            .unwrap_or(3600);
        let safe_lifetime = expires_in.saturating_sub(60).max(1);
        self.token = Some((
            token.clone(),
            std::time::Instant::now() + Duration::from_secs(safe_lifetime),
        ));
        Ok(token)
    }

    /// Returns IGDB screenshot image IDs for Xbox 360 releases (platform ID 12).
    pub fn search_screenshots(
        &mut self,
        game_name: &str,
        max_results: usize,
    ) -> Result<Vec<String>> {
        self.search_screenshots_with_cancel(
            game_name,
            max_results,
            &crate::http_policy::CancellationFlag::new(),
        )
    }

    pub fn search_screenshots_with_cancel(
        &mut self,
        game_name: &str,
        max_results: usize,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<Vec<String>> {
        cancelled.check()?;
        let normalized_name = normalize_igdb_search_name(game_name);
        let body = build_igdb_search_query(&normalized_name, max_results)?;
        let token = self.access_token(cancelled)?;
        cancelled.check()?;
        let response = self
            .http
            .post(self.games_url.clone())
            .header("Client-ID", &self.client_id)
            .bearer_auth(token)
            .header(reqwest::header::CONTENT_TYPE, "text/plain")
            .body(body)
            .send()
            .map_err(|error| AssetError::Online(format!("IGDB search failed: {error}")))?;
        cancelled.check()?;
        if !response.status().is_success() {
            return Err(AssetError::Online(format!(
                "IGDB search returned {}",
                response.status()
            )));
        }
        let bytes = response_bytes(response, MAX_METADATA_RESPONSE_BYTES)?;
        let json: Value = serde_json::from_slice(&bytes)
            .map_err(|error| AssetError::Online(format!("invalid IGDB response: {error}")))?;
        Ok(Self::extract_exact_game_screenshots(
            &json,
            &normalized_name,
            max_results,
        ))
    }

    fn extract_exact_game_screenshots(
        json: &Value,
        game_name: &str,
        max_results: usize,
    ) -> Vec<String> {
        let requested = game_name.trim();
        if requested.is_empty() {
            return Vec::new();
        }
        let Some(games) = json.as_array() else {
            return Vec::new();
        };
        // Use one exact Xbox 360 game record. Never combine screenshots from separate
        // editions or similarly named games returned by IGDB search.
        let Some(game) = games.iter().find(|game| {
            game.get("name")
                .and_then(Value::as_str)
                .is_some_and(|name| name.trim().eq_ignore_ascii_case(requested))
        }) else {
            return Vec::new();
        };
        game.get("screenshots")
            .and_then(Value::as_array)
            .into_iter()
            .flatten()
            .filter_map(|shot| {
                shot.get("image_id")
                    .and_then(Value::as_str)
                    .filter(|image_id| valid_igdb_image_component(image_id))
                    .map(str::to_owned)
            })
            .take(max_results)
            .collect()
    }

    pub fn download_screenshot(&self, image_id: &str) -> Result<Vec<u8>> {
        self.download_screenshot_with_size(image_id, "screenshot_huge")
    }

    /// Downloads an IGDB image using the requested IGDB size key.
    pub fn download_screenshot_with_size(&self, image_id: &str, size: &str) -> Result<Vec<u8>> {
        self.download_screenshot_with_size_and_cancel(
            image_id,
            size,
            &crate::http_policy::CancellationFlag::new(),
        )
    }

    pub fn download_screenshot_with_size_and_cancel(
        &self,
        image_id: &str,
        size: &str,
        cancelled: &crate::http_policy::CancellationFlag,
    ) -> Result<Vec<u8>> {
        cancelled.check()?;
        if !valid_igdb_image_component(image_id) {
            return Err(AssetError::Online("invalid IGDB image ID".into()));
        }
        if !valid_igdb_image_component(size) {
            return Err(AssetError::Online("invalid IGDB image size".into()));
        }
        let url = self
            .image_base_url
            .join(&format!("t_{size}/{image_id}.jpg"))
            .map_err(|error| AssetError::Online(format!("invalid IGDB image URL: {error}")))?;
        let response = crate::http_policy::send_get_with_retry(
            &self.http,
            &url,
            crate::http_policy::RetryPolicy::default(),
            cancelled,
        )?;
        cancelled.check()?;
        if !response.status().is_success() {
            return Err(AssetError::Online(format!(
                "IGDB image download returned {}",
                response.status()
            )));
        }
        let media_type = response
            .headers()
            .get(reqwest::header::CONTENT_TYPE)
            .and_then(|value| value.to_str().ok())
            .unwrap_or_default()
            .split(';')
            .next()
            .unwrap_or_default()
            .trim()
            .to_ascii_lowercase();
        if !media_type.starts_with("image/") {
            return Err(AssetError::Online(format!(
                "IGDB image download returned unexpected content type '{media_type}'"
            )));
        }
        let bytes = response_bytes(response, MAX_ARTWORK_RESPONSE_BYTES)?;
        if bytes.is_empty() {
            return Err(AssetError::Online(
                "IGDB image download returned an empty response".into(),
            ));
        }
        Ok(bytes)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{
        io::{Cursor, Read, Write},
        net::TcpListener,
        sync::{Arc, Mutex},
        thread,
    };

    fn serve_json_response(
        body: &'static str,
        delay: Option<Duration>,
    ) -> (String, thread::JoinHandle<()>) {
        let listener = TcpListener::bind("127.0.0.1:0").expect("bind local test server");
        let address = listener.local_addr().expect("local server address");
        let worker = thread::spawn(move || {
            let (mut stream, _) = listener.accept().expect("accept provider request");
            let mut request = [0_u8; 2048];
            let _ = stream.read(&mut request);
            if let Some(delay) = delay {
                thread::sleep(delay);
            }
            let response = format!(
                "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{}",
                body.len(),
                body
            );
            let _ = stream.write_all(response.as_bytes());
        });
        (format!("http://{address}"), worker)
    }

    fn serve_responses(
        responses: Vec<(u16, String, Vec<u8>)>,
    ) -> (String, Arc<Mutex<Vec<String>>>, thread::JoinHandle<()>) {
        let listener = TcpListener::bind("127.0.0.1:0").expect("bind multi-response test server");
        let address = listener.local_addr().expect("test server address");
        let requests = Arc::new(Mutex::new(Vec::new()));
        let captured = Arc::clone(&requests);
        let worker = thread::spawn(move || {
            for (status, content_type, body) in responses {
                let (mut stream, _) = listener.accept().expect("accept provider request");
                let mut request = Vec::new();
                let mut buffer = [0_u8; 1024];
                let mut expected_length = None;
                loop {
                    let count = stream.read(&mut buffer).expect("read provider request");
                    if count == 0 {
                        break;
                    }
                    request.extend_from_slice(&buffer[..count]);
                    if expected_length.is_none() {
                        if let Some(header_end) =
                            request.windows(4).position(|window| window == b"\r\n\r\n")
                        {
                            let headers = String::from_utf8_lossy(&request[..header_end]);
                            let body_length = headers
                                .lines()
                                .find_map(|line| {
                                    let (name, value) = line.split_once(':')?;
                                    name.eq_ignore_ascii_case("content-length")
                                        .then(|| value.trim().parse::<usize>().ok())
                                        .flatten()
                                })
                                .unwrap_or(0);
                            expected_length = Some(header_end + 4 + body_length);
                        }
                    }
                    if expected_length.is_some_and(|length| request.len() >= length) {
                        break;
                    }
                }
                captured
                    .lock()
                    .expect("request mutex")
                    .push(String::from_utf8_lossy(&request).to_string());
                let reason = match status {
                    200 => "OK",
                    302 => "Found",
                    404 => "Not Found",
                    520 => "Unknown Error",
                    _ => "Response",
                };
                let headers = format!(
                    "HTTP/1.1 {status} {reason}\r\nContent-Type: {content_type}\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                    body.len()
                );
                stream
                    .write_all(headers.as_bytes())
                    .expect("write test response header");
                stream.write_all(&body).expect("write test response body");
            }
        });
        (format!("http://{address}/"), requests, worker)
    }

    fn serve_redirect_response(location: String) -> (String, thread::JoinHandle<()>) {
        let listener = TcpListener::bind("127.0.0.1:0").expect("bind redirect test server");
        let address = listener.local_addr().expect("redirect server address");
        let worker = thread::spawn(move || {
            let (mut stream, _) = listener.accept().expect("accept redirect request");
            let mut request = [0_u8; 2048];
            let _ = stream.read(&mut request);
            let response = format!(
                "HTTP/1.1 302 Found\r\nLocation: {location}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
            );
            let _ = stream.write_all(response.as_bytes());
        });
        (format!("http://{address}"), worker)
    }

    #[test]
    fn x360db_maps_all_csharp_metadata_fields_including_user_rating() {
        let body = r#"{
            "title":{"full":"Halo 3"},
            "description":{"full":"Humanity fights for survival."},
            "genre":["Shooter","Action"],
            "developer":"Bungie",
            "publisher":"Microsoft",
            "release_date":"2007-09-25",
            "user_rating":"4.8",
            "artwork":{
                "background":"https://download.xbox.com/bg.jpg",
                "banner":"https://download.xbox.com/banner.png",
                "boxart":"https://download.xbox.com/boxart.jpg",
                "icon":"https://download.xbox.com/icon.png"
            }
        }"#;
        let (base, worker) = serve_json_response(body, None);
        let client = X360DbClient::with_bases(base.clone(), base, Duration::from_secs(2))
            .expect("create test client");

        let info = client
            .get_game_info("0x4d5307e6")
            .unwrap()
            .expect("game metadata");

        assert_eq!(info.title_id, "4D5307E6");
        assert_eq!(info.title.as_deref(), Some("Halo 3"));
        assert_eq!(
            info.description.as_deref(),
            Some("Humanity fights for survival.")
        );
        assert_eq!(info.genre, vec!["Shooter", "Action"]);
        assert_eq!(info.developer.as_deref(), Some("Bungie"));
        assert_eq!(info.publisher.as_deref(), Some("Microsoft"));
        assert_eq!(info.release_date.as_deref(), Some("2007-09-25"));
        assert_eq!(info.user_rating.as_deref(), Some("4.8"));
        assert_eq!(
            info.background_url.as_deref(),
            Some("https://download.xbox.com/bg.jpg")
        );
        assert_eq!(
            info.banner_url.as_deref(),
            Some("https://download.xbox.com/banner.png")
        );
        assert_eq!(
            info.boxart_url.as_deref(),
            Some("https://download.xbox.com/boxart.jpg")
        );
        assert_eq!(
            info.icon_url.as_deref(),
            Some("https://download.xbox.com/icon.png")
        );
        worker.join().unwrap();
    }

    #[test]
    fn x360db_metadata_schema_rejects_wrong_user_rating_type() {
        assert!(!is_valid_x360db_metadata(
            &serde_json::json!({"user_rating": 4.8})
        ));
        assert!(is_valid_x360db_metadata(
            &serde_json::json!({"user_rating": "4.8"})
        ));
    }

    #[test]
    fn igdb_screenshot_extraction_uses_first_exact_match_and_ignores_invalid_ids() {
        let response = serde_json::json!([
            {"name":"Halo 2 Multiplayer Map Pack","screenshots":[{"image_id":"wrong_game"}]},
            {"name":"Halo 2","screenshots":[
                {"image_id":"halo2_a"},
                {"image_id":"../../secret"},
                {"image_id":"halo2-b"}
            ]},
            {"name":"Halo 2","screenshots":[{"image_id":"alternate_edition"}]}
        ]);

        let results = IgdbClient::extract_exact_game_screenshots(&response, "Halo 2", 10);

        assert_eq!(results, vec!["halo2_a".to_owned(), "halo2-b".to_owned()]);
    }

    #[test]
    fn igdb_screenshot_extraction_returns_empty_for_no_result_or_malformed_shapes() {
        assert!(
            IgdbClient::extract_exact_game_screenshots(&serde_json::json!([]), "Halo 2", 10)
                .is_empty()
        );
        assert!(IgdbClient::extract_exact_game_screenshots(
            &serde_json::json!({"games":"not-an-array"}),
            "Halo 2",
            10
        )
        .is_empty());
        assert!(IgdbClient::extract_exact_game_screenshots(
            &serde_json::json!([{"name":"Halo 2","screenshots":"not-an-array"}]),
            "Halo 2",
            10
        )
        .is_empty());
    }

    #[test]
    fn igdb_image_size_and_id_components_allow_only_safe_characters() {
        assert!(valid_igdb_image_component("halo2-image_1"));
        assert!(valid_igdb_image_component("screenshot_huge"));
        for invalid in ["", "../secret", "size/large", "image?id=1", "with space"] {
            assert!(!valid_igdb_image_component(invalid), "{invalid}");
        }
    }

    #[test]
    fn x360db_uses_fallback_when_primary_returns_malformed_json() {
        let (primary, primary_worker) = serve_json_response("{ malformed", None);
        let (fallback, fallback_worker) =
            serve_json_response(r#"{"title":{"full":"Fallback game"}}"#, None);
        let client = X360DbClient::with_bases(primary, fallback, Duration::from_secs(2))
            .expect("create test client");

        let info = client
            .get_game_info("4D5307E6")
            .expect("lookup game")
            .expect("fallback game metadata");

        assert_eq!(info.title.as_deref(), Some("Fallback game"));
        primary_worker.join().expect("primary server thread");
        fallback_worker.join().expect("fallback server thread");
    }

    #[test]
    fn x360db_uses_fallback_when_primary_metadata_has_invalid_field_shapes() {
        let (primary, primary_worker) = serve_json_response(r#"{"title":"not-an-object"}"#, None);
        let (fallback, fallback_worker) =
            serve_json_response(r#"{"title":{"full":"Schema fallback"}}"#, None);
        let client = X360DbClient::with_bases(primary, fallback, Duration::from_secs(2))
            .expect("create test client");

        let info = client
            .get_game_info("4D5307E6")
            .expect("lookup game")
            .expect("fallback metadata");

        assert_eq!(info.title.as_deref(), Some("Schema fallback"));
        primary_worker.join().expect("primary server thread");
        fallback_worker.join().expect("fallback server thread");
    }

    #[test]
    fn x360db_does_not_follow_provider_redirects() {
        let target_listener =
            TcpListener::bind("127.0.0.1:0").expect("bind redirect target listener");
        target_listener
            .set_nonblocking(true)
            .expect("make redirect target nonblocking");
        let target_address = target_listener.local_addr().expect("target address");
        let (primary, primary_worker) =
            serve_redirect_response(format!("http://{target_address}/redirected"));
        let (fallback, fallback_worker) =
            serve_json_response(r#"{"title":{"full":"Fallback after redirect"}}"#, None);
        let client = X360DbClient::with_bases(primary, fallback, Duration::from_secs(2))
            .expect("create test client");

        let info = client
            .get_game_info("4D5307E6")
            .expect("lookup game")
            .expect("fallback game metadata");

        assert_eq!(info.title.as_deref(), Some("Fallback after redirect"));
        assert!(matches!(
            target_listener.accept(),
            Err(error) if error.kind() == std::io::ErrorKind::WouldBlock
        ));
        primary_worker.join().expect("redirect server thread");
        fallback_worker.join().expect("fallback server thread");
    }

    #[test]
    fn x360db_uses_fallback_after_primary_timeout() {
        let (primary, primary_worker) = serve_json_response(
            r#"{"title":{"full":"Too late"}}"#,
            Some(Duration::from_millis(200)),
        );
        let (fallback, fallback_worker) =
            serve_json_response(r#"{"title":{"full":"Fallback after timeout"}}"#, None);
        let client = X360DbClient::with_bases(primary, fallback, Duration::from_millis(40))
            .expect("create test client");

        let info = client
            .get_game_info("4D5307E6")
            .expect("lookup game")
            .expect("fallback game metadata");

        assert_eq!(info.title.as_deref(), Some("Fallback after timeout"));
        primary_worker.join().expect("primary server thread");
        fallback_worker.join().expect("fallback server thread");
    }

    #[test]
    fn twitch_client_secret_is_sent_in_the_post_body_not_the_url() {
        let token_url = reqwest::Url::parse("https://id.twitch.tv/oauth2/token").unwrap();
        let request =
            build_twitch_token_request(&Client::new(), &token_url, "client-id", "client-secret")
                .expect("build Twitch token request");

        assert!(request.url().query().is_none());
        let body = request
            .body()
            .and_then(reqwest::blocking::Body::as_bytes)
            .expect("form body");
        let body = std::str::from_utf8(body).expect("UTF-8 form body");
        assert!(body.contains("client_id=client-id"));
        assert!(body.contains("client_secret=client-secret"));
        assert!(body.contains("grant_type=client_credentials"));
    }

    #[test]
    fn igdb_query_escapes_quotes_and_removes_control_characters() {
        let query = build_igdb_search_query("Halo\n\"2\"\\ Deluxe", 5).expect("valid query");

        assert!(query.starts_with(r#"search "Halo \"2\"\\ Deluxe";"#));
        assert!(!query.contains('\n'));
    }

    #[test]
    fn igdb_query_uses_the_requested_result_limit_and_rejects_invalid_inputs() {
        assert!(build_igdb_search_query("Halo 2", 3)
            .unwrap()
            .ends_with("limit 3;"));
        assert!(build_igdb_search_query("", 10).is_err());
        assert!(build_igdb_search_query("Halo 2", 0).is_err());
        assert!(build_igdb_search_query("Halo 2", 501).is_err());
    }

    #[test]
    fn igdb_screenshot_extraction_returns_no_results_for_zero_limit() {
        let response = serde_json::json!([
            {"name":"Halo 2","screenshots":[{"image_id":"halo2_a"}]}
        ]);
        assert!(IgdbClient::extract_exact_game_screenshots(&response, "Halo 2", 0).is_empty());
    }

    #[test]
    fn legacy_xbox_marketplace_urls_are_upgraded_to_https() {
        let url = secure_marketplace_url("http://download.xbox.com/content/boxart.jpg")
            .expect("known Xbox host should be upgraded");
        assert_eq!(url.scheme(), "https");
        assert_eq!(url.host_str(), Some("download.xbox.com"));
    }

    #[test]
    fn legacy_xbox_marketplace_urls_drop_the_plaintext_port_when_upgraded() {
        let url = secure_marketplace_url("http://download.xbox.com:80/content/boxart.jpg")
            .expect("known Xbox host should be upgraded");
        assert_eq!(url.scheme(), "https");
        assert!(url.port().is_none());
    }

    #[test]
    fn insecure_non_marketplace_artwork_urls_are_rejected() {
        assert!(secure_marketplace_url("http://example.com/artwork.jpg").is_err());
        assert!(secure_marketplace_url("https://example.com/artwork.jpg").is_err());
        assert!(secure_marketplace_url("https://download.xbox.com:8443/artwork.jpg").is_err());
        assert!(secure_marketplace_url("https://user@download.xbox.com/artwork.jpg").is_err());
        assert!(secure_marketplace_url("http://download.xbox.com:8080/artwork.jpg").is_err());
    }

    #[test]
    fn xboxunity_title_lookup_rejects_near_matches_without_an_exact_title_id() {
        let items = vec![
            serde_json::json!({"TitleID":"53450813","Name":"Different game"}),
            serde_json::json!({"TitleID":"53450812","Name":"SONIC UNLEASHED"}),
        ];

        assert_eq!(
            exact_title_name(&items, "53450812"),
            Some("SONIC UNLEASHED".into())
        );
        assert_eq!(exact_title_name(&items[..1], "53450812"), None);
    }

    #[test]
    fn xboxunity_resource_urls_use_https() {
        let client = XboxUnityClient::new().expect("valid XboxUnity client");
        let url = client
            .base_url
            .join("Icon.php?tid=4D5307E6")
            .expect("valid XboxUnity URL");

        assert_eq!(url.scheme(), "https");
        assert_eq!(url.host_str(), Some("xboxunity.net"));
    }

    #[test]
    fn response_reader_accepts_payload_at_limit() {
        let bytes = vec![0x5a; 8];
        assert_eq!(read_limited(bytes.as_slice(), 8).unwrap(), bytes);
    }

    #[test]
    fn response_reader_rejects_payload_over_limit() {
        let bytes = vec![0x5a; 9];
        let error = read_limited(bytes.as_slice(), 8).unwrap_err();
        assert!(error.to_string().contains("size limit"));
    }

    #[test]
    fn title_ids_are_normalized_and_validated() {
        assert_eq!(normalize_title_id("4d5307e6").unwrap(), "4D5307E6");
        assert_eq!(normalize_title_id("0x4D5307E6").unwrap(), "4D5307E6");
        assert_eq!(normalize_title_id("0X4D5307E6").unwrap(), "4D5307E6");
        assert!(normalize_title_id("4D5307E").is_err());
        assert!(normalize_title_id("GG5307E6").is_err());
    }

    #[test]
    fn artwork_kinds_map_to_their_fixed_asset_slots() {
        assert_eq!(ArtworkKind::Icon.asset_slot(), 0);
        assert_eq!(ArtworkKind::Banner.asset_slot(), 1);
        assert_eq!(ArtworkKind::Boxart.asset_slot(), 2);
        assert_eq!(ArtworkKind::Background.asset_slot(), 4);
    }

    #[test]
    fn igdb_screenshots_only_come_from_one_exact_game_record() {
        let response = serde_json::json!([
            {"name":"Halo 2","screenshots":[{"image_id":"halo2_a"},{"image_id":"halo2_b"}]},
            {"name":"Halo 2 Multiplayer Map Pack","screenshots":[{"image_id":"map_pack"}]},
            {"name":"Halo 2","screenshots":[{"image_id":"alternate_edition"}]}
        ]);
        assert_eq!(
            IgdbClient::extract_exact_game_screenshots(&response, "halo 2", 10),
            vec!["halo2_a".to_owned(), "halo2_b".to_owned()]
        );
        assert!(IgdbClient::extract_exact_game_screenshots(&response, "Halo", 10).is_empty());
    }

    #[test]
    fn xboxunity_cover_operations_stop_before_network_when_cancelled() {
        let client = XboxUnityClient::with_bases(
            "http://127.0.0.1:1/".into(),
            "http://127.0.0.1:1/".into(),
            Duration::from_secs(1),
        )
        .unwrap();
        let cancelled = crate::http_policy::CancellationFlag::new();
        cancelled.cancel();

        assert!(client
            .get_covers_with_cancel("4D5307E6", &cancelled)
            .unwrap_err()
            .to_string()
            .contains("cancelled"));
        assert!(client
            .get_archive_covers_with_cancel("4D5307E6", &cancelled)
            .unwrap_err()
            .to_string()
            .contains("cancelled"));
        assert!(client
            .download_cover_by_id_with_cancel("123", "small", &cancelled)
            .unwrap_err()
            .to_string()
            .contains("cancelled"));
        assert!(client
            .get_covers_with_fallback_with_cancel("4D5307E6", &cancelled)
            .unwrap_err()
            .to_string()
            .contains("cancelled"));
    }

    #[test]
    fn xboxunity_cover_search_accepts_numeric_ids_and_caps_results_at_one_hundred() {
        let covers = (1..=105)
            .map(|id| serde_json::json!({
                "CoverID": if id == 1 { serde_json::json!(5777) } else { serde_json::json!(id.to_string()) },
                "Rating": "4",
                "Official": "1",
                "Username": "tester",
                "FileSize": 123,
                "UploadedDate": "2026-01-01"
            }))
            .collect::<Vec<_>>();
        let body = serde_json::json!({ "Covers": covers }).to_string();
        let (base, _, worker) =
            serve_responses(vec![(200, "application/json".into(), body.into_bytes())]);
        let client = XboxUnityClient::with_bases(
            format!("{base}Resources/Lib/"),
            format!("{base}archive/"),
            Duration::from_secs(2),
        )
        .unwrap();

        let results = client.get_covers("4d5307e6").unwrap();

        assert_eq!(results.len(), 100);
        assert_eq!(results[0].cover_id, "5777");
        assert_eq!(results[0].rating, 4);
        assert!(results[0].official);
        assert_eq!(results[0].username, "tester");
        worker.join().unwrap();
    }

    #[test]
    fn xboxunity_cover_search_skips_malformed_ids_and_rejects_bad_title_ids_before_network() {
        let body = r#"{"Covers":[{"CoverID":"bad"},{"CoverID":"0"},{"CoverID":-1},{"CoverID":"100000000000000000000"},{"CoverID":"5778"}]}"#;
        let (base, _, worker) = serve_responses(vec![(
            200,
            "application/json".into(),
            body.as_bytes().to_vec(),
        )]);
        let client = XboxUnityClient::with_bases(
            format!("{base}Resources/Lib/"),
            format!("{base}archive/"),
            Duration::from_secs(2),
        )
        .unwrap();

        assert!(client.get_covers("../").is_err());
        let results = client.get_covers("4D5307E6").unwrap();

        assert_eq!(results.len(), 1);
        assert_eq!(results[0].cover_id, "5778");
        worker.join().unwrap();
    }

    #[test]
    fn xboxunity_archive_parser_requires_matching_positive_numeric_directory_names() {
        let html = r#"<html><a href="../">../</a><a href="225/">225/</a><a href="226/">226/</a><a href="bad/">bad/</a><a href="227/">not-227/</a><a href="225/">225/</a></html>"#;
        assert_eq!(
            parse_archive_cover_ids(html),
            vec!["225".to_owned(), "226".to_owned()]
        );
    }

    #[test]
    fn xboxunity_archive_parser_caps_variants_at_one_hundred() {
        let links = (1..=150)
            .map(|id| format!("<a href=\"{id}/\">{id}/</a>"))
            .collect::<String>();
        assert_eq!(parse_archive_cover_ids(&links).len(), 100);
    }

    #[test]
    fn xboxunity_cover_download_uses_the_expected_size_and_cover_id_query() {
        let (base, requests, worker) =
            serve_responses(vec![(200, "image/jpeg".into(), vec![1, 2, 3])]);
        let client = XboxUnityClient::with_bases(
            format!("{base}Resources/Lib/"),
            format!("{base}archive/"),
            Duration::from_secs(2),
        )
        .unwrap();

        assert_eq!(
            client.download_cover_by_id("5777", "large").unwrap(),
            vec![1, 2, 3]
        );
        let requests = requests.lock().unwrap();
        assert!(requests[0].contains("/Resources/Lib/Cover.php?size=large&cid=5777"));
        drop(requests);
        worker.join().unwrap();
    }

    #[test]
    fn xboxunity_rejects_archive_image_urls_outside_the_configured_host() {
        let (base, _, worker) = serve_responses(Vec::new());
        let client = XboxUnityClient::with_bases(
            format!("{base}Resources/Lib/"),
            format!("{base}archive/"),
            Duration::from_secs(2),
        )
        .unwrap();
        let cover = CoverInfo::archive("225".into(), "https://untrusted.example/cover.png".into());

        assert!(client.download_cover(&cover, "large").is_err());
        worker.join().unwrap();
    }

    #[test]
    fn xboxunity_cover_download_rejects_html_error_pages() {
        let (base, _, worker) = serve_responses(vec![(
            200,
            "text/html".into(),
            b"<html>not an image</html>".to_vec(),
        )]);
        let client = XboxUnityClient::with_bases(
            format!("{base}Resources/Lib/"),
            format!("{base}archive/"),
            Duration::from_secs(2),
        )
        .unwrap();

        let error = client.download_cover_by_id("5777", "large").unwrap_err();

        assert!(error.to_string().contains("text/html"));
        worker.join().unwrap();
    }

    #[test]
    fn xboxunity_cover_download_rejects_invalid_size_and_cover_id_without_requests() {
        let (base, requests, worker) = serve_responses(Vec::new());
        let client = XboxUnityClient::with_bases(
            format!("{base}Resources/Lib/"),
            format!("{base}archive/"),
            Duration::from_secs(2),
        )
        .unwrap();

        assert!(client.download_cover_by_id("../", "large").is_err());
        assert!(client.download_cover_by_id("5777", "huge").is_err());
        assert!(requests.lock().unwrap().is_empty());
        worker.join().unwrap();
    }

    #[test]
    fn xboxunity_rejects_redirects_to_external_hosts() {
        let target_listener = TcpListener::bind("127.0.0.1:0").unwrap();
        target_listener.set_nonblocking(true).unwrap();
        let target_address = target_listener.local_addr().unwrap();
        let (base, worker) = serve_redirect_response(format!("http://{target_address}/stolen"));
        let client = XboxUnityClient::with_bases(
            format!("{base}/Resources/Lib/"),
            format!("{base}/archive/"),
            Duration::from_secs(2),
        )
        .unwrap();

        assert!(client.get_covers("4D5307E6").is_err());
        assert!(matches!(
            target_listener.accept(),
            Err(error) if error.kind() == std::io::ErrorKind::WouldBlock
        ));
        worker.join().unwrap();
    }

    #[test]
    fn xboxunity_repairs_malformed_http_redirects_but_keeps_the_same_host() {
        let malformed = "http:/xboxunity.net/Resources/Lib/image.png";
        let normalized = normalize_redirect_location(malformed);
        let initial = reqwest::Url::parse("https://xboxunity.net/Resources/Lib/").unwrap();
        let target = reqwest::Url::parse(&normalized).unwrap();

        assert_eq!(normalized, "http://xboxunity.net/Resources/Lib/image.png");
        assert!(is_allowed_provider_redirect(&target, &initial));
    }

    #[test]
    fn xboxunity_falls_back_to_the_first_verified_internet_archive_cover() {
        let (provider_base, _, provider_worker) = serve_responses(vec![
            (
                200,
                "application/json".into(),
                br#"{"Covers":[{"CoverID":"5514","Rating":"5","Official":"1"}]}"#.to_vec(),
            ),
            (520, "text/plain".into(), Vec::new()),
        ]);
        let mut png = Cursor::new(Vec::new());
        image::DynamicImage::ImageRgba8(image::RgbaImage::from_pixel(
            2,
            2,
            image::Rgba([20, 40, 60, 255]),
        ))
        .write_to(&mut png, image::ImageFormat::Png)
        .unwrap();
        let (archive_base, _, archive_worker) = serve_responses(vec![
            (
                200,
                "text/html".into(),
                br#"<html><a href="225/">225/</a></html>"#.to_vec(),
            ),
            (200, "image/png".into(), png.into_inner()),
        ]);
        let client = XboxUnityClient::with_bases(
            format!("{provider_base}Resources/Lib/"),
            format!("{archive_base}covers/"),
            Duration::from_secs(2),
        )
        .unwrap();

        let (covers, used_archive) = client.get_covers_with_fallback("5343080B").unwrap();

        assert!(used_archive);
        assert_eq!(covers[0].cover_id, "225");
        assert!(covers[0].is_archive);
        assert_eq!(covers[0].username, "Internet Archive");
        provider_worker.join().unwrap();
        archive_worker.join().unwrap();
    }

    #[test]
    fn igdb_image_ids_reject_url_injection() {
        let client = IgdbClient::new("test-client", "test-secret").unwrap();
        assert!(client.download_screenshot("https://example.com").is_err());
    }
    fn igdb_test_client(base: &str) -> IgdbClient {
        IgdbClient::with_endpoints(
            "test-client".into(),
            "test-secret".into(),
            format!("{base}token"),
            format!("{base}games"),
            format!("{base}images/"),
            Duration::from_secs(2),
        )
        .expect("create IGDB test client")
    }

    #[test]
    fn igdb_client_uses_injected_token_search_and_image_endpoints() {
        let token = br#"{"access_token":"test-token","expires_in":3600}"#.to_vec();
        let games = br#"[{"name":"Halo 2","screenshots":[{"image_id":"halo2_1"}]}]"#.to_vec();
        let (base, requests, worker) = serve_responses(vec![
            (200, "application/json".into(), token),
            (200, "application/json".into(), games),
            (200, "image/jpeg".into(), vec![0xff, 0xd8, 0xff]),
        ]);
        let mut client = igdb_test_client(&base);

        let screenshots = client.search_screenshots("Halo 2", 5).unwrap();
        let image = client
            .download_screenshot_with_size(&screenshots[0], "screenshot_big")
            .unwrap();

        assert_eq!(screenshots, vec!["halo2_1"]);
        assert_eq!(image, vec![0xff, 0xd8, 0xff]);
        let requests = requests.lock().unwrap();
        assert!(requests[0].starts_with("POST /token "));
        assert!(requests[0].contains("client_id=test-client"));
        assert!(requests[0].contains("client_secret=test-secret"));
        assert!(requests[1].starts_with("POST /games "));
        assert!(requests[1]
            .to_ascii_lowercase()
            .contains("client-id: test-client"));
        assert!(requests[1]
            .to_ascii_lowercase()
            .contains("authorization: bearer test-token"));
        assert!(requests[1].contains("search \"Halo 2\""));
        assert!(requests[2].starts_with("GET /images/t_screenshot_big/halo2_1.jpg "));
        drop(requests);
        worker.join().unwrap();
    }

    #[test]
    fn igdb_token_http_failure_is_reported_without_a_search_request() {
        let (base, requests, worker) = serve_responses(vec![(
            401,
            "application/json".into(),
            br#"{"error":"invalid client"}"#.to_vec(),
        )]);
        let mut client = igdb_test_client(&base);

        let error = client.search_screenshots("Halo 2", 5).unwrap_err();

        assert!(error
            .to_string()
            .contains("Twitch token request returned 401"));
        assert_eq!(requests.lock().unwrap().len(), 1);
        worker.join().unwrap();
    }

    #[test]
    fn igdb_search_http_failure_is_reported_after_token_acquisition() {
        let (base, requests, worker) = serve_responses(vec![
            (
                200,
                "application/json".into(),
                br#"{"access_token":"test-token","expires_in":3600}"#.to_vec(),
            ),
            (503, "application/json".into(), b"unavailable".to_vec()),
        ]);
        let mut client = igdb_test_client(&base);

        let error = client.search_screenshots("Halo 2", 5).unwrap_err();

        assert!(error.to_string().contains("IGDB search returned 503"));
        assert_eq!(requests.lock().unwrap().len(), 2);
        worker.join().unwrap();
    }

    #[test]
    fn igdb_search_returns_empty_for_a_successful_no_results_payload() {
        let (base, requests, worker) = serve_responses(vec![
            (
                200,
                "application/json".into(),
                br#"{"access_token":"test-token","expires_in":3600}"#.to_vec(),
            ),
            (200, "application/json".into(), b"[]".to_vec()),
        ]);
        let mut client = igdb_test_client(&base);

        let screenshots = client.search_screenshots("Unknown game", 5).unwrap();

        assert!(screenshots.is_empty());
        assert_eq!(requests.lock().unwrap().len(), 2);
        worker.join().unwrap();
    }

    #[test]
    fn igdb_image_download_rejects_non_image_and_empty_responses() {
        let (base, _, worker) = serve_responses(vec![
            (200, "text/html".into(), b"not an image".to_vec()),
            (200, "image/png".into(), Vec::new()),
        ]);
        let client = igdb_test_client(&base);

        let content_type_error = client
            .download_screenshot_with_size("halo2_1", "screenshot_huge")
            .unwrap_err();
        let empty_error = client
            .download_screenshot_with_size("halo2_1", "screenshot_big")
            .unwrap_err();

        assert!(content_type_error
            .to_string()
            .contains("unexpected content type"));
        assert!(empty_error.to_string().contains("empty response"));
        worker.join().unwrap();
    }
}
