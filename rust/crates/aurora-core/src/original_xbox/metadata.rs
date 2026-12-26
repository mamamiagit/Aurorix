//! Safe merge policy for Original Xbox metadata and x360db supplemental fields.
use super::{OriginalXboxError, OriginalXboxGameInfo};
use crate::{
    database::GameMetadata,
    online::{normalize_title_id, GameInfo},
};

/// The Original Xbox sources do not contain LiveRating. Always query x360db for the
/// supplemental rating and to fill any description/developer/release-date gaps. Failure of
/// that optional lookup does not invalidate a successful MobCat/synopsis match.
pub fn should_query_x360db_fallback(_original: Option<&OriginalXboxGameInfo>) -> bool {
    true
}

fn non_empty(value: Option<&str>) -> Option<String> {
    value
        .map(str::trim)
        .filter(|value| !value.is_empty())
        .map(str::to_owned)
}

fn first_available(primary: Option<&str>, fallback: Option<&str>) -> Option<String> {
    non_empty(primary).or_else(|| non_empty(fallback))
}

fn valid_date(year: i32, month: u32, day: u32) -> bool {
    if !(1..=12).contains(&month) || year < 1 {
        return false;
    }
    let leap = year % 4 == 0 && (year % 100 != 0 || year % 400 == 0);
    let days = match month {
        1 | 3 | 5 | 7 | 8 | 10 | 12 => 31,
        4 | 6 | 9 | 11 => 30,
        2 if leap => 29,
        2 => 28,
        _ => return false,
    };
    (1..=days).contains(&day)
}

fn civil_from_unix_days(days_since_epoch: i64) -> (i32, u32, u32) {
    let shifted = days_since_epoch + 719_468;
    let era = if shifted >= 0 {
        shifted
    } else {
        shifted - 146_096
    } / 146_097;
    let day_of_era = shifted - era * 146_097;
    let year_of_era =
        (day_of_era - day_of_era / 1_460 + day_of_era / 36_524 - day_of_era / 146_096) / 365;
    let mut year = year_of_era + era * 400;
    let day_of_year = day_of_era - (365 * year_of_era + year_of_era / 4 - year_of_era / 100);
    let month_part = (5 * day_of_year + 2) / 153;
    let day = day_of_year - (153 * month_part + 2) / 5 + 1;
    let month = month_part + if month_part < 10 { 3 } else { -9 };
    if month <= 2 {
        year += 1;
    }
    (year as i32, month as u32, day as u32)
}

/// Normalizes workbook and x360db dates to the ISO representation accepted by content.db.
pub fn normalize_release_date(value: Option<&str>) -> Option<String> {
    let value = value.map(str::trim).filter(|value| !value.is_empty())?;
    if value.len() == 4 && value.bytes().all(|byte| byte.is_ascii_digit()) {
        let year = value.parse::<i32>().ok()?;
        if (1900..=2100).contains(&year) {
            return Some(format!("{year:04}-01-01"));
        }
    }
    let date_value = value
        .get(..10)
        .filter(|prefix| {
            prefix.as_bytes().get(4) == Some(&b'-') && prefix.as_bytes().get(7) == Some(&b'-')
        })
        .unwrap_or(value);
    if let Ok(serial) = value.parse::<f64>() {
        if serial.is_finite() && (1.0..=100_000.0).contains(&serial) {
            let unix_days = serial.floor() as i64 - 25_569;
            let (year, month, day) = civil_from_unix_days(unix_days);
            if valid_date(year, month, day) {
                return Some(format!("{year:04}-{month:02}-{day:02}"));
            }
            return None;
        }
    }
    let numeric = date_value
        .split(|character: char| !character.is_ascii_digit())
        .filter(|part| !part.is_empty())
        .collect::<Vec<_>>();
    let month_names = [
        "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec",
    ];

    let (year, month, day) = if numeric.len() == 3 && date_value.contains('-') {
        (
            numeric[0].parse::<i32>().ok()?,
            numeric[1].parse::<u32>().ok()?,
            numeric[2].parse::<u32>().ok()?,
        )
    } else if numeric.len() == 3 && date_value.contains('/') {
        // Support ISO year/month/day as well as workbook month/day/year.
        if numeric[0].len() == 4 {
            (
                numeric[0].parse::<i32>().ok()?,
                numeric[1].parse::<u32>().ok()?,
                numeric[2].parse::<u32>().ok()?,
            )
        } else {
            (
                numeric[2].parse::<i32>().ok()?,
                numeric[0].parse::<u32>().ok()?,
                numeric[1].parse::<u32>().ok()?,
            )
        }
    } else if numeric.len() == 2 {
        let month = date_value.split_whitespace().find_map(|part| {
            let prefix = part
                .trim_matches(|character: char| !character.is_ascii_alphabetic())
                .get(..3)?;
            month_names
                .iter()
                .position(|month| month.eq_ignore_ascii_case(prefix))
                .map(|index| index as u32 + 1)
        })?;
        (
            numeric[1].parse::<i32>().ok()?,
            month,
            numeric[0].parse::<u32>().ok()?,
        )
    } else {
        // Accept "26 Mar 2002" and "Mar 26, 2002".
        let parts = date_value.split_whitespace().collect::<Vec<_>>();
        if parts.len() < 3 {
            return None;
        }
        let month = parts.iter().find_map(|part| {
            let prefix = part
                .trim_matches(|character: char| !character.is_ascii_alphabetic())
                .get(..3)?;
            month_names
                .iter()
                .position(|month| month.eq_ignore_ascii_case(prefix))
                .map(|index| index as u32 + 1)
        })?;
        let year = parts.iter().find_map(|part| {
            let clean = part.trim_matches(|character: char| !character.is_ascii_digit());
            (clean.len() == 4)
                .then(|| clean.parse::<i32>().ok())
                .flatten()
        })?;
        let day = parts.iter().find_map(|part| {
            let clean = part.trim_matches(|character: char| !character.is_ascii_digit());
            (clean.len() <= 2 && !clean.is_empty())
                .then(|| clean.parse::<u32>().ok())
                .flatten()
                .filter(|day| *day > 0 && *day <= 31)
        })?;
        (year, month, day)
    };

    if !valid_date(year, month, day) {
        return None;
    }
    Some(format!("{year:04}-{month:02}-{day:02}"))
}

pub fn parse_live_rating(value: Option<&str>) -> Option<f64> {
    let value = value?.trim();
    let rating = value.parse::<f64>().ok()?;
    (rating.is_finite() && (0.0..=5.0).contains(&rating)).then_some(rating)
}

/// Merges only non-empty provider values. Original Xbox exact-ID data has precedence,
/// while x360db fills missing descriptive fields and supplies LiveRating. Empty provider
/// values never clear fields in the content database.
pub fn merge_metadata(
    requested_title_id: &str,
    original: Option<&OriginalXboxGameInfo>,
    fallback: Option<&GameInfo>,
) -> Result<GameMetadata, OriginalXboxError> {
    let requested =
        normalize_title_id(requested_title_id).map_err(|_| OriginalXboxError::InvalidTitleId)?;
    if let Some(info) = original {
        let actual =
            normalize_title_id(&info.title_id).map_err(|_| OriginalXboxError::InvalidTitleId)?;
        if actual != requested {
            return Err(OriginalXboxError::InvalidData {
                file: "MobCat/synopsis",
                detail: format!(
                    "provider Title ID {actual} did not match requested Title ID {requested}"
                ),
            });
        }
    }
    if let Some(info) = fallback {
        let actual =
            normalize_title_id(&info.title_id).map_err(|_| OriginalXboxError::InvalidTitleId)?;
        if actual != requested {
            return Err(OriginalXboxError::InvalidData {
                file: "x360db",
                detail: format!(
                    "provider Title ID {actual} did not match requested Title ID {requested}"
                ),
            });
        }
    }

    let release_date = normalize_release_date(
        original.and_then(|info| info.release_date.as_deref()),
    )
    .or_else(|| normalize_release_date(fallback.and_then(|info| info.release_date.as_deref())));

    Ok(GameMetadata {
        title_name: first_available(
            original.and_then(|info| info.title_name.as_deref()),
            fallback.and_then(|info| info.title.as_deref()),
        ),
        description: first_available(
            original.and_then(|info| info.description.as_deref()),
            fallback.and_then(|info| info.description.as_deref()),
        ),
        publisher: first_available(
            original.and_then(|info| info.publisher.as_deref()),
            fallback.and_then(|info| info.publisher.as_deref()),
        ),
        developer: first_available(
            original.and_then(|info| info.developer.as_deref()),
            fallback.and_then(|info| info.developer.as_deref()),
        ),
        release_date,
        live_rating: parse_live_rating(fallback.and_then(|info| info.user_rating.as_deref())),
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn original() -> OriginalXboxGameInfo {
        OriginalXboxGameInfo {
            title_id: "5345080B".into(),
            title_name: Some("Halo: Combat Evolved".into()),
            description: Some("Original Xbox synopsis".into()),
            publisher: Some("Microsoft".into()),
            developer: None,
            release_date: Some("15 November 2001".into()),
            genre: Some("Action".into()),
        }
    }

    fn fallback() -> GameInfo {
        GameInfo {
            title_id: "5345080B".into(),
            title: Some("Halo Combat Evolved".into()),
            description: Some("x360db description".into()),
            developer: Some("Bungie".into()),
            publisher: Some("Microsoft Game Studios".into()),
            release_date: Some("2001-11-15".into()),
            user_rating: Some("4.7".into()),
            ..GameInfo::default()
        }
    }

    #[test]
    fn original_xbox_values_take_precedence_and_x360db_fills_gaps_and_rating() {
        let merged = merge_metadata("0x5345080B", Some(&original()), Some(&fallback())).unwrap();

        assert_eq!(merged.title_name.as_deref(), Some("Halo: Combat Evolved"));
        assert_eq!(
            merged.description.as_deref(),
            Some("Original Xbox synopsis")
        );
        assert_eq!(merged.publisher.as_deref(), Some("Microsoft"));
        assert_eq!(merged.developer.as_deref(), Some("Bungie"));
        assert_eq!(merged.release_date.as_deref(), Some("2001-11-15"));
        assert_eq!(merged.live_rating, Some(4.7));
    }

    #[test]
    fn fallback_only_is_usable_when_original_title_id_is_not_found() {
        let merged = merge_metadata("5345080B", None, Some(&fallback())).unwrap();

        assert_eq!(merged.title_name.as_deref(), Some("Halo Combat Evolved"));
        assert_eq!(merged.developer.as_deref(), Some("Bungie"));
        assert_eq!(merged.live_rating, Some(4.7));
    }

    #[test]
    fn empty_fallback_values_do_not_replace_original_metadata() {
        let mut fallback = fallback();
        fallback.title = Some("  ".into());
        fallback.description = Some(String::new());
        fallback.publisher = None;
        fallback.developer = Some("Bungie".into());

        let merged = merge_metadata("5345080B", Some(&original()), Some(&fallback)).unwrap();

        assert_eq!(merged.title_name.as_deref(), Some("Halo: Combat Evolved"));
        assert_eq!(
            merged.description.as_deref(),
            Some("Original Xbox synopsis")
        );
        assert_eq!(merged.publisher.as_deref(), Some("Microsoft"));
        assert_eq!(merged.developer.as_deref(), Some("Bungie"));
    }

    #[test]
    fn mismatched_provider_title_ids_are_rejected() {
        let mut wrong = fallback();
        wrong.title_id = "4D5307E6".into();
        assert!(merge_metadata("5345080B", Some(&original()), Some(&wrong)).is_err());

        let mut wrong_original = original();
        wrong_original.title_id = "4D5307E6".into();
        assert!(merge_metadata("5345080B", Some(&wrong_original), None).is_err());
    }

    #[test]
    fn invalid_or_missing_live_ratings_are_ignored() {
        for value in [
            None,
            Some(""),
            Some("NaN"),
            Some("inf"),
            Some("-0.1"),
            Some("5.1"),
        ] {
            assert_eq!(parse_live_rating(value), None);
        }
        assert_eq!(parse_live_rating(Some("4.25")), Some(4.25));
    }

    #[test]
    fn release_dates_normalize_common_workbook_formats() {
        assert_eq!(
            normalize_release_date(Some("2001-11-15")).as_deref(),
            Some("2001-11-15")
        );
        assert_eq!(
            normalize_release_date(Some("15 November 2001")).as_deref(),
            Some("2001-11-15")
        );
        assert_eq!(
            normalize_release_date(Some("Mar 26, 2002")).as_deref(),
            Some("2002-03-26")
        );
        assert_eq!(
            normalize_release_date(Some("03/26/2002")).as_deref(),
            Some("2002-03-26")
        );
        assert_eq!(
            normalize_release_date(Some("2001/11/15")).as_deref(),
            Some("2001-11-15")
        );
        assert_eq!(
            normalize_release_date(Some("2001-11-15T00:00:00Z")).as_deref(),
            Some("2001-11-15")
        );
        assert_eq!(
            normalize_release_date(Some("2001")).as_deref(),
            Some("2001-01-01")
        );
        assert!(normalize_release_date(Some("31/02/2002")).is_none());
    }

    #[test]
    fn release_date_normalization_accepts_excel_ole_serial_values() {
        assert_eq!(
            normalize_release_date(Some("37210")).as_deref(),
            Some("2001-11-15")
        );
        assert_eq!(
            normalize_release_date(Some("37210.75")).as_deref(),
            Some("2001-11-15")
        );
        assert!(normalize_release_date(Some("0")).is_none());
        assert!(normalize_release_date(Some("100001")).is_none());
    }

    #[test]
    fn live_rating_uses_invariant_decimal_parsing_and_preserves_precision() {
        assert_eq!(
            parse_live_rating(Some("4.123456789012345")),
            Some(4.123456789012345)
        );
        assert_eq!(parse_live_rating(Some("4,7")), None);
    }

    #[test]
    fn invalid_original_release_date_falls_back_to_valid_x360db_date() {
        let mut original = original();
        original.release_date = Some("31/02/2002".into());
        let merged = merge_metadata("5345080B", Some(&original), Some(&fallback())).unwrap();

        assert_eq!(merged.release_date.as_deref(), Some("2001-11-15"));
    }

    #[test]
    fn x360db_fallback_is_considered_even_when_original_fields_are_present_for_rating() {
        assert!(should_query_x360db_fallback(Some(&original())));
        assert!(should_query_x360db_fallback(None));
    }
}
