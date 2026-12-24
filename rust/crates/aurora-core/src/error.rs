use thiserror::Error;

#[derive(Debug, Error)]
pub enum AssetError {
    #[error("Online provider error: {0}")]
    Online(String),
    #[error("Texture error: {0}")]
    Texture(String),
    #[error("image dimensions {width}x{height} exceed the supported {max}x{max} limit")]
    ImageDimensionsTooLarge { width: u32, height: u32, max: u32 },
    #[error("image decode failed: {0}")]
    ImageDecode(String),
    #[error("image dimensions {width}x{height} exceed the supported {max_pixels}-pixel limit")]
    ImagePixelCountTooLarge {
        width: u32,
        height: u32,
        max_pixels: u64,
    },
    #[error("encoded image size {size} bytes exceeds the supported {max_bytes}-byte limit")]
    ImageFileTooLarge { size: u64, max_bytes: u64 },
    #[error("SQLite error: {0}")]
    Database(String),
    #[error("I/O error: {0}")]
    Io(#[from] std::io::Error),
    #[error("invalid Aurora asset magic: expected RXEA")]
    InvalidMagic,
    #[error("unsupported Aurora asset version {0}; version 1 is supported")]
    UnsupportedVersion(u32),
    #[error("asset header is truncated: expected at least {expected} bytes, found {actual}")]
    TruncatedHeader { expected: usize, actual: usize },
    #[error("asset image-data length exceeds the available file data")]
    TruncatedImageData,
    #[error("invalid slot index {0}; valid indices are 0..25")]
    InvalidSlot(usize),
    #[error("image data range for slot {slot} is outside the data section")]
    InvalidImageRange { slot: usize },
    #[error("replacement data is too large for the asset format")]
    DataTooLarge,
}

pub type Result<T> = std::result::Result<T, AssetError>;
