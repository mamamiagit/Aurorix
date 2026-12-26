//! Validation and ingestion of the synopsis workbook (an Office Open XML spreadsheet).

use super::titles::{normalize_header, normalize_synopsis_title};
use percent_encoding::percent_decode_str;
use roxmltree::{Document, Node, ParsingOptions};
use std::{
    collections::HashMap,
    io::{Cursor, Read},
};
use zip::ZipArchive;

const SPREADSHEET: &str = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
const PACKAGE_RELATIONSHIPS: &str = "http://schemas.openxmlformats.org/package/2006/relationships";
const OFFICE_RELATIONSHIPS: &str =
    "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
const WORKSHEET_TYPE: &str =
    "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet";

const MAX_ZIP_ENTRIES: usize = 1024;
const MAX_XML_ENTRY_BYTES: u64 = 32 * 1024 * 1024;
const MAX_XML_TOTAL_BYTES: u64 = 128 * 1024 * 1024;

const TITLE_HEADERS: &[&str] = &[
    "title",
    "titlename",
    "gametitle",
    "gamename",
    "xboxgametitle",
    "name",
    "engname",
    "englishname",
    "englishtitle",
    "fulltitle",
];
/// Metadata columns, in `SynopsisFields` order. Each entry is (label, accepted headers).
const FIELD_HEADERS: [(&str, &[&str]); 5] = [
    (
        "overview/synopsis",
        &["synopsis", "description", "plot", "overview", "summary"],
    ),
    ("publisher", &["publisher", "publishedby"]),
    ("developer", &["developer", "developedby"]),
    ("release_date", &["releasedate", "released", "date"]),
    ("genre", &["genre", "genres"]),
];

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub(super) struct SynopsisFields {
    pub description: Option<String>,
    pub publisher: Option<String>,
    pub developer: Option<String>,
    pub release_date: Option<String>,
    pub genre: Option<String>,
}

pub(super) type SynopsisIndex = HashMap<String, SynopsisFields>;

/// One row as (column index, value) pairs in document order.
type Row = Vec<(usize, Option<String>)>;

struct Package<'a> {
    archive: ZipArchive<Cursor<&'a [u8]>>,
    names: Vec<String>,
    total_bytes: u64,
}

impl Package<'_> {
    fn contains(&self, name: &str) -> bool {
        self.names.iter().any(|entry| entry == name)
    }

    /// Reads one XML part, counting the bytes actually decompressed against both limits.
    /// Reading to the end also verifies the entry's CRC.
    fn text(&mut self, name: &str) -> Result<String, String> {
        let limit = MAX_XML_ENTRY_BYTES.min(MAX_XML_TOTAL_BYTES - self.total_bytes);
        let too_large = || format!("workbook part '{name}' exceeds the allowed size");
        let entry = self
            .archive
            .by_name(name)
            .map_err(|error| format!("cannot open workbook part '{name}': {error}"))?;
        if entry.size() > limit {
            return Err(too_large());
        }
        let mut bytes = Vec::new();
        entry
            .take(limit + 1)
            .read_to_end(&mut bytes)
            .map_err(|error| format!("cannot read workbook part '{name}': {error}"))?;
        if bytes.len() as u64 > limit {
            return Err(too_large());
        }
        self.total_bytes += bytes.len() as u64;
        String::from_utf8(bytes).map_err(|_| format!("workbook part '{name}' is not UTF-8"))
    }
}

/// DTDs are rejected, which also rules out entity expansion and external references.
fn parse_xml<'a>(name: &str, text: &'a str) -> Result<Document<'a>, String> {
    Document::parse_with_options(
        text.trim_start_matches('\u{feff}'),
        ParsingOptions {
            allow_dtd: false,
            nodes_limit: 4_000_000,
            ..ParsingOptions::default()
        },
    )
    .map_err(|error| format!("workbook part '{name}' is not valid XML: {error}"))
}

fn is_element(node: Node<'_, '_>, namespace: &str, name: &str) -> bool {
    node.is_element()
        && node.tag_name().namespace() == Some(namespace)
        && node.tag_name().name() == name
}

fn descendant_text(node: Node<'_, '_>) -> String {
    node.descendants()
        .filter(Node::is_text)
        .filter_map(|text| text.text())
        .collect()
}

fn require_root(document: &Document<'_>, name: &str) -> Result<(), String> {
    if document.root_element().tag_name().name() == name {
        Ok(())
    } else {
        Err(format!("expected a <{name}> workbook part"))
    }
}

/// Checks that every declared sheet resolves to a worksheet part inside the package.
fn check_sheets(
    workbook: &Document<'_>,
    relationships: &Document<'_>,
    worksheets: &[String],
) -> Result<(), String> {
    let sheets: Vec<_> = workbook
        .descendants()
        .filter(|node| is_element(*node, SPREADSHEET, "sheet"))
        .collect();
    if sheets.is_empty() {
        return Err("workbook declares no sheets".into());
    }
    let base =
        reqwest::Url::parse("http://package/xl/workbook.xml").map_err(|error| error.to_string())?;
    for sheet in sheets {
        let id = sheet
            .attribute((OFFICE_RELATIONSHIPS, "id"))
            .filter(|id| !id.trim().is_empty())
            .ok_or("a sheet has no relationship ID")?;
        let mut matching = relationships.root_element().children().filter(|node| {
            is_element(*node, PACKAGE_RELATIONSHIPS, "Relationship")
                && node.attribute("Id") == Some(id)
        });
        let (Some(relationship), None) = (matching.next(), matching.next()) else {
            return Err(format!(
                "relationship '{id}' is missing or declared more than once"
            ));
        };
        if relationship.attribute("Type") != Some(WORKSHEET_TYPE)
            || relationship
                .attribute("TargetMode")
                .is_some_and(|mode| mode.eq_ignore_ascii_case("External"))
        {
            return Err(format!(
                "relationship '{id}' is not an internal worksheet relationship"
            ));
        }
        let outside = || format!("relationship '{id}' does not point to a worksheet part");
        let target = relationship
            .attribute("Target")
            .filter(|target| !target.trim().is_empty())
            .ok_or_else(outside)?;
        let url = base.join(target).map_err(|_| outside())?;
        if url.host_str() != Some("package") || url.query().is_some() || url.fragment().is_some() {
            return Err(outside());
        }
        let part = percent_decode_str(url.path().trim_start_matches('/'))
            .decode_utf8()
            .map_err(|_| outside())?;
        if !worksheets
            .iter()
            .any(|name| name.eq_ignore_ascii_case(&part))
        {
            return Err(outside());
        }
    }
    Ok(())
}

fn column_index(reference: &str) -> Option<usize> {
    let mut result = 0_usize;
    for character in reference.chars().take_while(char::is_ascii_alphabetic) {
        result = result
            .checked_mul(26)?
            .checked_add(usize::from(character.to_ascii_uppercase() as u8 - b'A') + 1)?;
    }
    result.checked_sub(1)
}

fn read_cell(cell: Node<'_, '_>, shared: &[String]) -> Option<String> {
    let kind = cell.attribute("t");
    if kind == Some("inlineStr") {
        return Some(
            cell.descendants()
                .filter(|node| is_element(*node, SPREADSHEET, "t"))
                .map(descendant_text)
                .collect(),
        );
    }
    let value = cell
        .children()
        .find(|node| is_element(*node, SPREADSHEET, "v"))
        .map(descendant_text)?;
    if kind == Some("s") {
        if let Some(text) = value
            .parse::<usize>()
            .ok()
            .and_then(|index| shared.get(index))
        {
            return Some(text.clone());
        }
    }
    Some(value)
}

fn read_row(row: Node<'_, '_>, shared: &[String]) -> Result<Row, String> {
    let mut cells = Row::new();
    for cell in row
        .children()
        .filter(|node| is_element(*node, SPREADSHEET, "c"))
    {
        let column = cell
            .attribute("r")
            .and_then(column_index)
            .ok_or("a cell has no valid reference")?;
        if cells.iter().any(|(existing, _)| *existing == column) {
            return Err("a row declares the same column twice".into());
        }
        cells.push((column, read_cell(cell, shared)));
    }
    Ok(cells)
}

fn find_column(header: &Row, aliases: &[&str]) -> Option<usize> {
    header
        .iter()
        .find(|(_, value)| {
            aliases.contains(&normalize_header(value.as_deref().unwrap_or("")).as_str())
        })
        .map(|(column, _)| *column)
}

fn value(row: &Row, column: Option<usize>) -> Option<String> {
    let column = column?;
    row.iter()
        .find(|(existing, _)| *existing == column)
        .and_then(|(_, value)| value.as_deref())
        .map(str::trim)
        .filter(|value| !value.is_empty())
        .map(str::to_owned)
}

/// Adds one worksheet's games to the index. Returns the labels of the metadata columns its
/// header row is missing, or `None` when the sheet has no title header at all.
fn index_sheet(rows: &[Row], index: &mut SynopsisIndex) -> Option<Vec<&'static str>> {
    let header_index = rows
        .iter()
        .position(|row| find_column(row, TITLE_HEADERS).is_some())?;
    let header = &rows[header_index];
    let title = find_column(header, TITLE_HEADERS);
    let columns = FIELD_HEADERS.map(|(_, aliases)| find_column(header, aliases));

    for row in &rows[header_index + 1..] {
        let Some(candidate) = value(row, title) else {
            continue;
        };
        let key = normalize_synopsis_title(&candidate);
        if key.is_empty() {
            continue;
        }
        let [description, publisher, developer, release_date, genre] =
            columns.map(|column| value(row, column));
        // Regional rows for one game are merged; the first non-empty value wins.
        let entry = index.entry(key).or_default();
        entry.description = entry.description.take().or(description);
        entry.publisher = entry.publisher.take().or(publisher);
        entry.developer = entry.developer.take().or(developer);
        entry.release_date = entry.release_date.take().or(release_date);
        entry.genre = entry.genre.take().or(genre);
    }

    Some(
        FIELD_HEADERS
            .iter()
            .zip(columns)
            .filter(|(_, column)| column.is_none())
            .map(|((label, _), _)| *label)
            .collect(),
    )
}

/// Validates the workbook's structure and required columns and builds the title index.
pub(super) fn parse(bytes: &[u8]) -> Result<SynopsisIndex, String> {
    let archive = ZipArchive::new(Cursor::new(bytes))
        .map_err(|error| format!("not an Excel workbook: {error}"))?;
    if archive.len() > MAX_ZIP_ENTRIES {
        return Err("workbook contains too many ZIP entries".into());
    }
    let names = archive
        .file_names()
        .map(|name| name.map(|name| name.into_owned()))
        .collect::<Result<Vec<String>, _>>()
        .map_err(|error| format!("not an Excel workbook: {error}"))?;
    let mut package = Package {
        archive,
        names,
        total_bytes: 0,
    };

    const CONTENT_TYPES: &str = "[Content_Types].xml";
    const WORKBOOK: &str = "xl/workbook.xml";
    const RELATIONSHIPS: &str = "xl/_rels/workbook.xml.rels";
    const SHARED_STRINGS: &str = "xl/sharedStrings.xml";
    if ![CONTENT_TYPES, WORKBOOK, RELATIONSHIPS]
        .iter()
        .all(|name| package.contains(name))
    {
        return Err("not an Excel workbook: required parts are missing".into());
    }
    require_root(
        &parse_xml(CONTENT_TYPES, &package.text(CONTENT_TYPES)?)?,
        "Types",
    )?;

    let mut worksheets: Vec<String> = package
        .names
        .iter()
        .filter(|name| {
            let name = name.to_ascii_lowercase();
            name.starts_with("xl/worksheets/sheet") && name.ends_with(".xml")
        })
        .cloned()
        .collect();
    worksheets.sort_by_key(|name| name.to_ascii_uppercase());
    if worksheets.is_empty() {
        return Err("workbook has no worksheet parts".into());
    }
    {
        let workbook_text = package.text(WORKBOOK)?;
        let relationships_text = package.text(RELATIONSHIPS)?;
        let workbook = parse_xml(WORKBOOK, &workbook_text)?;
        let relationships = parse_xml(RELATIONSHIPS, &relationships_text)?;
        require_root(&workbook, "workbook")?;
        require_root(&relationships, "Relationships")?;
        check_sheets(&workbook, &relationships, &worksheets)?;
    }

    let mut shared = Vec::new();
    if package.contains(SHARED_STRINGS) {
        let text = package.text(SHARED_STRINGS)?;
        let document = parse_xml(SHARED_STRINGS, &text)?;
        if !is_element(document.root_element(), SPREADSHEET, "sst") {
            return Err("shared strings part has the wrong root element".into());
        }
        shared = document
            .descendants()
            .filter(|node| is_element(*node, SPREADSHEET, "si"))
            .map(|item| {
                item.descendants()
                    .filter(|node| is_element(*node, SPREADSHEET, "t"))
                    .map(descendant_text)
                    .collect::<String>()
            })
            .collect();
    }

    let mut index = SynopsisIndex::new();
    let mut complete_sheet = false;
    let mut closest_missing: Option<Vec<&str>> = None;
    for name in &worksheets {
        let text = package.text(name)?;
        let document = parse_xml(name, &text)?;
        let root = document.root_element();
        if !is_element(root, SPREADSHEET, "worksheet")
            || !root
                .children()
                .any(|node| is_element(node, SPREADSHEET, "sheetData"))
        {
            return Err(format!("workbook part '{name}' is not a worksheet"));
        }
        let rows = document
            .descendants()
            .filter(|node| is_element(*node, SPREADSHEET, "row"))
            .map(|row| read_row(row, &shared))
            .collect::<Result<Vec<_>, _>>()?;
        if let Some(missing) = index_sheet(&rows, &mut index) {
            complete_sheet |= missing.is_empty();
            if closest_missing
                .as_ref()
                .is_none_or(|closest| missing.len() < closest.len())
            {
                closest_missing = Some(missing);
            }
        }
    }

    if !complete_sheet {
        return Err(match closest_missing {
            Some(missing) => format!(
                "workbook is missing required column(s): {}",
                missing.join(", ")
            ),
            None => "workbook is missing required column(s): title".into(),
        });
    }
    if index.is_empty() {
        return Err("workbook contains no games".into());
    }
    Ok(index)
}
