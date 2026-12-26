//! Persistent non-secret preferences and OS-backed provider credential storage.
#[cfg(target_os = "linux")]
use std::process::{Command, Stdio};
use std::{
    fs::{self, OpenOptions},
    io::{Read, Write},
    path::{Path, PathBuf},
};

const SETTINGS_VERSION: u32 = 1;
#[cfg(target_os = "linux")]
const SERVICE_NAME: &str = "Aurorix";
const IGDB_SECRET_ACCOUNT: &str = "provider/igdb/client-secret";
const MAX_SECRET_BYTES: usize = 2 * 1024;
const MAX_LEGACY_PROTECTED_SECRET_BYTES: usize = 8 * 1024;

fn valid_secret(secret: &str) -> bool {
    !secret.is_empty()
        && secret.len() <= MAX_SECRET_BYTES
        && !secret.bytes().any(|byte| byte == 10 || byte == 13)
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct AppSettings {
    pub dark_mode: bool,
    pub auto_resize_cover_art: bool,
    pub use_compression: bool,
    pub igdb_client_id: String,
    pub game_data_path: Option<String>,
}

impl Default for AppSettings {
    fn default() -> Self {
        Self {
            dark_mode: false,
            auto_resize_cover_art: true,
            use_compression: true,
            igdb_client_id: String::new(),
            game_data_path: None,
        }
    }
}

impl AppSettings {
    /// Returns the legacy C# settings path so existing Windows preferences can be migrated.
    pub fn legacy_windows_path() -> Option<PathBuf> {
        #[cfg(windows)]
        {
            return std::env::var_os("APPDATA")
                .map(PathBuf::from)
                .map(|base| base.join("AuroraAssetTool").join("settings.json"));
        }
        #[cfg(not(windows))]
        {
            None
        }
    }

    pub fn default_path() -> Option<PathBuf> {
        #[cfg(windows)]
        let base = std::env::var_os("APPDATA").map(PathBuf::from);

        #[cfg(target_os = "macos")]
        let base = std::env::var_os("HOME")
            .map(PathBuf::from)
            .map(|home| home.join("Library").join("Application Support"));

        #[cfg(target_os = "linux")]
        let base = std::env::var_os("XDG_CONFIG_HOME")
            .map(PathBuf::from)
            .or_else(|| {
                std::env::var_os("HOME")
                    .map(PathBuf::from)
                    .map(|home| home.join(".config"))
            });

        #[cfg(not(any(windows, target_os = "macos", target_os = "linux")))]
        let base = None;

        base.map(|base| base.join("Aurorix").join("settings.conf"))
    }

    pub fn load_from_path(path: &Path) -> Result<Self, String> {
        let mut file = match fs::File::open(path) {
            Ok(file) => file,
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => {
                return Ok(Self::default());
            }
            Err(error) => return Err(format!("could not read settings file: {error}")),
        };
        let mut content = String::new();
        file.read_to_string(&mut content).map_err(|error| {
            format!("settings file is not valid UTF-8 or could not be read: {error}")
        })?;

        let mut settings = Self::default();
        let mut version_seen = false;
        for line in content.lines() {
            let Some((key, value)) = line.split_once('=') else {
                continue;
            };
            match key.trim() {
                "version" => {
                    let version = value
                        .trim()
                        .parse::<u32>()
                        .map_err(|_| "settings version is invalid".to_owned())?;
                    if version != SETTINGS_VERSION {
                        return Err(format!("unsupported settings version {version}"));
                    }
                    version_seen = true;
                }
                "dark_mode" => {
                    settings.dark_mode = parse_bool(value)?;
                }
                "auto_resize_cover_art" => {
                    settings.auto_resize_cover_art = parse_bool(value)?;
                }
                "use_compression" => {
                    settings.use_compression = parse_bool(value)?;
                }
                "igdb_client_id_hex" => {
                    settings.igdb_client_id = String::from_utf8(
                        decode_hex(value.trim())
                            .ok_or_else(|| "stored IGDB Client ID is malformed".to_owned())?,
                    )
                    .map_err(|_| "stored IGDB Client ID is not UTF-8".to_owned())?;
                }
                "game_data_path_hex" => {
                    let decoded = decode_hex(value.trim())
                        .ok_or_else(|| "stored GameData path is malformed".to_owned())?;
                    let path = String::from_utf8(decoded)
                        .map_err(|_| "stored GameData path is not UTF-8".to_owned())?;
                    settings.game_data_path = (!path.is_empty()).then_some(path);
                }
                // Unknown entries are ignored to allow forward-compatible settings.
                _ => {}
            }
        }
        if !version_seen && !content.trim().is_empty() {
            return Err("settings file has no version header".into());
        }
        Ok(settings)
    }

    pub fn save_to_path(&self, path: &Path) -> Result<(), String> {
        let parent = path
            .parent()
            .filter(|parent| !parent.as_os_str().is_empty())
            .unwrap_or_else(|| Path::new("."));
        fs::create_dir_all(parent)
            .map_err(|error| format!("could not create settings folder: {error}"))?;
        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt;
            fs::set_permissions(parent, fs::Permissions::from_mode(0o700)).map_err(|error| {
                format!("could not protect settings folder permissions: {error}")
            })?;
        }

        let content = format!(
            "version={SETTINGS_VERSION}\ndark_mode={}\nauto_resize_cover_art={}\nuse_compression={}\nigdb_client_id_hex={}\ngame_data_path_hex={}\n",
            bool_value(self.dark_mode),
            bool_value(self.auto_resize_cover_art),
            bool_value(self.use_compression),
            encode_hex(self.igdb_client_id.as_bytes()),
            encode_hex(self.game_data_path.as_deref().unwrap_or_default().as_bytes())
        );
        let mut temp_path = None;
        let mut temp_file = None;
        for attempt in 0..100u32 {
            let candidate = parent.join(format!(
                ".aurorix-settings-{}-{attempt}.tmp",
                std::process::id()
            ));
            let mut options = OpenOptions::new();
            options.write(true).create_new(true);
            #[cfg(unix)]
            {
                use std::os::unix::fs::OpenOptionsExt;
                options.mode(0o600);
            }
            match options.open(&candidate) {
                Ok(file) => {
                    temp_path = Some(candidate);
                    temp_file = Some(file);
                    break;
                }
                Err(error) if error.kind() == std::io::ErrorKind::AlreadyExists => continue,
                Err(error) => {
                    return Err(format!("could not create temporary settings file: {error}"));
                }
            }
        }
        let candidate = temp_path
            .ok_or_else(|| "could not allocate a unique temporary settings filename".to_owned())?;
        let mut file = temp_file.expect("temporary file path and handle are created together");
        let write_result = file
            .write_all(content.as_bytes())
            .and_then(|()| file.flush())
            .and_then(|()| file.sync_all());
        drop(file);
        if let Err(error) = write_result {
            let _ = fs::remove_file(&candidate);
            return Err(format!("could not write settings file: {error}"));
        }

        if let Err(error) = crate::replace_file(&candidate, path) {
            let _ = fs::remove_file(&candidate);
            return Err(format!(
                "could not atomically update settings file: {error}"
            ));
        }
        Ok(())
    }
}

fn parse_bool(value: &str) -> Result<bool, String> {
    match value.trim() {
        "true" | "1" => Ok(true),
        "false" | "0" => Ok(false),
        _ => Err("settings boolean value is invalid".into()),
    }
}

fn bool_value(value: bool) -> &'static str {
    if value {
        "true"
    } else {
        "false"
    }
}

fn encode_hex(bytes: &[u8]) -> String {
    const HEX: &[u8; 16] = b"0123456789abcdef";
    let mut output = String::with_capacity(bytes.len() * 2);
    for byte in bytes {
        output.push(HEX[(byte >> 4) as usize] as char);
        output.push(HEX[(byte & 0x0f) as usize] as char);
    }
    output
}

fn decode_hex(value: &str) -> Option<Vec<u8>> {
    if value.len() % 2 != 0 {
        return None;
    }
    let mut output = Vec::with_capacity(value.len() / 2);
    for pair in value.as_bytes().chunks_exact(2) {
        let digit = |byte: u8| match byte {
            b'0'..=b'9' => Some(byte - b'0'),
            b'a'..=b'f' => Some(byte - b'a' + 10),
            b'A'..=b'F' => Some(byte - b'A' + 10),
            _ => None,
        };
        output.push((digit(pair[0])? << 4) | digit(pair[1])?);
    }
    Some(output)
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum CredentialStoreError {
    Unavailable,
    InvalidSecret,
}

impl std::fmt::Display for CredentialStoreError {
    fn fmt(&self, formatter: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::Unavailable => formatter.write_str(
                "the operating-system credential store is unavailable or access was denied",
            ),
            Self::InvalidSecret => {
                formatter.write_str("the credential value is empty or exceeds the size limit")
            }
        }
    }
}

pub trait CredentialBackend: Send + Sync {
    fn load(&self) -> Result<Option<String>, CredentialStoreError>;
    fn store(&self, secret: &str) -> Result<(), CredentialStoreError>;
    fn delete(&self) -> Result<bool, CredentialStoreError>;
}

#[derive(Clone, Copy, Debug, Default)]
pub struct OsCredentialBackend;

impl CredentialBackend for OsCredentialBackend {
    fn load(&self) -> Result<Option<String>, CredentialStoreError> {
        platform::load_secret()
    }

    fn store(&self, secret: &str) -> Result<(), CredentialStoreError> {
        if !valid_secret(secret) {
            return Err(CredentialStoreError::InvalidSecret);
        }
        platform::store_secret(secret)
    }

    fn delete(&self) -> Result<bool, CredentialStoreError> {
        platform::delete_secret()
    }
}

pub struct CredentialManager<B: CredentialBackend> {
    backend: B,
}

impl<B: CredentialBackend> CredentialManager<B> {
    pub fn new(backend: B) -> Self {
        Self { backend }
    }

    pub fn load_igdb_secret(&self) -> Result<Option<String>, CredentialStoreError> {
        let secret = self.backend.load()?;
        if secret
            .as_deref()
            .is_some_and(|value| !valid_secret(value))
        {
            return Err(CredentialStoreError::InvalidSecret);
        }
        Ok(secret)
    }

    pub fn save_igdb_secret(&self, secret: &str) -> Result<(), CredentialStoreError> {
        if !valid_secret(secret) {
            return Err(CredentialStoreError::InvalidSecret);
        }
        self.backend.store(secret)
    }

    pub fn clear_igdb_secret(&self) -> Result<bool, CredentialStoreError> {
        self.backend.delete()
    }
}

impl AppSettings {
    /// Imports the legacy C# AppSettings JSON into the Rust settings file. Any stored
    /// client secret is moved to the OS credential vault before the legacy file is sanitized.
    pub fn load_with_legacy<B: CredentialBackend>(
        path: &Path,
        legacy_path: Option<&Path>,
        credentials: &CredentialManager<B>,
    ) -> Result<(AppSettings, Option<String>, Option<String>), String> {
        let settings = if path.exists() {
            AppSettings::load_from_path(path)?
        } else if let Some(legacy_path) = legacy_path.filter(|path| path.is_file()) {
            import_legacy_preferences(legacy_path)?
        } else {
            AppSettings::default()
        };
        let mut credential_warning = None;

        if let Some(legacy_path) = legacy_path.filter(|legacy_path| legacy_path.is_file()) {
            let source = fs::read_to_string(legacy_path)
                .map_err(|error| format!("could not read legacy settings: {error}"))?;
            let mut root: serde_json::Value = serde_json::from_str(&source)
                .map_err(|error| format!("legacy settings are not valid JSON: {error}"))?;
            let plaintext_secret = json_string(&root, "IgdbClientSecret")
                .or_else(|| json_string(&root, "igdbClientSecret"));
            let protected_secret = json_string(&root, "ProtectedIgdbClientSecret")
                .or_else(|| json_string(&root, "protectedIgdbClientSecret"));
            if plaintext_secret.is_some() || protected_secret.is_some() {
                let existing_secret = credentials.load_igdb_secret();
                let import_result = match existing_secret {
                    Ok(Some(_)) => Ok(()),
                    Ok(None) => {
                        let imported_secret = if let Some(secret) =
                            plaintext_secret.filter(|secret| !secret.is_empty())
                        {
                            Some(secret)
                        } else if let Some(protected) =
                            protected_secret.filter(|secret| !secret.is_empty())
                        {
                            Some(unprotect_legacy_secret(&protected)?)
                        } else {
                            None
                        };
                        if let Some(secret) = imported_secret {
                            credentials.save_igdb_secret(&secret).map_err(|error| {
                            format!(
                                "could not move the legacy IGDB secret into the operating-system credential store: {error}"
                            )
                        })
                        } else {
                            Ok(())
                        }
                    }
                    Err(error) => Err(format!(
                        "could not access the operating-system credential store: {error}"
                    )),
                };
                match import_result {
                    Ok(()) => {
                        if let Some(object) = root.as_object_mut() {
                            object.remove("IgdbClientSecret");
                            object.remove("igdbClientSecret");
                            object.remove("ProtectedIgdbClientSecret");
                            object.remove("protectedIgdbClientSecret");
                        }
                        let sanitized = serde_json::to_vec_pretty(&root).map_err(|error| {
                            format!("could not sanitize legacy settings: {error}")
                        })?;
                        atomic_replace_bytes(legacy_path, &sanitized)?;
                    }
                    Err(error) => {
                        credential_warning = Some(format!(
                        "{error}. The old settings file was left unchanged so its legacy credential is not lost."
                    ));
                    }
                }
            }
        }

        if !path.exists() {
            settings.save_to_path(path)?;
        }
        let secret = match credentials.load_igdb_secret() {
            Ok(secret) => secret,
            Err(error) => {
                credential_warning.get_or_insert_with(|| error.to_string());
                None
            }
        };
        Ok((settings, secret, credential_warning))
    }
}

fn import_legacy_preferences(path: &Path) -> Result<AppSettings, String> {
    let source = fs::read_to_string(path)
        .map_err(|error| format!("could not read legacy settings: {error}"))?;
    let root: serde_json::Value = serde_json::from_str(&source)
        .map_err(|error| format!("legacy settings are not valid JSON: {error}"))?;
    let mut settings = AppSettings::default();
    if let Some(value) = json_bool(&root, "DarkMode").or_else(|| json_bool(&root, "darkMode")) {
        settings.dark_mode = value;
    }
    if let Some(value) =
        json_bool(&root, "AutoResizeCoverArt").or_else(|| json_bool(&root, "autoResizeCoverArt"))
    {
        settings.auto_resize_cover_art = value;
    }
    if let Some(value) =
        json_bool(&root, "UseCompression").or_else(|| json_bool(&root, "useCompression"))
    {
        settings.use_compression = value;
    }
    if let Some(value) =
        json_string(&root, "IgdbClientId").or_else(|| json_string(&root, "igdbClientId"))
    {
        settings.igdb_client_id = value;
    }
    Ok(settings)
}

fn json_string(root: &serde_json::Value, name: &str) -> Option<String> {
    root.get(name)
        .and_then(serde_json::Value::as_str)
        .map(str::to_owned)
}

fn json_bool(root: &serde_json::Value, name: &str) -> Option<bool> {
    root.get(name).and_then(serde_json::Value::as_bool)
}

fn atomic_replace_bytes(path: &Path, bytes: &[u8]) -> Result<(), String> {
    let parent = path
        .parent()
        .filter(|parent| !parent.as_os_str().is_empty())
        .unwrap_or_else(|| Path::new("."));
    let mut temp = None;
    for attempt in 0..100u32 {
        let candidate = parent.join(format!(
            ".aurorix-legacy-settings-{}-{attempt}.tmp",
            std::process::id()
        ));
        let mut options = OpenOptions::new();
        options.write(true).create_new(true);
        #[cfg(unix)]
        {
            use std::os::unix::fs::OpenOptionsExt;
            options.mode(0o600);
        }
        match options.open(&candidate) {
            Ok(mut file) => {
                file.write_all(bytes)
                    .and_then(|()| file.flush())
                    .and_then(|()| file.sync_all())
                    .map_err(|error| {
                        let _ = fs::remove_file(&candidate);
                        format!("could not write sanitized legacy settings: {error}")
                    })?;
                temp = Some(candidate);
                break;
            }
            Err(error) if error.kind() == std::io::ErrorKind::AlreadyExists => continue,
            Err(error) => {
                return Err(format!(
                    "could not create sanitized legacy settings: {error}"
                ));
            }
        }
    }
    let temp =
        temp.ok_or_else(|| "could not allocate a sanitized legacy settings filename".to_owned())?;
    crate::replace_file(&temp, path).map_err(|error| {
        let _ = fs::remove_file(&temp);
        format!("could not replace legacy settings: {error}")
    })
}

fn unprotect_legacy_secret(encoded: &str) -> Result<String, String> {
    let encrypted = decode_base64(encoded)
        .ok_or_else(|| "legacy protected IGDB credential is not valid Base64".to_owned())?;
    #[cfg(windows)]
    {
        use std::{ffi::c_void, ptr::null_mut};

        #[repr(C)]
        struct DataBlob {
            size: u32,
            data: *mut u8,
        }

        #[link(name = "Crypt32")]
        unsafe extern "system" {
            fn CryptUnprotectData(
                input: *const DataBlob,
                description: *mut *mut u16,
                entropy: *const DataBlob,
                reserved: *mut c_void,
                prompt: *mut c_void,
                flags: u32,
                output: *mut DataBlob,
            ) -> i32;
        }
        #[link(name = "Kernel32")]
        unsafe extern "system" {
            fn LocalFree(memory: *mut c_void) -> *mut c_void;
        }

        let mut input = encrypted;
        let input_blob = DataBlob {
            size: input.len() as u32,
            data: input.as_mut_ptr(),
        };
        let mut output = DataBlob {
            size: 0,
            data: null_mut(),
        };
        let success = unsafe {
            CryptUnprotectData(
                &input_blob,
                null_mut(),
                null_mut(),
                null_mut(),
                null_mut(),
                1,
                &mut output,
            )
        };
        if success == 0 || output.data.is_null() {
            return Err(
                "Windows could not decrypt the legacy DPAPI credential for this user.".into(),
            );
        }
        if output.size == 0 || output.size as usize > MAX_SECRET_BYTES {
            unsafe {
                LocalFree(output.data.cast());
            }
            return Err("legacy DPAPI credential is empty or exceeds the size limit".into());
        }
        let bytes =
            unsafe { std::slice::from_raw_parts(output.data, output.size as usize) }.to_vec();
        unsafe {
            LocalFree(output.data.cast());
        }
        String::from_utf8(bytes).map_err(|_| "legacy DPAPI credential is not valid UTF-8".into())
    }
    #[cfg(not(windows))]
    {
        let _ = encrypted;
        Err(
            "the legacy C# DPAPI credential can only be migrated on its original Windows user account"
                .into(),
        )
    }
}

fn decode_base64(value: &str) -> Option<Vec<u8>> {
    fn digit(byte: u8) -> Option<u8> {
        match byte {
            b'A'..=b'Z' => Some(byte - b'A'),
            b'a'..=b'z' => Some(byte - b'a' + 26),
            b'0'..=b'9' => Some(byte - b'0' + 52),
            b'+' => Some(62),
            b'/' => Some(63),
            _ => None,
        }
    }

    let bytes = value.trim().as_bytes();
    if bytes.len() > MAX_LEGACY_PROTECTED_SECRET_BYTES * 2 || bytes.len() % 4 != 0 {
        return None;
    }
    let mut decoded = Vec::with_capacity(bytes.len() / 4 * 3);
    for chunk in bytes.chunks_exact(4) {
        let a = digit(chunk[0])? as u32;
        let b = digit(chunk[1])? as u32;
        let c = if chunk[2] == b'=' {
            0
        } else {
            digit(chunk[2])? as u32
        };
        let d = if chunk[3] == b'=' {
            0
        } else {
            digit(chunk[3])? as u32
        };
        let word = (a << 18) | (b << 12) | (c << 6) | d;
        decoded.push((word >> 16) as u8);
        if chunk[2] != b'=' {
            decoded.push((word >> 8) as u8);
        }
        if chunk[3] != b'=' {
            decoded.push(word as u8);
        }
        if chunk[2] == b'=' && chunk[3] != b'=' {
            return None;
        }
    }
    Some(decoded)
}

#[cfg(windows)]
mod platform {
    use super::*;
    use std::ptr::null_mut;

    const CRED_TYPE_GENERIC: u32 = 1;
    const CRED_PERSIST_LOCAL_MACHINE: u32 = 2;
    const ERROR_NOT_FOUND: u32 = 1168;
    const TARGET: &str = "Aurorix/IGDB";

    #[repr(C)]
    struct FileTime {
        low_date_time: u32,
        high_date_time: u32,
    }

    #[repr(C)]
    struct CredentialW {
        flags: u32,
        credential_type: u32,
        target_name: *mut u16,
        comment: *mut u16,
        last_written: FileTime,
        credential_blob_size: u32,
        credential_blob: *mut u8,
        persist: u32,
        attribute_count: u32,
        attributes: *mut std::ffi::c_void,
        target_alias: *mut u16,
        user_name: *mut u16,
    }

    #[link(name = "Advapi32")]
    unsafe extern "system" {
        fn CredWriteW(credential: *const CredentialW, flags: u32) -> i32;
        fn CredReadW(
            target: *const u16,
            credential_type: u32,
            flags: u32,
            output: *mut *mut CredentialW,
        ) -> i32;
        fn CredDeleteW(target: *const u16, credential_type: u32, flags: u32) -> i32;
        fn CredFree(buffer: *mut std::ffi::c_void);
    }

    #[link(name = "Kernel32")]
    unsafe extern "system" {
        fn GetLastError() -> u32;
    }

    fn target_name() -> Vec<u16> {
        TARGET.encode_utf16().chain(std::iter::once(0)).collect()
    }

    fn account_name() -> Vec<u16> {
        IGDB_SECRET_ACCOUNT
            .encode_utf16()
            .chain(std::iter::once(0))
            .collect()
    }

    pub fn load_secret() -> Result<Option<String>, CredentialStoreError> {
        let target = target_name();
        let mut credential = null_mut();
        let result = unsafe { CredReadW(target.as_ptr(), CRED_TYPE_GENERIC, 0, &mut credential) };
        if result == 0 {
            return if unsafe { GetLastError() } == ERROR_NOT_FOUND {
                Ok(None)
            } else {
                Err(CredentialStoreError::Unavailable)
            };
        }
        let credential_ref = unsafe { &*credential };
        let size = credential_ref.credential_blob_size as usize;
        if size == 0 || size > MAX_SECRET_BYTES || credential_ref.credential_blob.is_null() {
            unsafe { CredFree(credential.cast()) };
            return Err(CredentialStoreError::InvalidSecret);
        }
        let bytes = unsafe {
            std::slice::from_raw_parts(credential_ref.credential_blob, size)
        }
        .to_vec();
        unsafe { CredFree(credential.cast()) };
        let secret = String::from_utf8(bytes).map_err(|_| CredentialStoreError::Unavailable)?;
        Ok(Some(secret))
    }

    pub fn store_secret(secret: &str) -> Result<(), CredentialStoreError> {
        let mut target = target_name();
        let mut account = account_name();
        let mut blob = secret.as_bytes().to_vec();
        let credential = CredentialW {
            flags: 0,
            credential_type: CRED_TYPE_GENERIC,
            target_name: target.as_mut_ptr(),
            comment: null_mut(),
            last_written: FileTime {
                low_date_time: 0,
                high_date_time: 0,
            },
            credential_blob_size: blob.len() as u32,
            credential_blob: blob.as_mut_ptr(),
            persist: CRED_PERSIST_LOCAL_MACHINE,
            attribute_count: 0,
            attributes: null_mut(),
            target_alias: null_mut(),
            user_name: account.as_mut_ptr(),
        };
        let result = unsafe { CredWriteW(&credential, 0) };
        if result == 0 {
            return Err(CredentialStoreError::Unavailable);
        }
        Ok(())
    }

    pub fn delete_secret() -> Result<bool, CredentialStoreError> {
        let target = target_name();
        let result = unsafe { CredDeleteW(target.as_ptr(), CRED_TYPE_GENERIC, 0) };
        if result != 0 {
            Ok(true)
        } else if unsafe { GetLastError() } == ERROR_NOT_FOUND {
            Ok(false)
        } else {
            Err(CredentialStoreError::Unavailable)
        }
    }
}

#[cfg(target_os = "macos")]
mod platform {
    use super::*;
    use std::{ffi::c_void, ptr::null_mut};

    type Status = i32;
    type KeychainRef = *mut c_void;
    type KeychainItemRef = *mut c_void;

    const ERR_SEC_SUCCESS: Status = 0;
    const ERR_SEC_ITEM_NOT_FOUND: Status = -25300;

    #[link(name = "Security", kind = "framework")]
    extern "C" {
        fn SecKeychainAddGenericPassword(
            keychain: KeychainRef,
            service_length: u32,
            service_name: *const i8,
            account_length: u32,
            account_name: *const i8,
            password_length: u32,
            password_data: *const c_void,
            item_ref: *mut KeychainItemRef,
        ) -> Status;
        fn SecKeychainFindGenericPassword(
            keychain: KeychainRef,
            service_length: u32,
            service_name: *const i8,
            account_length: u32,
            account_name: *const i8,
            password_length: *mut u32,
            password_data: *mut *mut c_void,
            item_ref: *mut KeychainItemRef,
        ) -> Status;
        fn SecKeychainItemDelete(item_ref: KeychainItemRef) -> Status;
        fn SecKeychainItemModifyAttributesAndData(
            item_ref: KeychainItemRef,
            attributes: *const c_void,
            password_length: u32,
            password_data: *const c_void,
        ) -> Status;
        fn SecKeychainItemFreeContent(attributes: *mut c_void, data: *mut c_void) -> Status;
    }

    #[link(name = "CoreFoundation", kind = "framework")]
    extern "C" {
        fn CFRelease(value: *const c_void);
    }

    fn service() -> &'static [u8] {
        b"Aurorix\0"
    }

    fn account() -> &'static [u8] {
        IGDB_SECRET_ACCOUNT.as_bytes()
    }

    pub fn load_secret() -> Result<Option<String>, CredentialStoreError> {
        let mut length = 0;
        let mut data = null_mut();
        let mut item = null_mut();
        let service = service();
        let account = account();
        let status = unsafe {
            SecKeychainFindGenericPassword(
                null_mut(),
                (service.len() - 1) as u32,
                service.as_ptr().cast(),
                account.len() as u32,
                account.as_ptr().cast(),
                &mut length,
                &mut data,
                &mut item,
            )
        };
        if status == ERR_SEC_ITEM_NOT_FOUND {
            return Ok(None);
        }
        if status != ERR_SEC_SUCCESS {
            return Err(CredentialStoreError::Unavailable);
        }
        if length > 0 && data.is_null() {
            if !item.is_null() {
                unsafe { CFRelease(item) };
            }
            return Err(CredentialStoreError::Unavailable);
        }
        if length as usize > MAX_SECRET_BYTES {
            unsafe {
                SecKeychainItemFreeContent(null_mut(), data);
                if !item.is_null() {
                    CFRelease(item);
                }
            }
            return Err(CredentialStoreError::InvalidSecret);
        }
        let bytes = if length == 0 {
            Vec::new()
        } else {
            unsafe { std::slice::from_raw_parts(data.cast::<u8>(), length as usize) }.to_vec()
        };
        unsafe {
            SecKeychainItemFreeContent(null_mut(), data);
            if !item.is_null() {
                CFRelease(item);
            }
        }
        let secret = String::from_utf8(bytes).map_err(|_| CredentialStoreError::Unavailable)?;
        Ok(Some(secret))
    }

    pub fn store_secret(secret: &str) -> Result<(), CredentialStoreError> {
        let service = service();
        let account = account();
        let mut item = null_mut();
        let find_status = unsafe {
            SecKeychainFindGenericPassword(
                null_mut(),
                (service.len() - 1) as u32,
                service.as_ptr().cast(),
                account.len() as u32,
                account.as_ptr().cast(),
                null_mut(),
                null_mut(),
                &mut item,
            )
        };
        if find_status == ERR_SEC_SUCCESS {
            let status = unsafe {
                SecKeychainItemModifyAttributesAndData(
                    item,
                    null_mut(),
                    secret.len() as u32,
                    secret.as_ptr().cast(),
                )
            };
            unsafe {
                if !item.is_null() {
                    CFRelease(item);
                }
            }
            return if status == ERR_SEC_SUCCESS {
                Ok(())
            } else {
                Err(CredentialStoreError::Unavailable)
            };
        }
        if find_status != ERR_SEC_ITEM_NOT_FOUND {
            return Err(CredentialStoreError::Unavailable);
        }

        let status = unsafe {
            SecKeychainAddGenericPassword(
                null_mut(),
                (service.len() - 1) as u32,
                service.as_ptr().cast(),
                account.len() as u32,
                account.as_ptr().cast(),
                secret.len() as u32,
                secret.as_ptr().cast(),
                &mut item,
            )
        };
        if status != ERR_SEC_SUCCESS {
            return Err(CredentialStoreError::Unavailable);
        }
        unsafe {
            if !item.is_null() {
                CFRelease(item);
            }
        }
        Ok(())
    }

    pub fn delete_secret() -> Result<bool, CredentialStoreError> {
        let service = service();
        let account = account();
        let mut item = null_mut();
        let status = unsafe {
            SecKeychainFindGenericPassword(
                null_mut(),
                (service.len() - 1) as u32,
                service.as_ptr().cast(),
                account.len() as u32,
                account.as_ptr().cast(),
                null_mut(),
                null_mut(),
                &mut item,
            )
        };
        if status == ERR_SEC_ITEM_NOT_FOUND {
            return Ok(false);
        }
        if status != ERR_SEC_SUCCESS {
            return Err(CredentialStoreError::Unavailable);
        }
        let deleted = unsafe { SecKeychainItemDelete(item) };
        unsafe {
            if !item.is_null() {
                CFRelease(item);
            }
        }
        if deleted == ERR_SEC_SUCCESS {
            Ok(true)
        } else {
            Err(CredentialStoreError::Unavailable)
        }
    }
}

#[cfg(target_os = "linux")]
mod platform {
    use super::*;

    fn base_command() -> Command {
        let mut command = Command::new("secret-tool");
        command
            .arg("service")
            .arg(SERVICE_NAME)
            .arg("account")
            .arg(IGDB_SECRET_ACCOUNT);
        command
    }

    pub fn load_secret() -> Result<Option<String>, CredentialStoreError> {
        let output = base_command()
            .arg("lookup")
            .output()
            .map_err(|_| CredentialStoreError::Unavailable)?;
        if !output.status.success() {
            let error = String::from_utf8_lossy(&output.stderr).to_ascii_lowercase();
            if error.contains("no such secret") || error.contains("no matching secret") {
                return Ok(None);
            }
            return Err(CredentialStoreError::Unavailable);
        }
        let value =
            String::from_utf8(output.stdout).map_err(|_| CredentialStoreError::Unavailable)?;
        let value = value.trim_end_matches(['\r', '\n']).to_owned();
        Ok((!value.is_empty()).then_some(value))
    }

    pub fn store_secret(secret: &str) -> Result<(), CredentialStoreError> {
        let mut child = base_command()
            .arg("store")
            .arg("--label=Aurorix IGDB credentials")
            .stdin(Stdio::piped())
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .spawn()
            .map_err(|_| CredentialStoreError::Unavailable)?;
        if let Some(mut input) = child.stdin.take() {
            input
                .write_all(secret.as_bytes())
                .and_then(|()| input.write_all(b"\n"))
                .map_err(|_| CredentialStoreError::Unavailable)?;
        }
        let status = child
            .wait()
            .map_err(|_| CredentialStoreError::Unavailable)?;
        if status.success() {
            Ok(())
        } else {
            Err(CredentialStoreError::Unavailable)
        }
    }

    pub fn delete_secret() -> Result<bool, CredentialStoreError> {
        let output = base_command()
            .arg("clear")
            .output()
            .map_err(|_| CredentialStoreError::Unavailable)?;
        if output.status.success() {
            return Ok(true);
        }
        let error = String::from_utf8_lossy(&output.stderr).to_ascii_lowercase();
        if error.contains("no such secret") || error.contains("no matching secret") {
            Ok(false)
        } else {
            Err(CredentialStoreError::Unavailable)
        }
    }
}

#[cfg(not(any(windows, target_os = "macos", target_os = "linux")))]
mod platform {
    use super::*;

    pub fn load_secret() -> Result<Option<String>, CredentialStoreError> {
        Err(CredentialStoreError::Unavailable)
    }

    pub fn store_secret(_secret: &str) -> Result<(), CredentialStoreError> {
        Err(CredentialStoreError::Unavailable)
    }

    pub fn delete_secret() -> Result<bool, CredentialStoreError> {
        Err(CredentialStoreError::Unavailable)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::Mutex;

    #[derive(Default)]
    struct MemoryCredentialBackend {
        value: Mutex<Option<String>>,
        fail: Mutex<bool>,
    }

    impl CredentialBackend for MemoryCredentialBackend {
        fn load(&self) -> Result<Option<String>, CredentialStoreError> {
            if *self.fail.lock().unwrap() {
                return Err(CredentialStoreError::Unavailable);
            }
            Ok(self.value.lock().unwrap().clone())
        }

        fn store(&self, secret: &str) -> Result<(), CredentialStoreError> {
            if *self.fail.lock().unwrap() {
                return Err(CredentialStoreError::Unavailable);
            }
            *self.value.lock().unwrap() = Some(secret.to_owned());
            Ok(())
        }

        fn delete(&self) -> Result<bool, CredentialStoreError> {
            if *self.fail.lock().unwrap() {
                return Err(CredentialStoreError::Unavailable);
            }
            Ok(self.value.lock().unwrap().take().is_some())
        }
    }

    #[test]
    fn settings_round_trip_without_any_secret_field() {
        let root = std::env::temp_dir().join(format!(
            "aurorix-app-settings-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        fs::create_dir_all(&root).unwrap();
        let path = root.join("settings.conf");
        let settings = AppSettings {
            dark_mode: false,
            auto_resize_cover_art: false,
            use_compression: false,
            igdb_client_id: "public-client-id".into(),
            game_data_path: Some("D:\\Games\\GameData".into()),
        };

        settings.save_to_path(&path).unwrap();
        let saved = fs::read_to_string(&path).unwrap();
        assert!(!saved.contains("client-secret"));
        assert!(!saved.contains("secret-value"));
        assert_eq!(AppSettings::load_from_path(&path).unwrap(), settings);

        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn missing_settings_use_defaults_and_corrupt_settings_are_rejected() {
        let missing =
            std::env::temp_dir().join(format!("aurorix-missing-settings-{}", std::process::id()));
        assert_eq!(
            AppSettings::load_from_path(&missing).unwrap(),
            AppSettings::default()
        );

        let corrupt =
            std::env::temp_dir().join(format!("aurorix-corrupt-settings-{}", std::process::id()));
        fs::write(&corrupt, "version=invalid\n").unwrap();
        assert!(AppSettings::load_from_path(&corrupt).is_err());
        let _ = fs::remove_file(corrupt);
    }

    #[test]
    fn credential_manager_reads_writes_and_deletes_without_plaintext_persistence() {
        let backend = MemoryCredentialBackend::default();
        let manager = CredentialManager::new(backend);

        assert_eq!(manager.load_igdb_secret().unwrap(), None);
        manager.save_igdb_secret("provider-secret-value").unwrap();
        assert_eq!(
            manager.load_igdb_secret().unwrap().as_deref(),
            Some("provider-secret-value")
        );
        assert!(manager.clear_igdb_secret().unwrap());
        assert_eq!(manager.load_igdb_secret().unwrap(), None);
    }

    #[test]
    fn credential_store_failures_are_generic_and_do_not_expose_secret_values() {
        let backend = MemoryCredentialBackend::default();
        *backend.fail.lock().unwrap() = true;
        let manager = CredentialManager::new(backend);
        let secret = "never-log-this-secret";

        assert_eq!(
            manager.save_igdb_secret(secret).unwrap_err(),
            CredentialStoreError::Unavailable
        );
        assert!(!manager
            .save_igdb_secret(secret)
            .unwrap_err()
            .to_string()
            .contains(secret));
        assert_eq!(
            manager.load_igdb_secret().unwrap_err(),
            CredentialStoreError::Unavailable
        );
        assert_eq!(
            manager.clear_igdb_secret().unwrap_err(),
            CredentialStoreError::Unavailable
        );
    }

    #[test]
    fn settings_defaults_match_the_csharp_app_defaults() {
        let settings = AppSettings::default();
        assert!(!settings.dark_mode);
        assert!(settings.auto_resize_cover_art);
        assert!(settings.use_compression);
        assert!(settings.igdb_client_id.is_empty());
    }

    #[test]
    fn legacy_csharp_preferences_and_plaintext_secret_are_migrated_and_sanitized() {
        let root = std::env::temp_dir().join(format!(
            "aurorix-legacy-settings-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        fs::create_dir_all(&root).unwrap();
        let current = root.join("settings.conf");
        let legacy = root.join("settings.json");
        let secret = "legacy-secret-that-must-not-remain-on-disk";
        fs::write(
            &legacy,
            format!(
                "{{\"DarkMode\":true,\"AutoResizeCoverArt\":false,\"UseCompression\":false,\"IgdbClientId\":\"old-client-id\",\"IgdbClientSecret\":\"{secret}\"}}"
            ),
        )
        .unwrap();

        let backend = MemoryCredentialBackend::default();
        let manager = CredentialManager::new(backend);
        let (settings, loaded_secret, warning) =
            AppSettings::load_with_legacy(&current, Some(&legacy), &manager).unwrap();
        assert!(warning.is_none());

        assert!(settings.dark_mode);
        assert!(!settings.auto_resize_cover_art);
        assert!(!settings.use_compression);
        assert_eq!(settings.igdb_client_id, "old-client-id");
        assert_eq!(loaded_secret.as_deref(), Some(secret));
        assert!(!fs::read_to_string(&current).unwrap().contains(secret));
        let sanitized_legacy = fs::read_to_string(&legacy).unwrap();
        assert!(!sanitized_legacy.contains(secret));
        assert!(!sanitized_legacy.contains("IgdbClientSecret"));
        assert!(!sanitized_legacy.contains("ProtectedIgdbClientSecret"));

        let (reloaded, saved_secret, warning) =
            AppSettings::load_with_legacy(&current, Some(&legacy), &manager).unwrap();
        assert!(warning.is_none());
        assert_eq!(reloaded, settings);
        assert_eq!(saved_secret.as_deref(), Some(secret));

        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn credential_store_failure_leaves_legacy_plaintext_for_safe_retry() {
        let root = std::env::temp_dir().join(format!(
            "aurorix-legacy-failed-migration-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        fs::create_dir_all(&root).unwrap();
        let current = root.join("settings.conf");
        let legacy = root.join("settings.json");
        let secret = "legacy-secret-stays-until-vault-works";
        fs::write(&legacy, format!("{{\"IgdbClientSecret\":\"{secret}\"}}")).unwrap();

        let backend = MemoryCredentialBackend::default();
        *backend.fail.lock().unwrap() = true;
        let manager = CredentialManager::new(backend);

        let (settings, loaded_secret, warning) =
            AppSettings::load_with_legacy(&current, Some(&legacy), &manager).unwrap();

        assert_eq!(settings, AppSettings::default());
        assert_eq!(loaded_secret, None);
        assert!(warning
            .as_deref()
            .is_some_and(|warning| warning.contains("left unchanged")));
        assert!(fs::read_to_string(&legacy).unwrap().contains(secret));
        assert!(current.exists());
        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn base64_decoder_accepts_dpapi_payload_encoding_and_rejects_bad_padding() {
        assert_eq!(
            decode_base64("AQIDBA==").as_deref(),
            Some(&[1, 2, 3, 4][..])
        );
        assert_eq!(decode_base64(""), Some(Vec::new()));
        assert!(decode_base64("not-base64!").is_none());
        assert!(decode_base64("AQ=Z").is_none());
        assert!(
            decode_base64(&"A".repeat(MAX_LEGACY_PROTECTED_SECRET_BYTES * 2 + 4)).is_none()
        );
        assert!(decode_base64("AQIDB").is_none());
    }

    #[cfg(unix)]
    #[test]
    fn settings_files_and_directory_are_private_to_the_current_user() {
        use std::os::unix::fs::PermissionsExt;

        let root = std::env::temp_dir().join(format!(
            "aurorix-settings-permissions-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        let path = root.join("Aurorix").join("settings.conf");
        AppSettings::default().save_to_path(&path).unwrap();

        assert_eq!(
            fs::metadata(path.parent().unwrap())
                .unwrap()
                .permissions()
                .mode()
                & 0o777,
            0o700
        );
        assert_eq!(
            fs::metadata(&path).unwrap().permissions().mode() & 0o777,
            0o600
        );

        fs::remove_dir_all(root).unwrap();
    }

    #[test]
    fn credential_manager_rejects_invalid_loaded_secrets() {
        for secret in [
            String::new(),
            "x".repeat(MAX_SECRET_BYTES + 1),
            "line\nbreak".to_owned(),
        ] {
            let backend = MemoryCredentialBackend::default();
            *backend.value.lock().unwrap() = Some(secret);
            let manager = CredentialManager::new(backend);
            assert_eq!(
                manager.load_igdb_secret().unwrap_err(),
                CredentialStoreError::InvalidSecret
            );
        }
    }

    #[test]
    fn credential_manager_rejects_empty_and_oversized_secrets() {
        let manager = CredentialManager::new(MemoryCredentialBackend::default());
        assert_eq!(
            manager.save_igdb_secret("").unwrap_err(),
            CredentialStoreError::InvalidSecret
        );
        assert_eq!(
            manager
                .save_igdb_secret(&"x".repeat(MAX_SECRET_BYTES + 1))
                .unwrap_err(),
            CredentialStoreError::InvalidSecret
        );
    }
}
