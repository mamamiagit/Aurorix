#![forbid(unsafe_code)]

mod asset_file;
mod bytes;
pub mod database;
pub mod game_data;
mod error;
pub mod image_input;
pub mod online;
pub mod texture;

pub use asset_file::{
    AssetFile, AssetSlot, TextureDescriptor, ASSET_HEADER_SIZE, ASSET_SLOT_COUNT,
};
pub use error::{AssetError, Result};
pub use texture::{
    decode, encode, Compression, DecodeError, EncodeError, EncodedTexture, TextureFormat,
    TextureHeader,
};
