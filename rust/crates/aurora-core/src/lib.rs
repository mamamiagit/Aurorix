//! Safe reader and writer for Aurora Xbox 360 .asset containers.
mod asset_file;
mod endian;
mod error;

pub use asset_file::{AssetFile, AssetSlot, TextureDescriptor, ASSET_HEADER_SIZE, ASSET_SLOT_COUNT};
pub use error::{AssetError, Result};
