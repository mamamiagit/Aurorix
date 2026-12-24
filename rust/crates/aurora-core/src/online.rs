use crate::{AssetError, Result};
use reqwest::blocking::Client;
use serde_json::Value;
use std::time::Duration;

#[derive(Clone, Debug, Default)]
pub struct GameInfo {
    pub title_id: String,
    pub title: Option<String>,
    pub description: Option<String>,
    pub developer: Option<String>,
    pub publisher: Option<String>,
    pub release_date: Option<String>,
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

pub struct X360DbClient {
    http: Client,
}

impl Default for X360DbClient {
    fn default() -> Self {
        Self::new().expect("valid HTTP client defaults")
    }
}

impl X360DbClient {
    pub fn new() -> Result<Self> {
        let http = Client::builder()
            .timeout(Duration::from_secs(15))
            .user_agent("AuroraAssetTool-Rust/0.1")
            .build()
            .map_err(|e| AssetError::Online(e.to_string()))?;
        Ok(Self { http })
    }

    pub fn get_game_info(&self, title_id: &str) -> Result<Option<GameInfo>> {
        let id = normalize_title_id(title_id)?;
        let path = format!("titles/{id}/info.json");
        let Some(body) = self.get_text_fallback(&path)? else {
            return Ok(None);
        };
        let json: Value = serde_json::from_str(&body)
            .map_err(|e| AssetError::Online(format!("invalid x360db JSON: {e}")))?;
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
        match self.http.get(parsed).send() {
            Ok(response) if response.status().is_success() => response
                .bytes()
                .map(|b| Some(b.to_vec()))
                .map_err(|e| AssetError::Online(e.to_string())),
            Ok(_) => Ok(None),
            Err(_) => Ok(None),
        }
    }

    fn get_text_fallback(&self, path: &str) -> Result<Option<String>> {
        for base in [
            "https://xenia-manager.github.io/x360db",
            "https://raw.githubusercontent.com/xenia-manager/x360db/main",
        ] {
            match self.http.get(format!("{base}/{path}")).send() {
                Ok(response) if response.status().is_success() => {
                    return response
                        .text()
                        .map(Some)
                        .map_err(|e| AssetError::Online(e.to_string()))
                }
                Ok(_) | Err(_) => {}
            }
        }
        Ok(None)
    }

    fn get_bytes_fallback(&self, path: &str) -> Result<Option<Vec<u8>>> {
        for base in [
            "https://xenia-manager.github.io/x360db",
            "https://raw.githubusercontent.com/xenia-manager/x360db/main",
        ] {
            match self.http.get(format!("{base}/{path}")).send() {
                Ok(response) if response.status().is_success() => {
                    return response
                        .bytes()
                        .map(|b| Some(b.to_vec()))
                        .map_err(|e| AssetError::Online(e.to_string()))
                }
                Ok(_) | Err(_) => {}
            }
        }
        Ok(None)
    }
}

fn secure_marketplace_url(value: &str) -> Result<reqwest::Url> {
    let mut url = reqwest::Url::parse(value).map_err(|e| AssetError::Online(e.to_string()))?;
    if url.scheme() == "http"
        && url
            .host_str()
            .is_some_and(|host| host.eq_ignore_ascii_case("download.xbox.com"))
    {
        url.set_scheme("https")
            .map_err(|_| AssetError::Online("could not upgrade Marketplace URL to HTTPS".into()))?;
        url.set_port(None).map_err(|_| {
            AssetError::Online("could not remove the HTTP port from Marketplace URL".into())
        })?;
    }
    if url.scheme() != "https" {
        return Err(AssetError::Online(
            "Marketplace artwork URLs must use HTTPS".into(),
        ));
    }
    Ok(url)
}

fn normalize_title_id(value: &str) -> Result<String> {
    let id = value.trim().trim_start_matches("0x").to_ascii_uppercase();
    if id.len() != 8 || !id.bytes().all(|b| b.is_ascii_hexdigit()) {
        return Err(AssetError::Online(
            "Title ID must contain exactly eight hexadecimal characters".into(),
        ));
    }
    Ok(id)
}

/// XboxUnity's public artwork endpoints. These endpoints are community-operated and may be unavailable.
pub struct XboxUnityClient {
    http: Client,
}

impl XboxUnityClient {
    pub fn new() -> Result<Self> {
        let http = Client::builder()
            .timeout(Duration::from_secs(15))
            .user_agent("AuroraAssetTool-Rust/0.1")
            .build()
            .map_err(|e| AssetError::Online(e.to_string()))?;
        Ok(Self { http })
    }

    /// Downloads the public 64x64 PNG icon for a Title ID, if the service has one.
    pub fn download_icon(&self, title_id: &str) -> Result<Option<Vec<u8>>> {
        let id = normalize_title_id(title_id)?;
        let url = format!("http://xboxunity.net/Resources/Lib/Icon.php?tid={id}");
        match self.http.get(url).send() {
            Ok(response) if response.status().is_success() => response
                .bytes()
                .map(|bytes| Some(bytes.to_vec()))
                .map_err(|e| AssetError::Online(e.to_string())),
            Ok(_) => Ok(None),
            Err(error) => Err(AssetError::Online(format!(
                "XboxUnity request failed: {error}"
            ))),
        }
    }

    /// Resolves the display name for a Title ID, preferring an exact ID match.
    pub fn lookup_title_name(&self, title_id: &str) -> Result<Option<String>> {
        let id = normalize_title_id(title_id)?;
        let url = format!("http://xboxunity.net/Resources/Lib/TitleList.php?page=0&count=5&search={id}&sort=0&direction=0&category=0&filter=0");
        let response = self
            .http
            .get(url)
            .send()
            .map_err(|e| AssetError::Online(format!("XboxUnity request failed: {e}")))?;
        if !response.status().is_success() {
            return Ok(None);
        }
        let json: Value = response
            .json()
            .map_err(|e| AssetError::Online(format!("invalid XboxUnity JSON: {e}")))?;
        Ok(exact_xboxunity_title_name(&json, &id))
    }
}

/// Returns a title name only when XboxUnity returns the exact requested Title ID.
/// Search results can contain similarly named games, so a near-match must not be assigned.
fn exact_xboxunity_title_name(json: &Value, title_id: &str) -> Option<String> {
    json.get("Items")?
        .as_array()?
        .iter()
        .find(|item| {
            item.get("TitleID")
                .and_then(Value::as_str)
                .is_some_and(|value| value.eq_ignore_ascii_case(title_id))
        })
        .and_then(|item| item.get("Name").and_then(Value::as_str))
        .map(str::to_owned)
}

/// IGDB screenshot search. Requires a Twitch application Client ID and Client Secret.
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

    fn token_form(&self) -> [(&str, &str); 3] {
        [
            ("client_id", self.client_id.as_str()),
            ("client_secret", self.client_secret.as_str()),
            ("grant_type", "client_credentials"),
        ]
    }

    fn access_token(&mut self) -> Result<String> {
        if let Some((token, expires)) = &self.token {
            if std::time::Instant::now() < *expires {
                return Ok(token.clone());
            }
        }
        let response = self
            .http
            .post("https://id.twitch.tv/oauth2/token")
            .form(&self.token_form())
            .send()
            .map_err(|e| AssetError::Online(format!("Twitch token request failed: {e}")))?;
        if !response.status().is_success() {
            return Err(AssetError::Online(format!(
                "Twitch token request returned {}",
                response.status()
            )));
        }
        let json: Value = response
            .json()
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

    fn build_search_query(game_name: &str, max_results: usize) -> Result<String> {
        if game_name.trim().is_empty() {
            return Err(AssetError::Online("IGDB game name cannot be empty".into()));
        }
        if !(1..=500).contains(&max_results) {
            return Err(AssetError::Online(
                "IGDB screenshot result limits must be between 1 and 500".into(),
            ));
        }
        let escaped = game_name.replace('\\', "\\\\").replace('"', "\\\"");
        Ok(format!(
            "search \"{escaped}\"; fields name, screenshots.image_id; where platforms = (12); limit {max_results};"
        ))
    }

    /// Returns IGDB screenshot image IDs for Xbox 360 releases (platform ID 12).
    pub fn search_screenshots(
        &mut self,
        game_name: &str,
        max_results: usize,
    ) -> Result<Vec<String>> {
        let body = Self::build_search_query(game_name, max_results)?;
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
        let json: Value = response
            .json()
            .map_err(|e| AssetError::Online(format!("invalid IGDB response: {e}")))?;
        Ok(Self::extract_exact_game_screenshots(
            &json,
            game_name,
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
        response
            .bytes()
            .map(|bytes| bytes.to_vec())
            .map_err(|e| AssetError::Online(e.to_string()))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn title_ids_are_normalized_and_validated() {
        assert_eq!(normalize_title_id("4d5307e6").unwrap(), "4D5307E6");
        assert_eq!(normalize_title_id("0x4D5307E6").unwrap(), "4D5307E6");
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
    fn marketplace_http_urls_are_upgraded_only_for_the_known_xbox_host() {
        let upgraded =
            secure_marketplace_url("http://download.xbox.com/content/images/test.jpg").unwrap();
        assert_eq!(upgraded.scheme(), "https");
        assert_eq!(upgraded.host_str(), Some("download.xbox.com"));

        assert!(secure_marketplace_url("http://example.invalid/image.jpg").is_err());
        assert!(secure_marketplace_url("file:///etc/passwd").is_err());
        assert!(secure_marketplace_url("https://images.example.invalid/image.jpg").is_ok());
    }

    #[test]
    fn xboxunity_title_lookup_rejects_near_matches() {
        let response = serde_json::json!({
            "Items": [
                {"TitleID": "4D5307E7", "Name": "Different Halo game"},
                {"TitleID": "4D5307E8", "Name": "Another game"}
            ]
        });

        assert_eq!(exact_xboxunity_title_name(&response, "4D5307E6"), None);
    }

    #[test]
    fn xboxunity_title_lookup_returns_the_exact_title_id_match() {
        let response = serde_json::json!({
            "Items": [
                {"TitleID": "4D5307E7", "Name": "Near match"},
                {"TitleID": "4D5307E6", "Name": "Exact match"}
            ]
        });

        assert_eq!(
            exact_xboxunity_title_name(&response, "4D5307E6").as_deref(),
            Some("Exact match")
        );
    }

    #[test]
    fn igdb_token_credentials_are_encoded_as_form_data() {
        let client = IgdbClient::new("test-client", "test-secret").unwrap();
        assert_eq!(
            client.token_form(),
            [
                ("client_id", "test-client"),
                ("client_secret", "test-secret"),
                ("grant_type", "client_credentials")
            ]
        );
    }

    #[test]
    fn igdb_search_query_uses_requested_limit_and_rejects_invalid_inputs() {
        let query = IgdbClient::build_search_query("Halo 2", 2).unwrap();
        assert!(query.contains("limit 2;"));
        assert!(IgdbClient::build_search_query("", 10).is_err());
        assert!(IgdbClient::build_search_query("Halo 2", 0).is_err());
        assert!(IgdbClient::build_search_query("Halo 2", 501).is_err());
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
