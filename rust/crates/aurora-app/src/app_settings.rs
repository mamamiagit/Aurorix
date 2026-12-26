//! Persistent non-secret preferences and OS-backed provider credential storage.
use std::{
    fs::{self, OpenOptions},
    io::{Read, Write},
    path::{Path, PathBuf},
    process::{Command, Stdio},
};

const SETTINGS_VERSION: u32 = 1;
const SERVICE_NAME: &str = "Aurorix";
const IGDB_SECRET_ACCOUNT: &str = "provider/igdb/client-secret";
const MAX_SECRET_BYTES: usize = 32 * 1024;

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
        file.read_to_string(&mut content)
            .map_err(|error| format!("settings file is not valid UTF-8 or could not be read: {error}"))?;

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
                    settings.igdb_client_id = decode_hex(value.trim())
                        .ok_or_else(|| "stored IGDB Client ID is malformed".to_owned())?;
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
            fs::set_permissions(parent, fs::Permissions::from_mode(0o700))
                .map_err(|error| format!("could not protect settings folder permissions: {error}"))?;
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
            match options.open(&candidate)
            {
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
        let candidate = temp_path.ok_or_else(|| {
            "could not allocate a unique temporary settings filename".to_owned()
        })?;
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
            return Err(format!("could not atomically update settings file: {error}"));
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
    if value { "true" } else { "false" }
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
        if secret.is_empty() || secret.len() > MAX_SECRET_BYTES {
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
        self.backend.load()
    }

    pub fn save_igdb_secret(&self, secret: &str) -> Result<(), CredentialStoreError> {
        self.backend.store(secret)
    }

    pub fn clear_igdb_secret(&self) -> Result<bool, CredentialStoreError> {
        self.backend.delete()
    }
}

#[cfg(windows)]
mod platform {
    use super::*;
    use std::sync::Mutex;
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
        fn CredReadW(target: *const u16, credential_type: u32, flags: u32, output: *mut *mut CredentialW) -> i32;
        fn CredDeleteW(target: *const u16, credential_type: u32, flags: u32) -> i32;
        fn CredFree(buffer: *mut std::ffi::c_void);
        fn GetLastError() -> u32;
    }

    fn target_name() -> Vec<u16> {
        TARGET.encode_utf16().chain(std::iter::once(0)).collect()
    }

    fn account_name() -> Vec<u16> {
        IGDB_SECRET_ACCOUNT.encode_utf16().chain(std::iter::once(0)).collect()
    }

    pub fn load_secret() -> Result<Option<String>, CredentialStoreError> {
        let target = target_name();
        let mut credential = null_mut();
        let result = unsafe {
            CredReadW(
                target.as_ptr(),
                CRED_TYPE_GENERIC,
                0,
                &mut credential,
            )
        };
        if result == 0 {
            return if unsafe { GetLastError() } == ERROR_NOT_FOUND {
                Ok(None)
            } else {
                Err(CredentialStoreError::Unavailable)
            };
        }
        let credential_ref = unsafe { &*credential };
        let bytes = unsafe {
            std::slice::from_raw_parts(
                credential_ref.credential_blob,
                credential_ref.credential_blob_size as usize,
            )
        }
        .to_vec();
        unsafe { CredFree(credential.cast()) };
        let secret = String::from_utf8(bytes)
            .map_err(|_| CredentialStoreError::Unavailable)?;
        Ok(Some(secret))
    }

    pub fn store_secret(secret: &str) -> Result<(), CredentialStoreError> {
        let target = target_name();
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
    use std::{ffi::c_void, ptr::{null, null_mut}};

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
        let bytes = unsafe { std::slice::from_raw_parts(data.cast::<u8>(), length as usize) };
        let secret = String::from_utf8(bytes.to_vec())
            .map_err(|_| CredentialStoreError::Unavailable)?;
        unsafe {
            SecKeychainItemFreeContent(null_mut(), data);
            if !item.is_null() {
                CFRelease(item);
            }
        }
        Ok(Some(secret))
    }

    pub fn store_secret(secret: &str) -> Result<(), CredentialStoreError> {
        match delete_secret() {
            Ok(_) => {}
            Err(error) => return Err(error),
        }
        let service = service();
        let account = account();
        let mut item = null_mut();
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
        command.arg("service").arg(SERVICE_NAME).arg("account").arg(IGDB_SECRET_ACCOUNT);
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
        let value = String::from_utf8(output.stdout)
            .map_err(|_| CredentialStoreError::Unavailable)?;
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
        let status = child.wait().map_err(|_| CredentialStoreError::Unavailable)?;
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
        let path = std::env::temp_dir().join(format!(
            "aurorix-app-settings-{}-{}.conf",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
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

        let _ = fs::remove_file(path);
    }

    #[test]
    fn missing_settings_use_defaults_and_corrupt_settings_are_rejected() {
        let missing = std::env::temp_dir().join(format!(
            "aurorix-missing-settings-{}",
            std::process::id()
        ));
        assert_eq!(AppSettings::load_from_path(&missing).unwrap(), AppSettings::default());

        let corrupt = std::env::temp_dir().join(format!(
            "aurorix-corrupt-settings-{}",
            std::process::id()
        ));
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
        assert!(!manager.save_igdb_secret(secret).unwrap_err().to_string().contains(secret));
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
