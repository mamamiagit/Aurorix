//! Aurora artwork slot identities and preview-selection validity.
//!
//! Indices mirror the production C# AssetType mapping in
//! AuroraAssetTool/AssetFormat/AssetEnums.cs on main. Index 3 is the internal
//! Slot entry and is deliberately not exposed as a user-selectable artwork type.

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub enum ArtworkSlot {
    Icon,
    Banner,
    #[default]
    Cover,
    Background,
    Screenshot(u8),
}

impl ArtworkSlot {
    pub const fn asset_index(self) -> Option<usize> {
        match self {
            Self::Icon => Some(0),
            Self::Banner => Some(1),
            Self::Cover => Some(2),
            Self::Background => Some(4),
            Self::Screenshot(number) if number >= 1 && number <= 20 => {
                Some(4 + number as usize)
            }
            Self::Screenshot(_) => None,
        }
    }

    pub const fn is_screenshot(self) -> bool {
        matches!(self, Self::Screenshot(1..=20))
    }

    /// Validates the one-based screenshot number before creating a selectable slot.
    pub const fn screenshot(number: u8) -> Option<Self> {
        if number >= 1 && number <= 20 {
            Some(Self::Screenshot(number))
        } else {
            None
        }
    }

    pub fn label(self) -> String {
        match self {
            Self::Icon => "Icon".into(),
            Self::Banner => "Banner".into(),
            Self::Cover => "Cover / Boxart".into(),
            Self::Background => "Background".into(),
            Self::Screenshot(number) => format!("Screenshot {number}"),
        }
    }

    pub fn all() -> Vec<Self> {
        vec![Self::Cover, Self::Background, Self::Icon, Self::Banner]
            .into_iter()
            .chain(Self::screenshots())
            .collect()
    }

    pub fn screenshots() -> impl Iterator<Item = Self> {
        (1..=20).map(Self::Screenshot)
    }

    pub const fn from_asset_index(index: usize) -> Option<Self> {
        match index {
            0 => Some(Self::Icon),
            1 => Some(Self::Banner),
            2 => Some(Self::Cover),
            4 => Some(Self::Background),
            5..=24 => Some(Self::Screenshot((index - 4) as u8)),
            _ => None,
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct ArtworkPreviewStamp {
    pub generation: u64,
    pub slot: ArtworkSlot,
}

impl ArtworkPreviewStamp {
    pub const fn new(generation: u64, slot: ArtworkSlot) -> Self {
        Self { generation, slot }
    }

    pub fn is_current(self, generation: u64, slot: ArtworkSlot) -> bool {
        self.generation == generation && self.slot == slot
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::Value;

    #[test]
    fn production_mapping_fixture_covers_every_selectable_slot() {
        let fixture: Value =
            serde_json::from_str(include_str!("../tests/fixtures/artwork_slot_mapping.json"))
                .expect("valid artwork slot fixture");
        let entries = fixture.as_array().expect("fixture is an array");
        assert_eq!(entries.len(), 24);
        for entry in entries {
            let index = entry["asset_index"].as_u64().expect("asset index") as usize;
            let expected_label = entry["label"].as_str().expect("label");
            let slot = ArtworkSlot::from_asset_index(index).expect("selectable slot");
            assert_eq!(slot.label(), expected_label, "asset index {index}");
            assert_eq!(slot.asset_index(), Some(index));
        }
        assert!(
            ArtworkSlot::from_asset_index(3).is_none(),
            "internal Slot entry must not be selectable"
        );
    }

    #[test]
    fn screenshot_slots_are_exactly_indices_five_through_twenty_four() {
        for number in 1..=20 {
            let slot = ArtworkSlot::screenshot(number).expect("valid screenshot number");
            assert_eq!(slot.asset_index(), Some(number as usize + 4));
            assert!(slot.is_screenshot());
        }
        assert!(ArtworkSlot::screenshot(0).is_none());
        assert!(ArtworkSlot::screenshot(21).is_none());
        assert_eq!(ArtworkSlot::Screenshot(0).asset_index(), None);
        assert_eq!(ArtworkSlot::Screenshot(21).asset_index(), None);
    }

    #[test]
    fn preview_stamp_rejects_stale_asset_generations_and_slot_switches() {
        let stamp = ArtworkPreviewStamp::new(7, ArtworkSlot::Cover);
        assert!(stamp.is_current(7, ArtworkSlot::Cover));
        assert!(!stamp.is_current(8, ArtworkSlot::Cover));
        assert!(!stamp.is_current(7, ArtworkSlot::Background));
        let invalid_stamp = ArtworkPreviewStamp::new(7, ArtworkSlot::Screenshot(0));
        assert!(!invalid_stamp.is_current(7, ArtworkSlot::Screenshot(21)));
    }
}
