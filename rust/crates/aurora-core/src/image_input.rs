use std::{
    fs::File,
    io::{Cursor, Read},
    path::Path,
};

use image::{imageops::FilterType, DynamicImage, ImageReader, Rgba, RgbaImage};

use crate::{AssetError, Result};

pub const MAX_ARTWORK_IMAGE_DIMENSION: u32 = 8192;
pub const MAX_ARTWORK_IMAGE_PIXELS: u64 = 32 * 1024 * 1024;
pub const MAX_ARTWORK_IMAGE_BYTES: u64 = 128 * 1024 * 1024;

pub const AURORA_COVER_WIDTH: u32 = 900;
pub const AURORA_COVER_HEIGHT: u32 = 600;

const SUPPORTED_IMAGE_EXTENSIONS: &[&str] = &["png", "jpg", "jpeg", "bmp", "webp", "gif"];

/// Mirrors C# ImageIO.IsSupportedImageFile. Decoding itself is based on file content,
/// not the extension, so this should be used for file-picker/drop validation only.
pub fn is_supported_image_file(path: &Path) -> bool {
    path.extension()
        .and_then(|extension| extension.to_str())
        .is_some_and(|extension| {
            SUPPORTED_IMAGE_EXTENSIONS
                .iter()
                .any(|supported| extension.eq_ignore_ascii_case(supported))
        })
}

/// Resizes a cover image to the requested canvas while preserving its aspect ratio.
/// The source is centered on a transparent background, matching C# ImageIO.ResizeToFit.
/// Catmull-Rom is used as the Rust image crate's high-quality bicubic-style filter.
pub fn resize_cover_to_fit(
    source: &RgbaImage,
    target_width: u32,
    target_height: u32,
) -> Result<RgbaImage> {
    if source.width() == 0 || source.height() == 0 || target_width == 0 || target_height == 0 {
        return Err(AssetError::ImageDecode(
            "cover resize requires non-zero source and target dimensions".into(),
        ));
    }
    let scale = (f64::from(target_width) / f64::from(source.width()))
        .min(f64::from(target_height) / f64::from(source.height()));
    let new_width = (f64::from(source.width()) * scale)
        .round()
        .clamp(1.0, f64::from(target_width)) as u32;
    let new_height = (f64::from(source.height()) * scale)
        .round()
        .clamp(1.0, f64::from(target_height)) as u32;
    let resized = image::imageops::resize(source, new_width, new_height, FilterType::CatmullRom);
    let mut canvas = RgbaImage::from_pixel(target_width, target_height, Rgba([0, 0, 0, 0]));
    let x = i64::from((target_width - new_width) / 2);
    let y = i64::from((target_height - new_height) / 2);
    image::imageops::overlay(&mut canvas, &resized, x, y);
    Ok(canvas)
}

/// Reads image dimensions from the file header before decoding pixel data.
pub fn decode_image_path(path: &Path) -> Result<DynamicImage> {
    let file = File::open(path).map_err(AssetError::from)?;
    let file_size = file.metadata().map_err(AssetError::from)?.len();
    validate_encoded_size(file_size)?;

    // Read once and validate/decode the same bytes. This avoids reopening a path after checking
    // its dimensions, which could otherwise permit a file-replacement race.
    let mut bytes = Vec::with_capacity(file_size as usize);
    file.take(MAX_ARTWORK_IMAGE_BYTES + 1)
        .read_to_end(&mut bytes)
        .map_err(AssetError::from)?;
    validate_encoded_size(bytes.len() as u64)?;
    decode_image_bytes(&bytes)
}

/// Reads image dimensions from the encoded header before allocating decoded pixels.
pub fn decode_image_bytes(bytes: &[u8]) -> Result<DynamicImage> {
    validate_encoded_size(bytes.len() as u64)?;
    let reader = ImageReader::new(Cursor::new(bytes))
        .with_guessed_format()
        .map_err(|error| AssetError::ImageDecode(error.to_string()))?;
    let (width, height) = reader
        .into_dimensions()
        .map_err(|error| AssetError::ImageDecode(error.to_string()))?;
    validate_dimensions(width, height)?;

    image::load_from_memory(bytes).map_err(|error| AssetError::ImageDecode(error.to_string()))
}

fn validate_encoded_size(size: u64) -> Result<()> {
    if size > MAX_ARTWORK_IMAGE_BYTES {
        return Err(AssetError::ImageFileTooLarge {
            size,
            max_bytes: MAX_ARTWORK_IMAGE_BYTES,
        });
    }
    Ok(())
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
    use image::{DynamicImage, ImageFormat, Rgb, RgbImage, Rgba, RgbaImage};
    use std::time::{SystemTime, UNIX_EPOCH};

    fn png_bytes(width: u32, height: u32) -> Vec<u8> {
        let image = DynamicImage::ImageRgba8(RgbaImage::new(width, height));
        let mut output = Cursor::new(Vec::new());
        image.write_to(&mut output, ImageFormat::Png).unwrap();
        output.into_inner()
    }

    fn png_with_declared_dimensions(width: u32, height: u32) -> Vec<u8> {
        // Keep the encoded image tiny while claiming dimensions that would require
        // an excessive decoded bitmap.
        let mut bytes = png_bytes(1, 1);
        bytes[16..20].copy_from_slice(&width.to_be_bytes());
        bytes[20..24].copy_from_slice(&height.to_be_bytes());
        let crc = png_crc32(&bytes[12..29]);
        bytes[29..33].copy_from_slice(&crc.to_be_bytes());
        bytes
    }

    fn png_crc32(bytes: &[u8]) -> u32 {
        let mut crc = 0xffff_ffff;
        for byte in bytes {
            crc ^= u32::from(*byte);
            for _ in 0..8 {
                crc = if crc & 1 != 0 {
                    (crc >> 1) ^ 0xedb8_8320
                } else {
                    crc >> 1
                };
            }
        }
        !crc
    }

    #[test]
    fn decodes_small_image_bytes() {
        let bytes = png_bytes(4, 3);
        let decoded = decode_image_bytes(&bytes).unwrap();
        assert_eq!((decoded.width(), decoded.height()), (4, 3));
    }
    fn rgb_bytes(width: u32, height: u32, format: ImageFormat) -> Vec<u8> {
        let image =
            DynamicImage::ImageRgb8(RgbImage::from_pixel(width, height, Rgb([20, 80, 140])));
        let mut output = Cursor::new(Vec::new());
        image.write_to(&mut output, format).unwrap();
        output.into_inner()
    }

    #[test]
    fn decodes_every_image_format_supported_by_the_csharp_importer() {
        for format in [
            ImageFormat::Png,
            ImageFormat::Jpeg,
            ImageFormat::Bmp,
            ImageFormat::Gif,
            ImageFormat::WebP,
        ] {
            let bytes = rgb_bytes(7, 5, format);
            let decoded = decode_image_bytes(&bytes)
                .unwrap_or_else(|error| panic!("{format:?} should decode: {error}"));
            assert_eq!((decoded.width(), decoded.height()), (7, 5), "{format:?}");
        }
    }

    #[test]
    fn supported_image_extensions_match_the_csharp_file_filter() {
        for extension in ["png", "PNG", "jpg", "jpeg", "bmp", "webp", "gif"] {
            assert!(is_supported_image_file(Path::new(&format!(
                "cover.{extension}"
            ))));
        }
        for extension in ["tif", "tiff", "svg", "heic", "png.exe", ""] {
            assert!(!is_supported_image_file(Path::new(&format!(
                "cover.{extension}"
            ))));
        }
    }

    #[test]
    fn cover_resize_preserves_aspect_ratio_and_centers_on_transparent_canvas() {
        let source = RgbaImage::from_pixel(4, 2, Rgba([10, 20, 30, 255]));
        let resized = resize_cover_to_fit(&source, 900, 600).unwrap();

        assert_eq!((resized.width(), resized.height()), (900, 600));
        assert_eq!(resized.get_pixel(450, 100), &Rgba([10, 20, 30, 255]));
        assert_eq!(resized.get_pixel(450, 10), &Rgba([0, 0, 0, 0]));
        assert_eq!(resized.get_pixel(450, 590), &Rgba([0, 0, 0, 0]));
    }

    #[test]
    fn cover_resize_handles_tall_images_with_transparent_side_bars() {
        let source = RgbaImage::from_pixel(2, 4, Rgba([40, 50, 60, 255]));
        let resized = resize_cover_to_fit(&source, 900, 600).unwrap();

        assert_eq!((resized.width(), resized.height()), (900, 600));
        assert_eq!(resized.get_pixel(450, 300), &Rgba([40, 50, 60, 255]));
        assert_eq!(resized.get_pixel(10, 300), &Rgba([0, 0, 0, 0]));
    }

    #[test]
    fn cover_resize_rejects_zero_sized_sources_and_targets() {
        assert!(resize_cover_to_fit(&RgbaImage::new(0, 1), 900, 600).is_err());
        assert!(resize_cover_to_fit(&RgbaImage::new(1, 1), 0, 600).is_err());
    }

    #[test]
    fn accepts_the_documented_dimension_and_pixel_boundaries() {
        assert!(validate_dimensions(8192, 4096).is_ok());
        assert!(matches!(
            validate_dimensions(8192, 4097),
            Err(AssetError::ImagePixelCountTooLarge { .. })
        ));
        assert!(matches!(
            validate_dimensions(8193, 1),
            Err(AssetError::ImageDimensionsTooLarge { .. })
        ));
        assert!(matches!(
            validate_dimensions(0, 1),
            Err(AssetError::ImageDecode(_))
        ));
    }

    #[test]
    fn rejects_forged_dimensions_before_decoding_image_bytes() {
        let cases = [
            (MAX_ARTWORK_IMAGE_DIMENSION + 1, 1, "per-dimension limit"),
            (8192, 4097, "total pixel limit"),
        ];

        for (width, height, label) in cases {
            let bytes = png_with_declared_dimensions(width, height);
            let result = decode_image_bytes(&bytes);
            assert!(
                matches!(
                    &result,
                    Err(AssetError::ImageDimensionsTooLarge { .. })
                        | Err(AssetError::ImagePixelCountTooLarge { .. })
                ),
                "{label} should reject {width}x{height} before decoding: {result:?}"
            );
        }
    }

    #[test]
    fn rejects_forged_dimensions_before_decoding_image_path() {
        let bytes = png_with_declared_dimensions(8192, 4097);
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
            Err(AssetError::ImagePixelCountTooLarge {
                width: 8192,
                height: 4097,
                max_pixels: MAX_ARTWORK_IMAGE_PIXELS,
            })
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
    fn rejects_encoded_images_over_the_file_size_limit() {
        assert!(matches!(
            validate_encoded_size(MAX_ARTWORK_IMAGE_BYTES + 1),
            Err(AssetError::ImageFileTooLarge { size, max_bytes: MAX_ARTWORK_IMAGE_BYTES })
                if size == MAX_ARTWORK_IMAGE_BYTES + 1
        ));
    }

    #[test]
    fn rejects_oversized_image_files_before_reading() {
        let path = std::env::temp_dir().join(format!(
            "aurorix-image-file-limit-{}.bin",
            std::process::id()
        ));
        let file = File::create(&path).unwrap();
        file.set_len(MAX_ARTWORK_IMAGE_BYTES + 1).unwrap();
        drop(file);

        let result = decode_image_path(&path);
        let _ = std::fs::remove_file(&path);
        assert!(matches!(result, Err(AssetError::ImageFileTooLarge { .. })));
    }

    #[test]
    fn rejects_invalid_image_bytes() {
        assert!(matches!(
            decode_image_bytes(b"not an image"),
            Err(AssetError::ImageDecode(_))
        ));
    }
}
