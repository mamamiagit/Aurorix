//! Title and header normalization shared by both sources, matching the C# client.

use regex::Regex;
use std::sync::LazyLock;

fn pattern(value: &str) -> Regex {
    Regex::new(value).expect("constant regular expression")
}

static SUFFIXES: LazyLock<[Regex; 3]> = LazyLock::new(|| {
    [
        pattern(
            r"(?i)\s*\((?:En|Ja|Fr|De|Es|It|Zh|Ko|Nl|Sv|No|Da|Fi|Pt|Ru|Pl|Cs|Hu|El|He|Ar)(?:,[A-Za-z]+)*\)\s*$",
        ),
        pattern(r"(?i)\s*\(Rev(?:ision)?\s*\d+\)\s*$"),
        pattern(
            r"(?i)\s*\((USA|US|World|Europe|PAL|NTSC|Japan|JPN|Asia|Korea|Australia|Germany|France|Italy|Spain)(?:\s+[^()]*)?\)\s*$",
        ),
    ]
});
static NOT_LETTER_OR_DIGIT: LazyLock<Regex> = LazyLock::new(|| pattern(r"[^\p{L}\p{Nd}]"));
static NOT_LETTER_DIGIT_OR_SPACE: LazyLock<Regex> = LazyLock::new(|| pattern(r"[^\p{L}\p{Nd}\s]"));

/// Single-character lowercasing, like .NET's `ToLowerInvariant`.
fn lowercase(value: &str) -> String {
    value
        .chars()
        .map(|character| character.to_lowercase().next().unwrap_or(character))
        .collect()
}

/// Removes trailing language, revision and region markers.
pub(super) fn clean_display_name(name: &str) -> String {
    SUFFIXES
        .iter()
        .fold(name.to_owned(), |name, suffix| {
            suffix.replace(&name, "").into_owned()
        })
        .trim()
        .to_owned()
}

pub(super) fn normalize_header(value: &str) -> String {
    lowercase(&NOT_LETTER_OR_DIGIT.replace_all(value, ""))
}

/// Lowercases, drops punctuation, collapses spaces and ignores a leading "the".
pub(super) fn normalize_game_name(value: &str) -> String {
    let lowered = lowercase(value);
    let cleaned = NOT_LETTER_DIGIT_OR_SPACE
        .replace_all(&lowered, "")
        .split(' ')
        .filter(|word| !word.is_empty())
        .collect::<Vec<_>>()
        .join(" ");
    cleaned
        .strip_prefix("the ")
        .map(str::to_owned)
        .unwrap_or(cleaned)
}

pub(super) fn normalize_synopsis_title(value: &str) -> String {
    normalize_game_name(&clean_display_name(value))
}
