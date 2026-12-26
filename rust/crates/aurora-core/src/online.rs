use crate::{AssetError, Result};
use reqwest::blocking::Client;
use serde_json::Value;
use std::{io::Read, time::Duration};

const MAX_METADATA_RESPONSE_BYTES: usize = 4 * 1024 * 1024;
const MAX_TOKEN_RESPONSE_BYTES: usize = 64 * 1024;
const MAX_ARTWORK_RESPONSE_BYTES: usize = 32 * 1024 * 1024;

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
    if response
        .content_length()
        .is_some_and(|length| length > max_bytes as u64)
    {
        return Err(AssetError::Online(format!(
            "response exceeded the {max_bytes}-byte size limit"
        )));
    }
    read_limited(response, max_bytes)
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
        let http = Client::builder()
            .redirect(reqwest::redirect::Policy::none())
            .timeout(timeout)
            .user_agent("AuroraAssetTool-Rust/0.1")
            .build()
            .map_err(|e| AssetError::Online(e.to_string()))?;
        let marketplace_http = Client::builder()
            .timeout(timeout)
            .user_agent("AuroraAssetTool-Rust/0.1")
            .redirect(reqwest::redirect::Policy::none())
            .build()
            .map_err(|e| AssetError::Online(e.to_string()))?;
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
        let id = normalize_title_id(title_id)?;
        let path = format!("titles/{id}/info.json");
        let Some(json) = self.get_json_fallback(&path)? else {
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
        let id = normalize_title_id(title_id)?;
        let path = format!("titles/{id}/artwork/{}", kind.file_name());
        if let Some(bytes) = self.get_bytes_fallback(&path)? {
            return Ok(Some(bytes));
        }
        let Some(info) = self.get_game_info(&id)? else {
            return Ok(None);
        };
        let Some(url) = kind.marketplace_url(&info) else {
            return Ok(None);
        };
        let parsed = secure_marketplace_url(url)?;
        match self.marketplace_http.get(parsed).send() {
            Ok(response) if response.status().is_success() => {
                response_bytes(response, MAX_ARTWORK_RESPONSE_BYTES).map(Some)
            }
            Ok(_) => Ok(None),
            Err(_) => Ok(None),
        }
    }

    fn get_json_fallback(&self, path: &str) -> Result<Option<Value>> {
        for base in &self.base_urls {
            let Ok(response) = self.http.get(format!("{base}/{path}")).send() else {
                continue;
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

    fn get_bytes_fallback(&self, path: &str) -> Result<Option<Vec<u8>>> {
        for base in &self.base_urls {
            match self.http.get(format!("{base}/{path}")).send() {
                Ok(response) if response.status().is_success() => {
                    if let Ok(bytes) = response_bytes(response, MAX_ARTWORK_RESPONSE_BYTES) {
                        return Ok(Some(bytes));
                    }
                }
                Ok(_) | Err(_) => {}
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

/// XboxUnity's public artwork endpoints. These endpoints are community-operated and may be unavailable.
const XBOXUNITY_RESOURCES_BASE: &str = "https://xboxunity.net/Resources/Lib";

fn xboxunity_resource_url(resource: &str) -> String {
    format!("{XBOXUNITY_RESOURCES_BASE}/{resource}")
}

pub struct XboxUnityClient {
    http: Client,
}

impl XboxUnityClient {
    pub fn new() -> Result<Self> {
        let http = Client::builder()
            .redirect(reqwest::redirect::Policy::none())
            .timeout(Duration::from_secs(15))
            .user_agent("AuroraAssetTool-Rust/0.1")
            .build()
            .map_err(|e| AssetError::Online(e.to_string()))?;
        Ok(Self { http })
    }

    /// Downloads the public 64x64 PNG icon for a Title ID, if the service has one.
    pub fn download_icon(&self, title_id: &str) -> Result<Option<Vec<u8>>> {
        let id = normalize_title_id(title_id)?;
        let url = xboxunity_resource_url(&format!("Icon.php?tid={id}"));
        match self.http.get(url).send() {
            Ok(response) if response.status().is_success() => {
                response_bytes(response, MAX_ARTWORK_RESPONSE_BYTES).map(Some)
            }
            Ok(_) => Ok(None),
            Err(error) => Err(AssetError::Online(format!(
                "XboxUnity request failed: {error}"
            ))),
        }
    }

    /// Resolves the display name for a Title ID, preferring an exact ID match.
    pub fn lookup_title_name(&self, title_id: &str) -> Result<Option<String>> {
        let id = normalize_title_id(title_id)?;
        let url = xboxunity_resource_url(&format!(
            "TitleList.php?page=0&count=5&search={id}&sort=0&direction=0&category=0&filter=0"
        ));
        let response = self
            .http
            .get(url)
            .send()
            .map_err(|e| AssetError::Online(format!("XboxUnity request failed: {e}")))?;
        if !response.status().is_success() {
            return Ok(None);
        }
        let bytes = response_bytes(response, MAX_METADATA_RESPONSE_BYTES)?;
        let json: Value = serde_json::from_slice(&bytes)
            .map_err(|e| AssetError::Online(format!("invalid XboxUnity JSON: {e}")))?;
        let Some(items) = json.get("Items").and_then(Value::as_array) else {
            return Ok(None);
        };
        Ok(exact_title_name(items, &id))
    }
}

/// IGDB screenshot search. Requires a Twitch application Client ID and Client Secret.
fn build_twitch_token_request(
    client: &Client,
    client_id: &str,
    client_secret: &str,
) -> Result<reqwest::blocking::Request> {
    client
        .post("https://id.twitch.tv/oauth2/token")
        .form(&[
            ("client_id", client_id),
            ("client_secret", client_secret),
            ("grant_type", "client_credentials"),
        ])
        .build()
        .map_err(|e| AssetError::Online(format!("Twitch token request failed: {e}")))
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
    token: Option<(String, std::time::Instant)>,
}

impl IgdbClient {
    pub fn new(client_id: impl Into<String>, client_secret: impl Into<String>) -> Result<Self> {
        let client_id = client_id.into();
        let client_secret = client_secret.into();
        if client_id.trim().is_empty() || client_secret.trim().is_empty() {
            return Err(AssetError::Online(
                "IGDB requires a Twitch Client ID and Client Secret".into(),
            ));
        }
        let http = Client::builder()
            .redirect(reqwest::redirect::Policy::none())
            .timeout(Duration::from_secs(20))
            .user_agent("AuroraAssetTool-Rust/0.1")
            .build()
            .map_err(|e| AssetError::Online(e.to_string()))?;
        Ok(Self {
            http,
            client_id,
            client_secret,
            token: None,
        })
    }

    fn access_token(&mut self) -> Result<String> {
        if let Some((token, expires)) = &self.token {
            if std::time::Instant::now() < *expires {
                return Ok(token.clone());
            }
        }
        let request = build_twitch_token_request(&self.http, &self.client_id, &self.client_secret)?;
        let response = self
            .http
            .execute(request)
            .map_err(|e| AssetError::Online(format!("Twitch token request failed: {e}")))?;
        if !response.status().is_success() {
            return Err(AssetError::Online(format!(
                "Twitch token request returned {}",
                response.status()
            )));
        }
        let bytes = response_bytes(response, MAX_TOKEN_RESPONSE_BYTES)?;
        let json: Value = serde_json::from_slice(&bytes)
            .map_err(|e| AssetError::Online(format!("invalid Twitch token response: {e}")))?;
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
        let normalized_name = normalize_igdb_search_name(game_name);
        let body = build_igdb_search_query(&normalized_name, max_results)?;
        let token = self.access_token()?;
        let response = self
            .http
            .post("https://api.igdb.com/v4/games")
            .header("Client-ID", &self.client_id)
            .bearer_auth(token)
            .header(reqwest::header::CONTENT_TYPE, "text/plain")
            .body(body)
            .send()
            .map_err(|e| AssetError::Online(format!("IGDB search failed: {e}")))?;
        if !response.status().is_success() {
            return Err(AssetError::Online(format!(
                "IGDB search returned {}",
                response.status()
            )));
        }
        let bytes = response_bytes(response, MAX_METADATA_RESPONSE_BYTES)?;
        let json: Value = serde_json::from_slice(&bytes)
            .map_err(|e| AssetError::Online(format!("invalid IGDB response: {e}")))?;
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
                    .map(str::to_owned)
            })
            .take(max_results)
            .collect()
    }

    pub fn download_screenshot(&self, image_id: &str) -> Result<Vec<u8>> {
        if image_id.is_empty()
            || !image_id
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || b == b'_')
        {
            return Err(AssetError::Online("invalid IGDB image ID".into()));
        }
        let url =
            format!("https://images.igdb.com/igdb/image/upload/t_screenshot_huge/{image_id}.jpg");
        let response = self
            .http
            .get(url)
            .send()
            .map_err(|e| AssetError::Online(format!("IGDB image download failed: {e}")))?;
        if !response.status().is_success() {
            return Err(AssetError::Online(format!(
                "IGDB image download returned {}",
                response.status()
            )));
        }
        response_bytes(response, MAX_ARTWORK_RESPONSE_BYTES)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{
        io::{Read, Write},
        net::TcpListener,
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
        let request = build_twitch_token_request(&Client::new(), "client-id", "client-secret")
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
        let url = reqwest::Url::parse(&xboxunity_resource_url("Icon.php?tid=4D5307E6"))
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
    fn igdb_image_ids_reject_url_injection() {
        let client = IgdbClient::new("test-client", "test-secret").unwrap();
        assert!(client.download_screenshot("https://example.com").is_err());
    }
}
