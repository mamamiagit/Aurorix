#![forbid(unsafe_code)]

mod asset_file;
mod bytes;
pub mod database;
mod error;
pub mod game_data;
pub mod image_input;
pub mod online;
pub mod original_xbox;
pub mod texture;

pub use asset_file::{
    AssetFile, AssetSlot, TextureDescriptor, ASSET_HEADER_SIZE, ASSET_SLOT_COUNT,
};
pub use error::{AssetError, Result};
pub use texture::{
    decode, encode, Compression, DecodeError, EncodeError, EncodedTexture, TextureFormat,
    TextureHeader,
};
