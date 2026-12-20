#![forbid(unsafe_code)]

mod asset_file;
mod bytes;
pub mod database;
pub mod online;
mod error;
pub mod texture;

pub use asset_file::{AssetFile, AssetSlot, TextureDescriptor, ASSET_HEADER_SIZE, ASSET_SLOT_COUNT};
pub use error::{AssetError, Result};
pub use texture::{Compression, DecodeError, EncodeError, EncodedTexture, TextureFormat, TextureHeader, decode, encode};
