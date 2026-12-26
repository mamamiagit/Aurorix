//! MobCat Title ID database validation and lookup.

use super::titles::{clean_display_name, normalize_game_name, normalize_header};
use rusqlite::{types::ValueRef, Connection, OpenFlags};
use std::{collections::BTreeMap, fs::File, io::Read, path::Path};

#[derive(Clone, Debug, PartialEq, Eq)]
pub(super) struct MobCatTitle {
    pub name: String,
    pub publisher: Option<String>,
}

struct Schema {
    table: String,
    id: String,
    name: String,
    publisher: Option<String>,
}

fn quote(identifier: &str) -> String {
    format!("\"{}\"", identifier.replace('"', "\"\""))
}

fn open(path: &Path) -> Result<Connection, String> {
    let connection = Connection::open_with_flags(
        path,
        OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_NO_MUTEX,
    )
    .map_err(|error| error.to_string())?;
    // The database is downloaded, so its views must not call unsafe SQL functions.
    connection
        .pragma_update(None, "trusted_schema", false)
        .map_err(|error| error.to_string())?;
    Ok(connection)
}

fn text_column(connection: &Connection, sql: &str, index: usize) -> Result<Vec<String>, String> {
    let mut statement = connection.prepare(sql).map_err(|error| error.to_string())?;
    let rows = statement
        .query_map([], |row| row.get::<_, String>(index))
        .map_err(|error| error.to_string())?;
    rows.collect::<rusqlite::Result<_>>()
        .map_err(|error| error.to_string())
}

fn schema(connection: &Connection) -> Result<Schema, String> {
    let tables = text_column(
        connection,
        "SELECT name FROM sqlite_master WHERE type IN ('table', 'view') ORDER BY name",
        0,
    )?;
    let table = tables
        .iter()
        .find(|name| matches!(normalize_header(name).as_str(), "titleids" | "titleid"))
        .ok_or_else(|| {
            format!(
                "MobCat database has no TitleIDs table. Found: {}",
                tables.join(", ")
            )
        })?;
    let columns = text_column(
        connection,
        &format!("PRAGMA table_info({})", quote(table)),
        1,
    )?;
    let find = |aliases: &[&str]| {
        columns
            .iter()
            .find(|column| aliases.contains(&normalize_header(column).as_str()))
            .cloned()
    };
    let id = find(&["titleid"]);
    let name =
        find(&["fullname", "engname", "englishname", "gamename"]).or_else(|| find(&["titlename"]));
    let (Some(id), Some(name)) = (id, name) else {
        return Err(format!(
            "MobCat database table '{table}' has unexpected columns. Found: {}",
            columns.join(", ")
        ));
    };
    Ok(Schema {
        table: table.clone(),
        id,
        name,
        publisher: find(&["publisher"]),
    })
}

/// Checks the file type, SQLite integrity and required table and columns.
pub(super) fn validate(path: &Path) -> Result<(), String> {
    let mut header = [0_u8; 16];
    File::open(path)
        .and_then(|mut file| file.read_exact(&mut header))
        .map_err(|_| "not a SQLite database".to_owned())?;
    if &header != b"SQLite format 3\0" {
        return Err("not a SQLite database".into());
    }
    let connection = open(path)?;
    let check: String = connection
        .query_row("PRAGMA quick_check", [], |row| row.get(0))
        .map_err(|error| format!("SQLite integrity check failed: {error}"))?;
    if !check.eq_ignore_ascii_case("ok") {
        return Err("SQLite integrity check failed".into());
    }
    schema(&connection).map(|_| ())
}

fn value_text(value: ValueRef<'_>) -> Option<String> {
    let text = match value {
        ValueRef::Text(bytes) => String::from_utf8_lossy(bytes).into_owned(),
        ValueRef::Integer(number) => number.to_string(),
        ValueRef::Real(number) => number.to_string(),
        ValueRef::Null | ValueRef::Blob(_) => return None,
    };
    (!text.trim().is_empty()).then_some(text)
}

pub(super) fn lookup(path: &Path, title_id: &str) -> Result<Option<MobCatTitle>, String> {
    let connection = open(path)?;
    let schema = schema(&connection)?;
    let publisher = schema
        .publisher
        .as_deref()
        .map_or_else(|| "NULL".to_owned(), quote);
    let mut statement = connection
        .prepare(&format!(
            "SELECT {}, {publisher} FROM {} WHERE REPLACE(REPLACE(UPPER({}), '0X', ''), ' ', '') = ?1",
            quote(&schema.name),
            quote(&schema.table),
            quote(&schema.id),
        ))
        .map_err(|error| error.to_string())?;
    let rows = statement
        .query_map([title_id], |row| {
            Ok((value_text(row.get_ref(0)?), value_text(row.get_ref(1)?)))
        })
        .map_err(|error| error.to_string())?;

    let mut candidates = Vec::new();
    for row in rows {
        if let (Some(name), publisher) = row.map_err(|error| error.to_string())? {
            candidates.push(MobCatTitle { name, publisher });
        }
    }
    Ok(most_common(candidates))
}

/// A Title ID is shared by regional discs, demos and bonus discs. Picks the most frequent
/// cleaned name (ties broken by name), then that name's most frequent publisher.
fn most_common(candidates: Vec<MobCatTitle>) -> Option<MobCatTitle> {
    let mut groups = BTreeMap::<String, Vec<MobCatTitle>>::new();
    for candidate in candidates {
        let key = normalize_game_name(&clean_display_name(&candidate.name));
        if !key.is_empty() {
            groups.entry(key).or_default().push(candidate);
        }
    }
    let mut best: Option<Vec<MobCatTitle>> = None;
    for group in groups.into_values() {
        if best.as_ref().is_none_or(|best| group.len() > best.len()) {
            best = Some(group);
        }
    }
    let group = best?;
    let count = |publisher: &Option<String>| {
        group
            .iter()
            .filter(|other| {
                other.publisher.as_deref().unwrap_or("") == publisher.as_deref().unwrap_or("")
            })
            .count()
    };
    let mut chosen = 0;
    for index in 1..group.len() {
        if count(&group[index].publisher) > count(&group[chosen].publisher) {
            chosen = index;
        }
    }
    group.into_iter().nth(chosen)
}
