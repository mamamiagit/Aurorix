use std::io::{Read, Write};

use crate::texture::{self, Compression, EncodedTexture, TextureHeader};
use crate::{AssetError, Result};
use image::RgbaImage;

pub const ASSET_HEADER_SIZE: usize = 2048;
pub const ASSET_SLOT_COUNT: usize = 25;
const PACK_ARRAY_OFFSET: usize = 0x14;
const ENTRY_SIZE: usize = 0x40;
const MAGIC: u32 = 0x5258_4541; // RXEA
const MAX_IMAGE_DATA_LEN: usize = 512 * 1024 * 1024;

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct TextureDescriptor {
    pub endian: u8,
    pub format: u8,
    pub width: u16,
    pub height: u16,
    pub pitch: u16,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct AssetSlot {
    /// The original 64-byte entry is retained so unknown fields survive round-trips.
    raw: [u8; ENTRY_SIZE],
    pub index: usize,
    pub has_image: bool,
    pub image_data_index: u32,
    pub image_data_length: u32,
    pub texture: TextureDescriptor,
}

impl AssetSlot {
    pub fn raw_entry(&self) -> &[u8; ENTRY_SIZE] {
        &self.raw
    }
}

#[derive(Clone, Debug)]
pub struct AssetFile {
    header: [u8; ASSET_HEADER_SIZE],
    slots: Vec<AssetSlot>,
    image_data: Vec<u8>,
}

fn read_header<R: Read>(reader: &mut R, header: &mut [u8]) -> Result<()> {
    let mut actual = 0;
    while actual < header.len() {
        match reader.read(&mut header[actual..]) {
            Ok(0) => {
                return Err(AssetError::TruncatedHeader {
                    expected: header.len(),
                    actual,
                });
            }
            Ok(count) => actual += count,
            Err(error) if error.kind() == std::io::ErrorKind::Interrupted => continue,
            Err(error) => return Err(AssetError::Io(error)),
        }
    }
    Ok(())
}

impl AssetFile {
    pub fn read<R: Read>(mut reader: R) -> Result<Self> {
        let mut header = [0u8; ASSET_HEADER_SIZE];
        read_header(&mut reader, &mut header)?;

        let magic = u32::from_be_bytes(header[0..4].try_into().expect("fixed header range"));
        if magic != MAGIC {
            return Err(AssetError::InvalidMagic);
        }
        let version = u32::from_be_bytes(header[4..8].try_into().expect("fixed header range"));
        if version != 1 {
            return Err(AssetError::UnsupportedVersion(version));
        }
        let image_len =
            u32::from_be_bytes(header[8..12].try_into().expect("fixed header range")) as usize;
        if image_len > MAX_IMAGE_DATA_LEN {
            return Err(AssetError::DataTooLarge);
        }

        // Read only the declared image-data section, not any trailing bytes.
        // Do not reserve the declared size up front. Even a capped but truncated header
        // could otherwise force a large allocation before the reader discovers EOF.
        let mut image_data = Vec::new();
        reader.take(image_len as u64).read_to_end(&mut image_data)?;
        if image_data.len() < image_len {
            return Err(AssetError::TruncatedImageData);
        }

        let mut slots = Vec::with_capacity(ASSET_SLOT_COUNT);
        for index in 0..ASSET_SLOT_COUNT {
            let start = PACK_ARRAY_OFFSET + index * ENTRY_SIZE;
            let raw: [u8; ENTRY_SIZE] = header[start..start + ENTRY_SIZE]
                .try_into()
                .expect("entry lies within fixed header");
            let image_data_index = u32::from_be_bytes(raw[0..4].try_into().expect("entry field"));
            let image_data_length = u32::from_be_bytes(raw[4..8].try_into().expect("entry field"));
            let reference_count = u32::from_be_bytes(raw[16..20].try_into().expect("entry field"));
            let c0 = u32::from_be_bytes(raw[40..44].try_into().expect("texture field"));
            let c1 = u32::from_be_bytes(raw[44..48].try_into().expect("texture field"));
            let c2 = u32::from_be_bytes(raw[48..52].try_into().expect("texture field"));
            let stacked = c1 & 0x400 != 0;
            let width = if stacked {
                0
            } else {
                ((c2 & 0x1fff) + 1) as u16
            };
            let height = if stacked {
                0
            } else {
                (((c2 >> 13) & 0x1fff) + 1) as u16
            };
            let slot = AssetSlot {
                raw,
                index,
                has_image: reference_count != 0,
                image_data_index,
                image_data_length,
                texture: TextureDescriptor {
                    endian: ((c1 >> 6) & 3) as u8,
                    format: (c1 & 0x3f) as u8,
                    width,
                    height,
                    pitch: ((c0 >> 22) & 0x1ff) as u16,
                },
            };
            if slot.has_image {
                let end = (slot.image_data_index as u64) + (slot.image_data_length as u64);
                if slot.image_data_length == 0 || end > image_data.len() as u64 {
                    return Err(AssetError::InvalidImageRange { slot: index });
                }
            }
            slots.push(slot);
        }

        Ok(Self {
            header,
            slots,
            image_data,
        })
    }

    /// Creates a valid empty Aurora asset file with all 25 slots unpopulated.
    pub fn empty() -> Self {
        let mut header = [0u8; ASSET_HEADER_SIZE];
        header[0..4].copy_from_slice(&MAGIC.to_be_bytes());
        header[4..8].copy_from_slice(&1u32.to_be_bytes());
        let slots = (0..ASSET_SLOT_COUNT)
            .map(|index| AssetSlot {
                raw: [0u8; ENTRY_SIZE],
                index,
                has_image: false,
                image_data_index: 0,
                image_data_length: 0,
                texture: TextureDescriptor {
                    endian: 0,
                    format: 0,
                    width: 0,
                    height: 0,
                    pitch: 0,
                },
            })
            .collect();
        Self {
            header,
            slots,
            image_data: Vec::new(),
        }
    }

    pub fn slots(&self) -> &[AssetSlot] {
        &self.slots
    }
    pub fn image_data(&self) -> &[u8] {
        &self.image_data
    }

    /// Decodes a populated slot using its complete original Xbox 360 texture header.
    pub fn preview_image(&self, index: usize) -> Result<Option<RgbaImage>> {
        let slot = self
            .slots
            .get(index)
            .ok_or(AssetError::InvalidSlot(index))?;
        let Some(data) = self.image_bytes(index)? else {
            return Ok(None);
        };
        let header_bytes: [u8; 52] = slot.raw[12..64].try_into().expect("fixed texture header");
        let texture = EncodedTexture {
            header: TextureHeader::from_bytes(header_bytes),
            data: data.to_vec(),
        };
        texture::decode(&texture)
            .map(Some)
            .map_err(|error| AssetError::Texture(error.to_string()))
    }

    /// Encodes and replaces one slot using Aurora's upstream-compatible texture encoder.
    pub fn replace_image(
        &mut self,
        index: usize,
        image: &RgbaImage,
        compression: Compression,
    ) -> Result<()> {
        let encoded = texture::encode(image, compression)
            .map_err(|error| AssetError::Texture(error.to_string()))?;
        self.replace_texture(index, encoded)
    }

    /// Replaces a slot with an already encoded texture, preserving the complete 52-byte GPU header.
    pub fn replace_texture(&mut self, index: usize, encoded: EncodedTexture) -> Result<()> {
        if index >= ASSET_SLOT_COUNT {
            return Err(AssetError::InvalidSlot(index));
        }
        let header_bytes = encoded.header.to_bytes();
        let c0 = u32::from_be_bytes(header_bytes[28..32].try_into().expect("header field"));
        let c1 = u32::from_be_bytes(header_bytes[32..36].try_into().expect("header field"));
        let descriptor = TextureDescriptor {
            endian: ((c1 >> 6) & 3) as u8,
            format: (c1 & 0x3f) as u8,
            width: encoded.header.width() as u16,
            height: encoded.header.height() as u16,
            pitch: ((c0 >> 22) & 0x1ff) as u16,
        };
        self.replace_encoded(index, &encoded.data, descriptor)?;
        let slot = &mut self.slots[index];
        slot.raw[12..64].copy_from_slice(&header_bytes);
        let entry_start = PACK_ARRAY_OFFSET + index * ENTRY_SIZE;
        self.header[entry_start..entry_start + ENTRY_SIZE].copy_from_slice(&slot.raw);
        Ok(())
    }

    /// Moves a populated screenshot (1-20) to another screenshot position.
    /// Intervening slots shift by one. Encoded image bytes are not recompressed.
    pub fn move_screenshot(&mut self, from_number: usize, to_number: usize) -> Result<()> {
        if !(1..=20).contains(&from_number) {
            return Err(AssetError::InvalidSlot(from_number + 4));
        }
        if !(1..=20).contains(&to_number) {
            return Err(AssetError::InvalidSlot(to_number + 4));
        }
        if from_number == to_number {
            return Ok(());
        }

        let from = from_number + 4;
        let to = to_number + 4;
        if !self.slots[from].has_image {
            return Ok(());
        }
        let moving = self.slots[from].clone();
        if from < to {
            for index in from..to {
                self.slots[index] = self.slots[index + 1].clone();
            }
        } else {
            for index in (to + 1..=from).rev() {
                self.slots[index] = self.slots[index - 1].clone();
            }
        }
        self.slots[to] = moving;

        for index in 5..ASSET_SLOT_COUNT {
            self.slots[index].index = index;
            let start = PACK_ARRAY_OFFSET + index * ENTRY_SIZE;
            self.header[start..start + ENTRY_SIZE].copy_from_slice(&self.slots[index].raw);
        }
        self.refresh_header_counts();
        Ok(())
    }

    /// Packs populated screenshots into the first available screenshot positions.
    pub fn compact_screenshots(&mut self) {
        let populated: Vec<AssetSlot> = self.slots[5..]
            .iter()
            .filter(|slot| slot.has_image)
            .cloned()
            .collect();
        for offset in 0..20 {
            let index = offset + 5;
            if let Some(source) = populated.get(offset) {
                self.slots[index] = source.clone();
                self.slots[index].index = index;
            } else {
                self.slots[index].has_image = false;
                self.slots[index].image_data_index = 0;
                self.slots[index].image_data_length = 0;
                self.slots[index].raw[0..8].fill(0);
                self.slots[index].raw[16..20].fill(0);
            }
            let start = PACK_ARRAY_OFFSET + index * ENTRY_SIZE;
            self.header[start..start + ENTRY_SIZE].copy_from_slice(&self.slots[index].raw);
        }
        self.refresh_header_counts();
    }

    pub fn image_bytes(&self, index: usize) -> Result<Option<&[u8]>> {
        let slot = self
            .slots
            .get(index)
            .ok_or(AssetError::InvalidSlot(index))?;
        if !slot.has_image {
            return Ok(None);
        }
        let start = slot.image_data_index as usize;
        let end = start
            .checked_add(slot.image_data_length as usize)
            .ok_or(AssetError::InvalidImageRange { slot: index })?;
        Ok(Some(&self.image_data[start..end]))
    }

    /// Copies one populated slot from another asset without decoding or recompressing it.
    /// The destination's other slots and unknown header fields are preserved.
    pub fn copy_image_from(&mut self, source: &AssetFile, index: usize) -> Result<()> {
        let source_slot = source
            .slots
            .get(index)
            .ok_or(AssetError::InvalidSlot(index))?;
        if !source_slot.has_image {
            return Ok(());
        }
        let data = source
            .image_bytes(index)?
            .ok_or(AssetError::InvalidSlot(index))?
            .to_vec();
        let header_bytes: [u8; 52] = source_slot.raw[12..64]
            .try_into()
            .expect("fixed texture header");
        self.replace_texture(
            index,
            EncodedTexture {
                header: TextureHeader::from_bytes(header_bytes),
                data,
            },
        )
    }

    /// Replaces the encoded bytes for one slot. Texture encoding is deliberately separate.
    fn replace_encoded(
        &mut self,
        index: usize,
        bytes: &[u8],
        texture: TextureDescriptor,
    ) -> Result<()> {
        if index >= ASSET_SLOT_COUNT {
            return Err(AssetError::InvalidSlot(index));
        }
        let old = self.slots[index].clone();
        let old_range = if old.has_image {
            let start = old.image_data_index as usize;
            let end = start
                .checked_add(old.image_data_length as usize)
                .ok_or(AssetError::InvalidImageRange { slot: index })?;
            Some((start, end))
        } else {
            None
        };
        let old_data_is_shared = old_range.is_some_and(|(start, end)| {
            self.slots.iter().enumerate().any(|(other_index, slot)| {
                if other_index == index || !slot.has_image {
                    return false;
                }
                let other_start = slot.image_data_index as usize;
                let other_end = other_start.saturating_add(slot.image_data_length as usize);
                start < other_end && other_start < end
            })
        });
        let replace_in_place = old_range.is_some() && !old_data_is_shared;
        let old_length = old_range.map_or(0, |(start, end)| end - start);
        let new_length = if replace_in_place {
            self.image_data
                .len()
                .checked_sub(old_length)
                .and_then(|length| length.checked_add(bytes.len()))
                .ok_or(AssetError::DataTooLarge)?
        } else {
            self.image_data
                .len()
                .checked_add(bytes.len())
                .ok_or(AssetError::DataTooLarge)?
        };
        if new_length > MAX_IMAGE_DATA_LEN || new_length > u32::MAX as usize {
            return Err(AssetError::DataTooLarge);
        }

        let mut next = Vec::with_capacity(new_length);
        let new_offset;
        if replace_in_place {
            let (start, end) = old_range.ok_or(AssetError::InvalidImageRange { slot: index })?;
            next.extend_from_slice(&self.image_data[..start]);
            new_offset = u32::try_from(start).map_err(|_| AssetError::DataTooLarge)?;
            next.extend_from_slice(bytes);
            next.extend_from_slice(&self.image_data[end..]);
            let delta = bytes.len() as i64 - old.image_data_length as i64;
            for (i, slot) in self.slots.iter_mut().enumerate() {
                if i != index && slot.has_image && slot.image_data_index as usize >= end {
                    slot.image_data_index = u32::try_from(slot.image_data_index as i64 + delta)
                        .map_err(|_| AssetError::DataTooLarge)?;
                    let p = PACK_ARRAY_OFFSET + i * ENTRY_SIZE;
                    self.header[p..p + 4].copy_from_slice(&slot.image_data_index.to_be_bytes());
                    slot.raw[0..4].copy_from_slice(&slot.image_data_index.to_be_bytes());
                }
            }
        } else {
            new_offset =
                u32::try_from(self.image_data.len()).map_err(|_| AssetError::DataTooLarge)?;
            next.extend_from_slice(&self.image_data);
            next.extend_from_slice(bytes);
        }
        self.image_data = next;
        // Read descriptor fields before moving the descriptor into the slot.
        let c0 = (u32::from(texture.pitch) << 22) | 2;
        let c1 = (u32::from(texture.endian) << 6) | u32::from(texture.format);
        let c2 = (u32::from(texture.height.saturating_sub(1)) << 13)
            | u32::from(texture.width.saturating_sub(1));
        let slot = &mut self.slots[index];
        slot.has_image = true;
        slot.image_data_index = new_offset;
        slot.image_data_length =
            u32::try_from(bytes.len()).map_err(|_| AssetError::DataTooLarge)?;
        slot.texture = texture;
        let p = PACK_ARRAY_OFFSET + index * ENTRY_SIZE;
        slot.raw[0..4].copy_from_slice(&new_offset.to_be_bytes());
        slot.raw[4..8].copy_from_slice(&slot.image_data_length.to_be_bytes());
        slot.raw[16..20].copy_from_slice(&1u32.to_be_bytes());
        slot.raw[40..44].copy_from_slice(&c0.to_be_bytes());
        slot.raw[44..48].copy_from_slice(&c1.to_be_bytes());
        slot.raw[48..52].copy_from_slice(&c2.to_be_bytes());
        self.header[p..p + ENTRY_SIZE].copy_from_slice(&slot.raw);
        self.refresh_header_counts();
        Ok(())
    }

    pub fn write<W: Write>(&self, mut writer: W) -> Result<()> {
        if self.image_data.len() > MAX_IMAGE_DATA_LEN {
            return Err(AssetError::DataTooLarge);
        }
        let mut header = self.header;
        header[8..12].copy_from_slice(
            &(u32::try_from(self.image_data.len()).map_err(|_| AssetError::DataTooLarge)?)
                .to_be_bytes(),
        );
        writer.write_all(&header)?;
        writer.write_all(&self.image_data)?;
        Ok(())
    }

    fn refresh_header_counts(&mut self) {
        let mut flags = 0u32;
        let mut screenshots = 0u32;
        for slot in &self.slots {
            if slot.has_image {
                flags |= 1u32 << slot.index;
                if slot.index >= 5 {
                    screenshots += 1;
                }
            }
        }
        self.header[12..16].copy_from_slice(&flags.to_be_bytes());
        self.header[16..20].copy_from_slice(&screenshots.to_be_bytes());
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Cursor;

    #[test]
    fn reports_the_actual_number_of_bytes_read_from_a_truncated_header() {
        let input = Cursor::new(vec![0xAA; 137]);

        let error = AssetFile::read(input).unwrap_err();

        assert!(matches!(
            error,
            AssetError::TruncatedHeader {
                expected: ASSET_HEADER_SIZE,
                actual: 137
            }
        ));
    }

    #[test]
    fn rejects_non_asset_input() {
        let bytes = vec![0u8; ASSET_HEADER_SIZE];
        assert!(matches!(
            AssetFile::read(&bytes[..]),
            Err(AssetError::InvalidMagic)
        ));
    }

    #[test]
    fn preserves_empty_asset_header_byte_for_byte() {
        let mut bytes = vec![0u8; ASSET_HEADER_SIZE];
        bytes[0..4].copy_from_slice(&MAGIC.to_be_bytes());
        bytes[4..8].copy_from_slice(&1u32.to_be_bytes());
        bytes[32..36].fill(0xA5);
        bytes[40..84].fill(0xA5);
        let file = AssetFile::read(&bytes[..]).expect("valid empty asset");
        let mut output = Vec::new();
        file.write(&mut output).expect("write succeeds");
        assert_eq!(output, bytes);
    }

    #[test]
    fn replacing_earlier_slot_shifts_later_slot_offsets() {
        let mut bytes = vec![0u8; ASSET_HEADER_SIZE + 6];
        bytes[0..4].copy_from_slice(&MAGIC.to_be_bytes());
        bytes[4..8].copy_from_slice(&1u32.to_be_bytes());
        bytes[8..12].copy_from_slice(&6u32.to_be_bytes());
        // Two valid image entries, each with a one-byte texture payload.
        for (index, offset, value) in [(0usize, 0u32, 0x11u8), (1usize, 3u32, 0x22u8)] {
            let start = PACK_ARRAY_OFFSET + index * ENTRY_SIZE;
            bytes[start..start + 4].copy_from_slice(&offset.to_be_bytes());
            bytes[start + 4..start + 8].copy_from_slice(&3u32.to_be_bytes());
            bytes[start + 16..start + 20].copy_from_slice(&1u32.to_be_bytes());
            bytes[ASSET_HEADER_SIZE + offset as usize..ASSET_HEADER_SIZE + offset as usize + 3]
                .fill(value);
        }
        let mut file = AssetFile::read(&bytes[..]).expect("parse fixture");
        file.replace_encoded(
            0,
            &[0x33; 5],
            TextureDescriptor {
                endian: 0,
                format: 0x52,
                width: 32,
                height: 32,
                pitch: 1,
            },
        )
        .expect("replace first slot");
        assert_eq!(file.slots()[1].image_data_index, 5);
        assert_eq!(
            file.image_bytes(1).expect("slot").expect("image"),
            &[0x22; 3]
        );
    }

    #[test]
    fn replacing_one_shared_slot_preserves_the_other_slot_data() {
        let mut bytes = vec![0u8; ASSET_HEADER_SIZE + 4];
        bytes[0..4].copy_from_slice(&MAGIC.to_be_bytes());
        bytes[4..8].copy_from_slice(&1u32.to_be_bytes());
        bytes[8..12].copy_from_slice(&4u32.to_be_bytes());

        for index in 0..2 {
            let start = PACK_ARRAY_OFFSET + index * ENTRY_SIZE;
            bytes[start..start + 4].copy_from_slice(&0u32.to_be_bytes());
            bytes[start + 4..start + 8].copy_from_slice(&4u32.to_be_bytes());
            bytes[start + 16..start + 20].copy_from_slice(&1u32.to_be_bytes());
        }
        bytes[ASSET_HEADER_SIZE..].copy_from_slice(&[0x11, 0x22, 0x33, 0x44]);

        let mut file = AssetFile::read(&bytes[..]).expect("parse shared-data fixture");
        file.replace_encoded(
            0,
            &[0xAA, 0xBB, 0xCC],
            TextureDescriptor {
                endian: 0,
                format: 0x52,
                width: 32,
                height: 32,
                pitch: 1,
            },
        )
        .expect("replace first shared slot");

        assert_eq!(
            file.image_bytes(0).expect("first slot"),
            Some(&[0xAA, 0xBB, 0xCC][..])
        );
        assert_eq!(
            file.image_bytes(1).expect("second slot"),
            Some(&[0x11, 0x22, 0x33, 0x44][..])
        );
    }

    #[test]
    fn reads_only_the_declared_image_data_and_ignores_trailing_bytes() {
        let mut bytes = vec![0u8; ASSET_HEADER_SIZE + 3 + 1024];
        bytes[0..4].copy_from_slice(&MAGIC.to_be_bytes());
        bytes[4..8].copy_from_slice(&1u32.to_be_bytes());
        bytes[8..12].copy_from_slice(&3u32.to_be_bytes());
        bytes[ASSET_HEADER_SIZE..ASSET_HEADER_SIZE + 3].copy_from_slice(&[0x11, 0x22, 0x33]);
        bytes[ASSET_HEADER_SIZE + 3..].fill(0xFF);

        let mut cursor = std::io::Cursor::new(bytes);
        let file = AssetFile::read(&mut cursor).expect("read declared image data");

        assert_eq!(file.image_data(), &[0x11, 0x22, 0x33]);
        assert_eq!(cursor.position(), (ASSET_HEADER_SIZE + 3) as u64);
    }

    #[test]
    fn truncated_large_declared_image_data_does_not_require_preallocation() {
        let mut bytes = vec![0u8; ASSET_HEADER_SIZE];
        bytes[0..4].copy_from_slice(&MAGIC.to_be_bytes());
        bytes[4..8].copy_from_slice(&1u32.to_be_bytes());
        bytes[8..12].copy_from_slice(&(MAX_IMAGE_DATA_LEN as u32).to_be_bytes());

        assert!(matches!(
            AssetFile::read(&bytes[..]),
            Err(AssetError::TruncatedImageData)
        ));
    }

    #[test]
    fn rejects_oversized_declared_image_data_before_reading() {
        let mut bytes = vec![0u8; ASSET_HEADER_SIZE];
        bytes[0..4].copy_from_slice(&MAGIC.to_be_bytes());
        bytes[4..8].copy_from_slice(&1u32.to_be_bytes());
        bytes[8..12].copy_from_slice(&((MAX_IMAGE_DATA_LEN as u32) + 1).to_be_bytes());

        let mut cursor = Cursor::new(bytes);
        assert!(matches!(
            AssetFile::read(&mut cursor),
            Err(AssetError::DataTooLarge)
        ));
        // The oversized declaration is rejected immediately after the fixed header.
        assert_eq!(cursor.position(), ASSET_HEADER_SIZE as u64);
    }

    #[test]
    fn accepts_image_data_exactly_at_the_maximum_length() {
        let mut header = vec![0u8; ASSET_HEADER_SIZE];
        header[0..4].copy_from_slice(&MAGIC.to_be_bytes());
        header[4..8].copy_from_slice(&1u32.to_be_bytes());
        header[8..12].copy_from_slice(&(MAX_IMAGE_DATA_LEN as u32).to_be_bytes());

        // Generate the payload lazily. AssetFile still exercises the full boundary read,
        // without storing a second 512 MiB fixture in the test source.
        let input = Cursor::new(header).chain(std::io::repeat(0).take(MAX_IMAGE_DATA_LEN as u64));
        let file = AssetFile::read(input).expect("maximum-sized image data is valid");

        assert_eq!(file.image_data().len(), MAX_IMAGE_DATA_LEN);
    }

    #[test]
    fn rejects_unsupported_asset_versions() {
        let mut bytes = vec![0u8; ASSET_HEADER_SIZE];
        bytes[0..4].copy_from_slice(&MAGIC.to_be_bytes());
        bytes[4..8].copy_from_slice(&2u32.to_be_bytes());

        assert!(matches!(
            AssetFile::read(&bytes[..]),
            Err(AssetError::UnsupportedVersion(2))
        ));
    }

    #[test]
    fn rejects_zero_length_image_ranges() {
        let mut bytes = vec![0u8; ASSET_HEADER_SIZE];
        bytes[0..4].copy_from_slice(&MAGIC.to_be_bytes());
        bytes[4..8].copy_from_slice(&1u32.to_be_bytes());
        let start = PACK_ARRAY_OFFSET + 4 * ENTRY_SIZE;
        bytes[start..start + 4].copy_from_slice(&0u32.to_be_bytes());
        bytes[start + 4..start + 8].copy_from_slice(&0u32.to_be_bytes());
        bytes[start + 16..start + 20].copy_from_slice(&1u32.to_be_bytes());

        assert!(matches!(
            AssetFile::read(&bytes[..]),
            Err(AssetError::InvalidImageRange { slot: 4 })
        ));
    }

    #[test]
    fn rejects_out_of_bounds_image_ranges() {
        let mut bytes = vec![0u8; ASSET_HEADER_SIZE];
        bytes[0..4].copy_from_slice(&MAGIC.to_be_bytes());
        bytes[4..8].copy_from_slice(&1u32.to_be_bytes());
        let start = PACK_ARRAY_OFFSET + 4 * ENTRY_SIZE;
        bytes[start..start + 4].copy_from_slice(&0u32.to_be_bytes());
        bytes[start + 4..start + 8].copy_from_slice(&1u32.to_be_bytes());
        bytes[start + 16..start + 20].copy_from_slice(&1u32.to_be_bytes());
        assert!(matches!(
            AssetFile::read(&bytes[..]),
            Err(AssetError::InvalidImageRange { slot: 4 })
        ));
    }

    #[test]
    fn encoded_image_round_trips_through_texture_preview() {
        let mut bytes = vec![0u8; ASSET_HEADER_SIZE];
        bytes[0..4].copy_from_slice(&MAGIC.to_be_bytes());
        bytes[4..8].copy_from_slice(&1u32.to_be_bytes());
        let mut file = AssetFile::read(&bytes[..]).expect("valid asset");
        let source = RgbaImage::from_fn(64, 64, |x, y| {
            image::Rgba([(x * 3) as u8, (y * 3) as u8, ((x + y) * 2) as u8, 255])
        });
        file.replace_image(2, &source, Compression::Dxt)
            .expect("encode image");
        let preview = file
            .preview_image(2)
            .expect("decode preview")
            .expect("image present");
        assert_eq!(preview.dimensions(), (64, 64));
        assert_eq!(file.slots()[2].texture.width, 64);
        assert_eq!(file.slots()[2].texture.height, 64);
        let mut saved = Vec::new();
        file.write(&mut saved).expect("write asset");
        let reopened = AssetFile::read(&saved[..]).expect("read saved asset");
        assert_eq!(
            reopened
                .preview_image(2)
                .expect("preview")
                .expect("image")
                .dimensions(),
            (64, 64)
        );
    }

    #[test]
    fn uncompressed_image_round_trips_through_preview() {
        let mut bytes = vec![0u8; ASSET_HEADER_SIZE];
        bytes[0..4].copy_from_slice(&MAGIC.to_be_bytes());
        bytes[4..8].copy_from_slice(&1u32.to_be_bytes());
        let mut file = AssetFile::read(&bytes[..]).expect("valid asset");
        let source = RgbaImage::from_pixel(32, 32, image::Rgba([20, 80, 160, 255]));
        file.replace_image(0, &source, Compression::None)
            .expect("encode image");
        let preview = file
            .preview_image(0)
            .expect("decode preview")
            .expect("image present");
        assert_eq!(preview.get_pixel(4, 4).0, [20, 80, 160, 255]);
    }

    #[test]
    fn replacement_updates_slot_and_round_trips() {
        let mut bytes = vec![0u8; ASSET_HEADER_SIZE];
        bytes[0..4].copy_from_slice(&MAGIC.to_be_bytes());
        bytes[4..8].copy_from_slice(&1u32.to_be_bytes());
        let mut file = AssetFile::read(&bytes[..]).expect("valid asset");
        file.replace_encoded(
            2,
            &[1, 2, 3, 4],
            TextureDescriptor {
                endian: 1,
                format: 0x52,
                width: 64,
                height: 32,
                pitch: 2,
            },
        )
        .expect("replacement");
        let mut output = Vec::new();
        file.write(&mut output).expect("write");
        let parsed = AssetFile::read(&output[..]).expect("parse written asset");
        assert_eq!(
            parsed.image_bytes(2).expect("slot").expect("image"),
            &[1, 2, 3, 4]
        );
        assert_eq!(parsed.slots()[2].texture.width, 64);
    }
}
