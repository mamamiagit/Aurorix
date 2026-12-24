use std::{io::Cursor, path::Path};

use image::{DynamicImage, ImageReader};

use crate::{AssetError, Result};

pub const MAX_ARTWORK_IMAGE_DIMENSION: u32 = 8192;
pub const MAX_ARTWORK_IMAGE_PIXELS: u64 = 32 * 1024 * 1024;

/// Reads image dimensions from the file header before decoding pixel data.
pub fn decode_image_path(path: &Path) -> Result<DynamicImage> {
    let reader = ImageReader::open(path)
        .and_then(ImageReader::with_guessed_format)
        .map_err(|error| AssetError::ImageDecode(error.to_string()))?;
    let (width, height) = reader
        .into_dimensions()
        .map_err(|error| AssetError::ImageDecode(error.to_string()))?;
    validate_dimensions(width, height)?;

    image::open(path).map_err(|error| AssetError::ImageDecode(error.to_string()))
}

/// Reads image dimensions from the encoded header before allocating decoded pixels.
pub fn decode_image_bytes(bytes: &[u8]) -> Result<DynamicImage> {
    let reader = ImageReader::new(Cursor::new(bytes))
        .with_guessed_format()
        .map_err(|error| AssetError::ImageDecode(error.to_string()))?;
    let (width, height) = reader
        .into_dimensions()
        .map_err(|error| AssetError::ImageDecode(error.to_string()))?;
    validate_dimensions(width, height)?;

    image::load_from_memory(bytes).map_err(|error| AssetError::ImageDecode(error.to_string()))
}

fn validate_dimensions(width: u32, height: u32) -> Result<()> {
    if width == 0 || height == 0 {
        return Err(AssetError::ImageDecode("image dimensions are empty".into()));
    }
    if width > MAX_ARTWORK_IMAGE_DIMENSION || height > MAX_ARTWORK_IMAGE_DIMENSION {
        return Err(AssetError::ImageDimensionsTooLarge {
            width,
            height,
            max: MAX_ARTWORK_IMAGE_DIMENSION,
        });
    }
    let pixels = u64::from(width) * u64::from(height);
    if pixels > MAX_ARTWORK_IMAGE_PIXELS {
        return Err(AssetError::ImagePixelCountTooLarge {
            width,
            height,
            max_pixels: MAX_ARTWORK_IMAGE_PIXELS,
        });
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use image::{ImageFormat, RgbaImage};
    use std::time::{SystemTime, UNIX_EPOCH};

    fn png_bytes(width: u32, height: u32) -> Vec<u8> {
        let image = DynamicImage::ImageRgba8(RgbaImage::new(width, height));
        let mut output = Cursor::new(Vec::new());
        image.write_to(&mut output, ImageFormat::Png).unwrap();
        output.into_inner()
    }

    #[test]
    fn decodes_small_image_bytes() {
        let bytes = png_bytes(4, 3);
        let decoded = decode_image_bytes(&bytes).unwrap();
        assert_eq!((decoded.width(), decoded.height()), (4, 3));
    }

    #[test]
    fn rejects_oversized_image_bytes_before_decode() {
        let bytes = png_bytes(MAX_ARTWORK_IMAGE_DIMENSION + 1, 1);
        assert!(matches!(
            decode_image_bytes(&bytes),
            Err(AssetError::ImageDimensionsTooLarge { width, height: 1, max: MAX_ARTWORK_IMAGE_DIMENSION })
                if width == MAX_ARTWORK_IMAGE_DIMENSION + 1
        ));
    }

    #[test]
    fn rejects_oversized_image_path_before_decode() {
        let bytes = png_bytes(1, MAX_ARTWORK_IMAGE_DIMENSION + 1);
        let nonce = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .unwrap()
            .as_nanos();
        let path = std::env::temp_dir().join(format!(
            "aurorix-image-limit-{}-{nonce}.png",
            std::process::id()
        ));
        std::fs::write(&path, bytes).unwrap();

        let result = decode_image_path(&path);
        let _ = std::fs::remove_file(&path);

        assert!(matches!(
            result,
            Err(AssetError::ImageDimensionsTooLarge { width: 1, height, max: MAX_ARTWORK_IMAGE_DIMENSION })
                if height == MAX_ARTWORK_IMAGE_DIMENSION + 1
        ));
    }

    #[test]
    fn rejects_images_with_excessive_pixel_counts_before_decode() {
        assert!(matches!(
            validate_dimensions(8192, 4097),
            Err(AssetError::ImagePixelCountTooLarge {
                width: 8192,
                height: 4097,
                max_pixels: MAX_ARTWORK_IMAGE_PIXELS,
            })
        ));
    }

    #[test]
    fn rejects_invalid_image_bytes() {
        assert!(matches!(
            decode_image_bytes(b"not an image"),
            Err(AssetError::ImageDecode(_))
        ));
    }
}
