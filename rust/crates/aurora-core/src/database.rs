use crate::{AssetError, Result};
use rusqlite::OptionalExtension;
use rusqlite::{
    params,
    types::{Value, ValueRef},
    Connection, OpenFlags,
};
use std::{
    collections::{BTreeSet, HashSet},
    fs::{self, OpenOptions},
    io,
    io::Write,
    path::{Path, PathBuf},
    sync::atomic::{AtomicBool, AtomicU64, Ordering},
    time::{SystemTime, UNIX_EPOCH},
};

static DATABASE_COPY_SEQUENCE: AtomicU64 = AtomicU64::new(0);

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct DatabaseColumn {
    pub name: String,
    pub data_type: String,
    pub not_null: bool,
    pub primary_key: bool,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum DatabaseValueType {
    Null,
    Integer,
    Real,
    Text,
    Blob,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct DatabasePage {
    pub columns: Vec<String>,
    pub column_types: Vec<String>,
    pub row_ids: Vec<i64>,
    pub rows: Vec<Vec<Option<String>>>,
    pub blob_cells: Vec<Vec<bool>>,
    pub value_types: Vec<Vec<DatabaseValueType>>,
    pub total_rows: u64,
}
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct MetadataChange {
    pub table: String,
    /// Normalized numeric Xbox Title ID. Included so a preview cannot be applied
    /// after a row has been reassigned to a different game.
    pub title_id: i64,
    pub row_id: i64,
    pub field: String,
    pub old_value: Option<String>,
    pub new_value: String,
}
#[derive(Clone, Debug, Default)]
pub struct GameMetadata {
    pub title_name: Option<String>,
    pub description: Option<String>,
    pub publisher: Option<String>,
    pub developer: Option<String>,
    pub release_date: Option<String>,
    pub live_rating: Option<f64>,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct MetadataFieldSelection {
    pub title_name: bool,
    pub description: bool,
    pub publisher: bool,
    pub developer: bool,
    pub release_date: bool,
    pub live_rating: bool,
    /// The current x360db metadata endpoint has no rater-count field. This remains selectable
    /// for compatible future sources, but is ignored when no provider supplies a value.
    pub live_raters: bool,
}

impl Default for MetadataFieldSelection {
    fn default() -> Self {
        Self::all()
    }
}

impl MetadataFieldSelection {
    pub const fn all() -> Self {
        Self {
            title_name: true,
            description: true,
            publisher: true,
            developer: true,
            release_date: true,
            live_rating: true,
            live_raters: true,
        }
    }

    pub fn any(self) -> bool {
        self.title_name
            || self.description
            || self.publisher
            || self.developer
            || self.release_date
            || self.live_rating
            || self.live_raters
    }

    fn includes(self, field: &str) -> bool {
        match field {
            "TitleName" => self.title_name,
            "Description" => self.description,
            "Publisher" => self.publisher,
            "Developer" => self.developer,
            "ReleaseDate" => self.release_date,
            "LiveRating" => self.live_rating,
            "LiveRaters" => self.live_raters,
            _ => false,
        }
    }
}

#[derive(Clone, Debug)]
pub struct MetadataBatchItem {
    pub title_id: String,
    pub metadata: GameMetadata,
    pub source: String,
}

#[derive(Clone, Debug)]
pub struct MetadataBatchPreview {
    pub title_id: String,
    pub current_title_name: Option<String>,
    pub source: String,
    pub changes: Vec<MetadataChange>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum MetadataBatchApplyState {
    Applied,
    NoChanges,
    Failed,
    Cancelled,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct MetadataBatchApplyResult {
    pub title_id: String,
    pub state: MetadataBatchApplyState,
    pub updated_rows: usize,
    pub message: String,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct MetadataFieldSelection {
    pub title_name: bool,
    pub description: bool,
    pub publisher: bool,
    pub developer: bool,
    pub release_date: bool,
    pub live_rating: bool,
    /// The current x360db metadata endpoint has no rater-count field. This remains selectable
    /// for compatible future sources, but is ignored when no provider supplies a value.
    pub live_raters: bool,
}

impl Default for MetadataFieldSelection {
    fn default() -> Self {
        Self::all()
    }
}

impl MetadataFieldSelection {
    pub const fn all() -> Self {
        Self {
            title_name: true,
            description: true,
            publisher: true,
            developer: true,
            release_date: true,
            live_rating: true,
            live_raters: true,
        }
    }

    pub fn any(self) -> bool {
        self.title_name
            || self.description
            || self.publisher
            || self.developer
            || self.release_date
            || self.live_rating
            || self.live_raters
    }

    fn includes(self, field: &str) -> bool {
        match field {
            "TitleName" => self.title_name,
            "Description" => self.description,
            "Publisher" => self.publisher,
            "Developer" => self.developer,
            "ReleaseDate" => self.release_date,
            "LiveRating" => self.live_rating,
            "LiveRaters" => self.live_raters,
            _ => false,
        }
    }
}

#[derive(Clone, Debug)]
pub struct MetadataBatchItem {
    pub title_id: String,
    pub metadata: GameMetadata,
    pub source: String,
}

#[derive(Clone, Debug)]
pub struct MetadataBatchPreview {
    pub title_id: String,
    pub current_title_name: Option<String>,
    pub source: String,
    pub changes: Vec<MetadataChange>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum MetadataBatchApplyState {
    Applied,
    NoChanges,
    Failed,
    Cancelled,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct MetadataBatchApplyResult {
    pub title_id: String,
    pub state: MetadataBatchApplyState,
    pub updated_rows: usize,
    pub message: String,
}

pub struct ContentDatabase {
    connection: Connection,
    path: PathBuf,
    last_recovery_backup: Option<PathBuf>,
}

impl ContentDatabase {
    pub fn open(path: impl AsRef<Path>) -> Result<Self> {
        // Opening a missing content.db must fail instead of silently creating an empty database
        // at the selected path.
        let path = path.as_ref();
        let canonical_path = fs::canonicalize(path).map_err(|error| {
            AssetError::Database(format!(
                "could not resolve database path {}: {error}",
                path.display()
            ))
        })?;
        let connection = Connection::open_with_flags(path, OpenFlags::SQLITE_OPEN_READ_WRITE)
            .map_err(db_error)?;
        connection
            .busy_timeout(std::time::Duration::from_secs(5))
            .map_err(db_error)?;
        Ok(Self {
            connection,
            path: canonical_path,
            last_recovery_backup: None,
        })
    }

    /// Creates a consistent SQLite backup, including committed WAL contents.
    ///
    /// The destination is created exclusively. Existing backup files are never overwritten.
    /// A failed backup is removed, and a completed backup must pass PRAGMA quick_check.
    pub fn backup_to(&self, path: impl AsRef<Path>) -> Result<()> {
        let path = path.as_ref();
        if same_path(path, &self.path)? {
            return Err(AssetError::Database(
                "backup destination must not be the open source database".into(),
            ));
        }
        backup_connection_to_path(&self.connection, path)
    }

    /// Creates a unique, verified recovery copy beside the currently open database.
    pub fn create_recovery_backup(&mut self) -> Result<PathBuf> {
        self.last_recovery_backup = None;
        let path = unique_database_copy_path(&self.path, "backup")?;
        self.backup_to(&path)?;
        self.last_recovery_backup = Some(path.clone());
        Ok(path)
    }

    pub fn last_recovery_backup_path(&self) -> Option<&Path> {
        self.last_recovery_backup.as_deref()
    }

    /// Restores a validated backup into the open database using SQLite's online backup API.
    /// A verified rollback snapshot of the current database is retained before replacement.
    /// The source backup is read-only and is never modified.
    pub fn restore_from_backup(&mut self, backup_path: impl AsRef<Path>) -> Result<PathBuf> {
        let backup_path = backup_path.as_ref();
        if same_path(backup_path, &self.path)? {
            return Err(AssetError::Database(
                "restore source must be a separate backup file".into(),
            ));
        }
        validate_database_file(backup_path)?;

        let rollback_path = self.create_recovery_backup()?;
        let restored_temp = unique_database_copy_path(&self.path, "restore")?;
        let restore_result = (|| -> Result<()> {
            {
                let source =
                    Connection::open_with_flags(backup_path, OpenFlags::SQLITE_OPEN_READ_ONLY)
                        .map_err(db_error)?;
                source
                    .busy_timeout(std::time::Duration::from_secs(5))
                    .map_err(db_error)?;
                backup_connection_to_path(&source, &restored_temp)?;
            }
            validate_database_file(&restored_temp)?;
            {
                let source =
                    Connection::open_with_flags(&restored_temp, OpenFlags::SQLITE_OPEN_READ_ONLY)
                        .map_err(db_error)?;
                {
                    let backup = rusqlite::backup::Backup::new(&source, &mut self.connection)
                        .map_err(db_error)?;
                    backup
                        .run_to_completion(8, std::time::Duration::from_millis(100), None)
                        .map_err(db_error)?;
                }
            }
            validate_connection(&self.connection)
        })();

        let _ = fs::remove_file(&restored_temp);
        if let Err(restore_error) = restore_result {
            let rollback_result = (|| -> Result<()> {
                let rollback =
                    Connection::open_with_flags(&rollback_path, OpenFlags::SQLITE_OPEN_READ_ONLY)
                        .map_err(db_error)?;
                {
                    let backup = rusqlite::backup::Backup::new(&rollback, &mut self.connection)
                        .map_err(db_error)?;
                    backup
                        .run_to_completion(8, std::time::Duration::from_millis(100), None)
                        .map_err(db_error)?;
                }
                validate_connection(&self.connection)
            })();
            return match rollback_result {
                Ok(()) => Err(AssetError::Database(format!(
                    "restore failed and the original database was recovered. Recovery copy retained at {}. Restore error: {restore_error}",
                    rollback_path.display()
                ))),
                Err(rollback_error) => Err(AssetError::Database(format!(
                    "restore failed and rollback also failed. Do not use the database until it is recovered. Original database recovery copy: {}. Restore error: {restore_error}. Rollback error: {rollback_error}",
                    rollback_path.display()
                ))),
            };
        }

        Ok(rollback_path)
    }

    pub fn table_names(&self) -> Result<Vec<String>> {
        let mut statement = self.connection.prepare("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name").map_err(db_error)?;
        let rows = statement
            .query_map([], |row| row.get::<_, String>(0))
            .map_err(db_error)?;
        rows.collect::<rusqlite::Result<Vec<_>>>().map_err(db_error)
    }

    pub fn columns(&self, table: &str) -> Result<Vec<DatabaseColumn>> {
        validate_identifier(table)?;
        let mut statement = self
            .connection
            .prepare(&format!("PRAGMA table_info({})", quote_identifier(table)))
            .map_err(db_error)?;
        let rows = statement
            .query_map([], |row| {
                Ok(DatabaseColumn {
                    name: row.get(1)?,
                    data_type: row.get::<_, Option<String>>(2)?.unwrap_or_default(),
                    not_null: row.get::<_, i64>(3)? != 0,
                    primary_key: row.get::<_, i64>(5)? != 0,
                })
            })
            .map_err(db_error)?;
        rows.collect::<rusqlite::Result<Vec<_>>>().map_err(db_error)
    }

    pub fn page(&self, table: &str, limit: u32, offset: u64) -> Result<DatabasePage> {
        validate_identifier(table)?;
        let columns = self.columns(table)?;
        if columns.is_empty() {
            return Err(AssetError::Database(format!(
                "table '{table}' does not exist"
            )));
        }
        let quoted = quote_identifier(table);
        if table_uses_without_rowid(&self.connection, table)? {
            return Err(AssetError::Database(format!(
                "table '{table}' uses WITHOUT ROWID; the current editor requires rowid-based tables and cannot safely edit it"
            )));
        }
        let total_rows: i64 = self
            .connection
            .query_row(&format!("SELECT COUNT(*) FROM {quoted}"), [], |row| {
                row.get(0)
            })
            .map_err(db_error)?;
        let total_rows = u64::try_from(total_rows)
            .map_err(|_| AssetError::Database("negative SQLite row count".into()))?;
        let offset = i64::try_from(offset)
            .map_err(|_| AssetError::Database("row offset is too large".into()))?;
        let names = columns
            .iter()
            .map(|column| column.name.clone())
            .collect::<Vec<_>>();
        let column_types = columns
            .iter()
            .map(|column| column.data_type.clone())
            .collect::<Vec<_>>();
        let mut statement = self
            .connection
            .prepare(&format!("SELECT rowid, * FROM {quoted} LIMIT ?1 OFFSET ?2"))
            .map_err(db_error)?;
        let width = names.len();
        let records = statement
            .query_map(params![limit.clamp(1, 500), offset], |row| {
                let row_id = row.get::<_, i64>(0)?;
                let mut values = Vec::with_capacity(width);
                let mut blob_cells = Vec::with_capacity(width);
                let mut value_types = Vec::with_capacity(width);
                for index in 0..width {
                    let (value, is_blob, value_type) = match row.get_ref(index + 1)? {
                        ValueRef::Null => (None, false, DatabaseValueType::Null),
                        ValueRef::Integer(v) => {
                            (Some(v.to_string()), false, DatabaseValueType::Integer)
                        }
                        ValueRef::Real(v) => (Some(v.to_string()), false, DatabaseValueType::Real),
                        ValueRef::Text(v) => (
                            Some(String::from_utf8_lossy(v).into_owned()),
                            false,
                            DatabaseValueType::Text,
                        ),
                        ValueRef::Blob(v) => (
                            Some(format!("<{} bytes of binary data>", v.len())),
                            true,
                            DatabaseValueType::Blob,
                        ),
                    };
                    values.push(value);
                    blob_cells.push(is_blob);
                    value_types.push(value_type);
                }
                Ok((row_id, values, blob_cells, value_types))
            })
            .map_err(db_error)?;
        let records = records
            .collect::<rusqlite::Result<Vec<_>>>()
            .map_err(db_error)?;
        let mut row_ids = Vec::with_capacity(records.len());
        let mut rows = Vec::with_capacity(records.len());
        let mut blob_cells = Vec::with_capacity(records.len());
        let mut value_types = Vec::with_capacity(records.len());
        for (row_id, values, blobs, types) in records {
            row_ids.push(row_id);
            rows.push(values);
            blob_cells.push(blobs);
            value_types.push(types);
        }
        Ok(DatabasePage {
            columns: names,
            column_types,
            row_ids,
            rows,
            blob_cells,
            value_types,
            total_rows,
        })
    }

    /// Saves edited cell values for rows loaded by page(). Only changed cells are updated.
    pub fn save_changes(
        &mut self,
        table: &str,
        original: &DatabasePage,
        current: &DatabasePage,
    ) -> Result<usize> {
        self.last_recovery_backup = None;
        validate_identifier(table)?;
        if table_uses_without_rowid(&self.connection, table)? {
            return Err(AssetError::Database(format!(
                "table '{table}' uses WITHOUT ROWID; the current editor requires rowid-based tables and cannot safely edit it"
            )));
        }
        let live_columns = self.columns(table)?;
        let schema_matches = live_columns.len() == original.columns.len()
            && live_columns
                .iter()
                .zip(&original.columns)
                .zip(&original.column_types)
                .all(|((column, name), data_type)| {
                    column.name == *name && column.data_type == *data_type
                });
        if !schema_matches {
            return Err(AssetError::Database(format!(
                "the schema of table '{table}' changed after it was loaded; reload the table before saving"
            )));
        }
        if table_uses_without_rowid(&self.connection, table)? {
            return Err(AssetError::Database(format!(
                "table '{table}' uses WITHOUT ROWID; the current editor requires rowid-based tables and cannot safely edit it"
            )));
        }
        let live_columns = self.columns(table)?;
        let schema_matches = live_columns.len() == original.columns.len()
            && live_columns
                .iter()
                .zip(&original.columns)
                .zip(&original.column_types)
                .all(|((column, name), data_type)| {
                    column.name == *name && column.data_type == *data_type
                });
        if !schema_matches {
            return Err(AssetError::Database(format!(
                "the schema of table '{table}' changed after it was loaded; reload the table before saving"
            )));
        }
        if original.columns != current.columns
            || original.column_types.len() != original.columns.len()
            || current.column_types.len() != current.columns.len()
            || original.row_ids != current.row_ids
            || original.rows.len() != current.rows.len()
            || original.blob_cells != current.blob_cells
            || original.column_types != current.column_types
            || original.value_types != current.value_types
            || original.blob_cells.len() != original.rows.len()
            || current.blob_cells.len() != current.rows.len()
            || original.value_types.len() != original.rows.len()
            || current.value_types.len() != current.rows.len()
            || original
                .rows
                .iter()
                .any(|row| row.len() != original.columns.len())
            || current
                .rows
                .iter()
                .any(|row| row.len() != current.columns.len())
            || original
                .blob_cells
                .iter()
                .any(|row| row.len() != original.columns.len())
            || current
                .blob_cells
                .iter()
                .any(|row| row.len() != current.columns.len())
            || original
                .value_types
                .iter()
                .any(|row| row.len() != original.columns.len())
            || current
                .value_types
                .iter()
                .any(|row| row.len() != current.columns.len())
        {
            return Err(AssetError::Database(
                "table snapshot does not match the loaded table".into(),
            ));
        }
        let mut has_changes = false;
        for row_index in 0..current.rows.len() {
            for column_index in 0..current.columns.len() {
                if original.rows[row_index][column_index] != current.rows[row_index][column_index] {
                    if original.blob_cells[row_index][column_index] {
                        return Err(AssetError::Database(format!(
                            "binary column '{}' cannot be edited in the table grid",
                            current.columns[column_index]
                        )));
                    }
                    has_changes = true;
                }
            }
        }
        if !has_changes {
            return Ok(0);
        }
        self.create_recovery_backup()?;
        let tx = self.connection.transaction().map_err(db_error)?;
        let mut updated = 0usize;
        for (row_index, row_id) in current.row_ids.iter().enumerate() {
            let mut sets = Vec::new();
            let mut concurrency = Vec::new();
            let mut values = Vec::<Value>::new();
            let mut original_values = Vec::<Value>::new();
            for (column_index, column) in current.columns.iter().enumerate() {
                let original_value = original.rows[row_index][column_index].clone();
                let current_value = current.rows[row_index][column_index].clone();
                let is_blob = original.blob_cells[row_index][column_index];
                if original_value != current_value {
                    if is_blob {
                        return Err(AssetError::Database(format!(
                            "binary column '{column}' cannot be edited in the table grid"
                        )));
                    }
                    sets.push(format!("{} = ?", quote_identifier(column)));
                    values.push(cell_to_sql_value(
                        current_value.as_deref(),
                        original.value_types[row_index][column_index],
                        &original.column_types[column_index],
                        column,
                    )?);
                }
                // Compare every non-binary column using its original SQLite storage class, not
                // a textified value, so numeric values and concurrent edits remain intact.
                if !is_blob {
                    concurrency.push(format!("{} IS ?", quote_identifier(column)));
                    original_values.push(cell_to_sql_value(
                        original_value.as_deref(),
                        original.value_types[row_index][column_index],
                        &original.column_types[column_index],
                        column,
                    )?);
                }
            }
            if sets.is_empty() {
                continue;
            }
            let sql = format!(
                "UPDATE {} SET {} WHERE rowid = ? AND {}",
                quote_identifier(table),
                sets.join(", "),
                concurrency.join(" AND ")
            );
            let mut refs = values
                .iter()
                .map(|value| value as &dyn rusqlite::ToSql)
                .collect::<Vec<_>>();
            refs.push(row_id as &dyn rusqlite::ToSql);
            refs.extend(
                original_values
                    .iter()
                    .map(|value| value as &dyn rusqlite::ToSql),
            );
            let affected = tx
                .execute(&sql, rusqlite::params_from_iter(refs))
                .map_err(db_error)?;
            if affected != 1 {
                return Err(AssetError::Database(format!(
                    "row {row_id} in table '{table}' changed after it was loaded; reload before saving"
                )));
            }
            updated += affected;
        }
        tx.commit().map_err(db_error)?;
        Ok(updated)
    }

    pub fn all_title_ids_hex(&self) -> Result<Vec<String>> {
        let mut ids = BTreeSet::<u32>::new();
        let tables = self.table_names()?;
        for table in ["ContentItems", "DvdCache"] {
            if !tables.iter().any(|name| name == table) {
                continue;
            }
            let columns = self.columns(table)?;
            if !columns.iter().any(|column| column.name == "TitleId") {
                continue;
            }
            let sql = format!(
                "SELECT DISTINCT \"TitleId\" FROM {} WHERE \"TitleId\" IS NOT NULL ORDER BY \"TitleId\"",
                quote_identifier(table)
            );
            let mut statement = self.connection.prepare(&sql).map_err(db_error)?;
            let rows = statement
                .query_map([], |row| row.get::<_, i64>(0))
                .map_err(db_error)?;
            for row in rows {
                let value = row.map_err(db_error)?;
                if value <= 0 || value > i64::from(u32::MAX) {
                    continue;
                }
                ids.insert(value as u32);
            }
        }
        Ok(ids.into_iter().map(|id| format!("{id:08X}")).collect())
    }

    pub fn all_title_ids_hex(&self) -> Result<Vec<String>> {
        let mut ids = BTreeSet::<u32>::new();
        let tables = self.table_names()?;
        for table in ["ContentItems", "DvdCache"] {
            if !tables.iter().any(|name| name == table) {
                continue;
            }
            let columns = self.columns(table)?;
            if !columns.iter().any(|column| column.name == "TitleId") {
                continue;
            }
            let sql = format!(
                "SELECT DISTINCT \"TitleId\" FROM {} WHERE \"TitleId\" IS NOT NULL ORDER BY \"TitleId\"",
                quote_identifier(table)
            );
            let mut statement = self.connection.prepare(&sql).map_err(db_error)?;
            let rows = statement
                .query_map([], |row| row.get::<_, i64>(0))
                .map_err(db_error)?;
            for row in rows {
                let value = row.map_err(db_error)?;
                if value <= 0 || value > i64::from(u32::MAX) {
                    continue;
                }
                ids.insert(value as u32);
            }
        }
        Ok(ids.into_iter().map(|id| format!("{id:08X}")).collect())
    }

    pub fn preview_metadata(
        &self,
        title_id_hex: &str,
        metadata: &GameMetadata,
    ) -> Result<Vec<MetadataChange>> {
        self.preview_metadata_selected(title_id_hex, metadata, MetadataFieldSelection::all())
    }

    pub fn preview_metadata_selected(
        &self,
        title_id_hex: &str,
        metadata: &GameMetadata,
        selection: MetadataFieldSelection,
    ) -> Result<Vec<MetadataChange>> {
        if !selection.any() {
            return Err(AssetError::Database(
                "select at least one metadata field before creating a preview".into(),
            ));
        }
        self.preview_metadata_selected(title_id_hex, metadata, MetadataFieldSelection::all())
    }

    pub fn preview_metadata_selected(
        &self,
        title_id_hex: &str,
        metadata: &GameMetadata,
        selection: MetadataFieldSelection,
    ) -> Result<Vec<MetadataChange>> {
        if !selection.any() {
            return Err(AssetError::Database(
                "select at least one metadata field before creating a preview".into(),
            ));
        }
        let title_id = parse_title_id(title_id_hex)?;
        let mut changes = Vec::new();
        for table in ["ContentItems", "DvdCache"] {
            if !self.table_names()?.iter().any(|name| name == table) {
                continue;
            }
            let columns = self.columns(table)?;
            let available = columns
                .iter()
                .map(|c| c.name.as_str())
                .collect::<std::collections::HashSet<_>>();
            if !available.contains("TitleId") {
                continue;
            }
            let exists: bool = self
                .connection
                .query_row(
                    &format!(
                        "SELECT EXISTS(SELECT 1 FROM {} WHERE \"TitleId\"=?1)",
                        quote_identifier(table)
                    ),
                    [title_id],
                    |row| row.get(0),
                )
                .map_err(db_error)?;
            if !exists {
                continue;
            }
            for field in [
                "TitleName",
                "Description",
                "Publisher",
                "Developer",
                "ReleaseDate",
                "LiveRating",
                "LiveRaters",
                "LiveRaters",
            ] {
                if !selection.includes(field) || !available.contains(field) {
                    continue;
                }
                let Some(new_value) =
                    metadata_value(metadata, field).filter(|v| !v.trim().is_empty())
                else {
                    continue;
                };
                let sql = format!(
                    "SELECT rowid, CAST({} AS TEXT) FROM {} WHERE \"TitleId\"=?1 ORDER BY rowid",
                    quote_identifier(field),
                    quote_identifier(table)
                );
                let mut statement = self.connection.prepare(&sql).map_err(db_error)?;
                let rows = statement
                    .query_map([title_id], |row| {
                        Ok((row.get::<_, i64>(0)?, row.get::<_, Option<String>>(1)?))
                    })
                    .map_err(db_error)?;
                for row in rows {
                    let (row_id, old) = row.map_err(db_error)?;
                    if old.as_deref().map(str::trim) != Some(new_value.trim()) {
                        changes.push(MetadataChange {
                            table: table.to_owned(),
                            title_id,
                            row_id,
                            field: field.to_owned(),
                            old_value: old,
                            new_value: new_value.clone(),
                        });
                    }
                }
            }
        }
        Ok(changes)
    }

    /// Builds per-title previews from a batch of provider results. Each title is previewed
    /// against every matching row in both ContentItems and DvdCache.
    pub fn preview_metadata_batch(
        &self,
        items: &[MetadataBatchItem],
        selection: MetadataFieldSelection,
    ) -> Result<Vec<MetadataBatchPreview>> {
        if !selection.any() {
            return Err(AssetError::Database(
                "select at least one metadata field before creating a batch preview".into(),
            ));
        }
        let mut seen = HashSet::new();
        let mut previews = Vec::new();
        for item in items {
            let title_id = normalize_batch_title_id(&item.title_id)?;
            if !seen.insert(title_id.clone()) {
                return Err(AssetError::Database(format!(
                    "batch contains duplicate Title ID {title_id}"
                )));
            }
            let changes = self.preview_metadata_selected(&title_id, &item.metadata, selection)?;
            if changes.is_empty() {
                continue;
            }
            let current_title_name = match changes
                .iter()
                .find(|change| change.field == "TitleName")
                .and_then(|change| change.old_value.clone())
            {
                Some(name) => Some(name),
                None => self.current_title_name(&title_id)?,
            };
            previews.push(MetadataBatchPreview {
                title_id,
                current_title_name,
                source: item.source.clone(),
                changes,
            });
        }
        Ok(previews)
    }

    fn current_title_name(&self, title_id_hex: &str) -> Result<Option<String>> {
        let title_id = parse_title_id(title_id_hex)?;
        let tables = self.table_names()?;
        for table in ["ContentItems", "DvdCache"] {
            if !tables.iter().any(|name| name == table) {
                continue;
            }
            let columns = self.columns(table)?;
            if !columns.iter().any(|column| column.name == "TitleName")
                || !columns.iter().any(|column| column.name == "TitleId")
            {
                continue;
            }
            let sql = format!(
                "SELECT \"TitleName\" FROM {} WHERE \"TitleId\"=?1 ORDER BY rowid LIMIT 1",
                quote_identifier(table)
            );
            let value = self
                .connection
                .query_row(&sql, [title_id], |row| row.get::<_, Option<String>>(0))
                .optional()
                .map_err(db_error)?;
            if value.is_some() {
                return Ok(value.flatten());
            }
        }
        Ok(None)
    }

    /// Applies each title's exact preview in its own transaction. A stale title rolls back
    /// only its own rows, while later titles can still succeed. Cancellation is observed
    /// between titles and never interrupts an in-flight SQLite transaction.
    pub fn apply_preview_batch(
        &mut self,
        previews: &[MetadataBatchPreview],
        cancelled: &AtomicBool,
    ) -> Vec<MetadataBatchApplyResult> {
        self.last_recovery_backup = None;
        let mut results = Vec::with_capacity(previews.len());
        let mut backup_created = false;
        let mut backup_error = None;
        for preview in previews {
            if cancelled.load(Ordering::Acquire) {
                results.push(MetadataBatchApplyResult {
                    title_id: preview.title_id.clone(),
                    state: MetadataBatchApplyState::Cancelled,
                    updated_rows: 0,
                    message: "Cancelled before this title was applied.".into(),
                });
                continue;
            }
            if preview.changes.is_empty() {
                results.push(MetadataBatchApplyResult {
                    title_id: preview.title_id.clone(),
                    state: MetadataBatchApplyState::NoChanges,
                    updated_rows: 0,
                    message: "No metadata changes were required.".into(),
                });
                continue;
            }
            if let Some(error) = &backup_error {
                results.push(MetadataBatchApplyResult {
                    title_id: preview.title_id.clone(),
                    state: MetadataBatchApplyState::Failed,
                    updated_rows: 0,
                    message: format!(
                        "Batch was not applied because its recovery backup failed: {error}"
                    ),
                });
                continue;
            }
            if !backup_created {
                match self.create_recovery_backup() {
                    Ok(_) => backup_created = true,
                    Err(error) => {
                        let message = error.to_string();
                        backup_error = Some(message.clone());
                        results.push(MetadataBatchApplyResult {
                            title_id: preview.title_id.clone(),
                            state: MetadataBatchApplyState::Failed,
                            updated_rows: 0,
                            message: format!("Batch was not applied because its recovery backup failed: {message}"),
                        });
                        continue;
                    }
                }
            }
            if cancelled.load(Ordering::Acquire) {
                results.push(MetadataBatchApplyResult {
                    title_id: preview.title_id.clone(),
                    state: MetadataBatchApplyState::Cancelled,
                    updated_rows: 0,
                    message:
                        "Cancelled after the recovery snapshot and before this title was applied."
                            .into(),
                });
                continue;
            }
            match self.apply_preview_changes_internal(&preview.title_id, &preview.changes, false) {
                Ok(updated_rows) => results.push(MetadataBatchApplyResult {
                    title_id: preview.title_id.clone(),
                    state: MetadataBatchApplyState::Applied,
                    updated_rows,
                    message: format!("Updated {updated_rows} row(s)."),
                }),
                Err(error) => results.push(MetadataBatchApplyResult {
                    title_id: preview.title_id.clone(),
                    state: MetadataBatchApplyState::Failed,
                    updated_rows: 0,
                    message: error.to_string(),
                }),
            }
        }
        results
    }

    /// Applies an exact reviewed preview. Every row is checked against the Title ID and
    /// old value captured during preview. Any conflict aborts the entire transaction.
    pub fn apply_preview_changes(
        &mut self,
        title_id_hex: &str,
        changes: &[MetadataChange],
    ) -> Result<usize> {
        self.apply_preview_changes_internal(title_id_hex, changes, true)
    }

    fn apply_preview_changes_internal(
        &mut self,
        title_id_hex: &str,
        changes: &[MetadataChange],
        create_backup: bool,
    ) -> Result<usize> {
        if create_backup {
            self.last_recovery_backup = None;
        }
        let title_id = parse_title_id(title_id_hex)?;
        if changes.is_empty() {
            return Ok(0);
        }

        let mut seen = std::collections::HashSet::new();
        for change in changes {
            if change.title_id != title_id {
                return Err(AssetError::Database(
                    "metadata preview belongs to a different Title ID".into(),
                ));
            }
            if !matches!(change.table.as_str(), "ContentItems" | "DvdCache") {
                return Err(AssetError::Database(format!(
                    "metadata preview contains an unsupported table '{}'",
                    change.table
                )));
            }
            if !matches!(
                change.field.as_str(),
                "TitleName"
                    | "Description"
                    | "Publisher"
                    | "Developer"
                    | "ReleaseDate"
                    | "LiveRating"
                    | "LiveRaters"
                    | "LiveRaters"
            ) {
                return Err(AssetError::Database(format!(
                    "metadata preview contains an unsupported field '{}'",
                    change.field
                )));
            }
            if change.row_id <= 0 || change.new_value.trim().is_empty() {
                return Err(AssetError::Database(
                    "metadata preview contains an invalid row or empty provider value".into(),
                ));
            }
            if change.field == "LiveRating" {
                let rating = change
                    .new_value
                    .parse::<f64>()
                    .ok()
                    .filter(|value| value.is_finite() && (0.0..=5.0).contains(value));
                if rating.is_none() {
                    return Err(AssetError::Database(
                        "LiveRating must be a finite number between 0 and 5".into(),
                    ));
                }
            }
            if change.field == "LiveRaters"
                && change
                    .new_value
                    .parse::<i64>()
                    .ok()
                    .is_none_or(|value| value < 0)
            {
                return Err(AssetError::Database(
                    "LiveRaters must be a non-negative integer".into(),
                ));
            }
            if change.field == "LiveRaters"
                && change
                    .new_value
                    .parse::<i64>()
                    .ok()
                    .is_none_or(|value| value < 0)
            {
                return Err(AssetError::Database(
                    "LiveRaters must be a non-negative integer".into(),
                ));
            }
            if !seen.insert((change.table.as_str(), change.row_id, change.field.as_str())) {
                return Err(AssetError::Database(
                    "metadata preview contains duplicate field updates".into(),
                ));
            }
        }

        if create_backup {
            self.create_recovery_backup()?;
        }
        let tx = self.connection.transaction().map_err(db_error)?;
        let mut updated_rows = std::collections::HashSet::new();
        for change in changes {
            let columns = {
                let mut statement = tx
                    .prepare(&format!(
                        "PRAGMA table_info({})",
                        quote_identifier(&change.table)
                    ))
                    .map_err(db_error)?;
                let rows = statement
                    .query_map([], |row| row.get::<_, String>(1))
                    .map_err(db_error)?;
                rows.collect::<rusqlite::Result<std::collections::HashSet<_>>>()
                    .map_err(db_error)?
            };
            if !columns.contains("TitleId") || !columns.contains(&change.field) {
                return Err(AssetError::Database(format!(
                    "{}.{} is no longer available in content.db",
                    change.table, change.field
                )));
            }

            let sql = format!(
                "UPDATE {} SET {}=?1 WHERE rowid=?2 AND \"TitleId\"=?3 AND CAST({} AS TEXT) IS ?4",
                quote_identifier(&change.table),
                quote_identifier(&change.field),
                quote_identifier(&change.field)
            );
            let affected = tx
                .execute(
                    &sql,
                    params![change.new_value, change.row_id, title_id, change.old_value],
                )
                .map_err(db_error)?;
            if affected != 1 {
                return Err(AssetError::Database(format!(
                    "metadata changed after preview for {} row {} field {}. Refresh the preview before applying.",
                    change.table, change.row_id, change.field
                )));
            }
            if affected == 1 {
                updated_rows.insert((change.table.clone(), change.row_id));
            }
        }
        tx.commit().map_err(db_error)?;
        Ok(updated_rows.len())
    }

    pub fn apply_metadata(&mut self, title_id_hex: &str, metadata: &GameMetadata) -> Result<usize> {
        self.last_recovery_backup = None;
        let title_id = parse_title_id(title_id_hex)?;
        self.create_recovery_backup()?;
        let tx = self.connection.transaction().map_err(db_error)?;
        let mut updated = 0usize;
        for table in ["ContentItems", "DvdCache"] {
            let table_columns = {
                let mut statement = tx
                    .prepare(&format!("PRAGMA table_info({})", quote_identifier(table)))
                    .map_err(db_error)?;
                let mapped = statement
                    .query_map([], |row| row.get::<_, String>(1))
                    .map_err(db_error)?;
                mapped
                    .collect::<rusqlite::Result<std::collections::HashSet<_>>>()
                    .map_err(db_error)?
            };
            if !table_columns.contains("TitleId") {
                continue;
            }
            let exists: bool = tx
                .query_row(
                    &format!(
                        "SELECT EXISTS(SELECT 1 FROM {} WHERE \"TitleId\"=?1)",
                        quote_identifier(table)
                    ),
                    [title_id],
                    |row| row.get(0),
                )
                .map_err(db_error)?;
            if !exists {
                continue;
            }
            let mut sets = Vec::new();
            let mut values = Vec::<String>::new();
            for field in [
                "TitleName",
                "Description",
                "Publisher",
                "Developer",
                "ReleaseDate",
                "LiveRating",
                "LiveRaters",
                "LiveRaters",
            ] {
                if !table_columns.contains(field) {
                    continue;
                }
                if let Some(value) =
                    metadata_value(metadata, field).filter(|v| !v.trim().is_empty())
                {
                    sets.push(format!("{} = ?", quote_identifier(field)));
                    values.push(value);
                }
            }
            if !sets.is_empty() {
                values.push(title_id.to_string());
                let sql = format!(
                    "UPDATE {} SET {} WHERE \"TitleId\" = ?",
                    quote_identifier(table),
                    sets.join(", ")
                );
                let refs = values
                    .iter()
                    .map(|v| v as &dyn rusqlite::ToSql)
                    .collect::<Vec<_>>();
                updated += tx
                    .execute(&sql, rusqlite::params_from_iter(refs))
                    .map_err(db_error)?;
            }
        }
        tx.commit().map_err(db_error)?;
        Ok(updated)
    }
}

fn cell_to_sql_value(
    value: Option<&str>,
    original_type: DatabaseValueType,
    declared_type: &str,
    column: &str,
) -> Result<Value> {
    let Some(value) = value else {
        return Ok(Value::Null);
    };

    let declared = declared_type.to_ascii_uppercase();
    let parse_integer = || {
        value.parse::<i64>().map(Value::Integer).map_err(|_| {
            AssetError::Database(format!("column '{column}' requires a valid integer"))
        })
    };
    let parse_real = || {
        value
            .parse::<f64>()
            .map(Value::Real)
            .map_err(|_| AssetError::Database(format!("column '{column}' requires a valid number")))
    };

    match original_type {
        DatabaseValueType::Null => {
            if declared.contains("INT") {
                if value.is_empty() {
                    Ok(Value::Null)
                } else {
                    parse_integer()
                }
            } else if declared.contains("REAL")
                || declared.contains("FLOA")
                || declared.contains("DOUB")
            {
                if value.is_empty() {
                    Ok(Value::Null)
                } else {
                    parse_real()
                }
            } else if declared.contains("NUM") {
                if value.is_empty() {
                    Ok(Value::Null)
                } else if let Ok(integer) = value.parse::<i64>() {
                    Ok(Value::Integer(integer))
                } else if let Ok(real) = value.parse::<f64>() {
                    Ok(Value::Real(real))
                } else {
                    Ok(Value::Text(value.to_owned()))
                }
            } else {
                Ok(Value::Text(value.to_owned()))
            }
        }
        DatabaseValueType::Integer => {
            if value.is_empty() {
                Ok(Value::Null)
            } else {
                parse_integer()
            }
        }
        DatabaseValueType::Real => {
            if value.is_empty() {
                Ok(Value::Null)
            } else {
                parse_real()
            }
        }
        DatabaseValueType::Text => Ok(Value::Text(value.to_owned())),
        DatabaseValueType::Blob => Err(AssetError::Database(format!(
            "binary column '{column}' cannot be edited in the table grid"
        ))),
    }
}

fn normalize_batch_title_id(value: &str) -> Result<String> {
    let numeric = parse_title_id(value)?;
    Ok(format!("{numeric:08X}"))
}

fn normalize_batch_title_id(value: &str) -> Result<String> {
    let numeric = parse_title_id(value)?;
    Ok(format!("{numeric:08X}"))
}

fn metadata_value(m: &GameMetadata, field: &str) -> Option<String> {
    match field {
        "TitleName" => m.title_name.clone(),
        "Description" => m.description.clone(),
        "Publisher" => m.publisher.clone(),
        "Developer" => m.developer.clone(),
        "ReleaseDate" => m
            .release_date
            .as_deref()
            .filter(|value| valid_iso_date(value))
            .map(str::to_owned),
        "LiveRating" => m
            .live_rating
            .filter(|value| value.is_finite() && (0.0..=5.0).contains(value))
            .map(|value| value.to_string()),
        "LiveRaters" => None,
        "LiveRaters" => None,
        _ => None,
    }
}
fn valid_iso_date(value: &str) -> bool {
    let bytes = value.as_bytes();
    if bytes.len() != 10 || bytes[4] != b'-' || bytes[7] != b'-' {
        return false;
    }
    if !bytes
        .iter()
        .enumerate()
        .all(|(index, byte)| index == 4 || index == 7 || byte.is_ascii_digit())
    {
        return false;
    }
    let year = value[0..4].parse::<u32>().unwrap_or(0);
    let month = value[5..7].parse::<u32>().unwrap_or(0);
    let day = value[8..10].parse::<u32>().unwrap_or(0);
    let leap = year % 4 == 0 && (year % 100 != 0 || year % 400 == 0);
    let days = match month {
        1 | 3 | 5 | 7 | 8 | 10 | 12 => 31,
        4 | 6 | 9 | 11 => 30,
        2 if leap => 29,
        2 => 28,
        _ => return false,
    };
    year > 0 && (1..=days).contains(&day)
}

fn parse_title_id(value: &str) -> Result<i64> {
    let value = value.trim();
    let value = value
        .strip_prefix("0x")
        .or_else(|| value.strip_prefix("0X"))
        .unwrap_or(value);
    if value.len() != 8 || !value.bytes().all(|b| b.is_ascii_hexdigit()) {
        return Err(AssetError::Database(
            "Title ID must contain exactly eight hexadecimal characters".into(),
        ));
    }
    let parsed = u32::from_str_radix(value, 16).map_err(|e| AssetError::Database(e.to_string()))?;
    Ok(i64::from(parsed))
}
fn unique_database_copy_path(database_path: &Path, purpose: &str) -> Result<PathBuf> {
    let parent = database_path
        .parent()
        .filter(|parent| !parent.as_os_str().is_empty())
        .unwrap_or_else(|| Path::new("."));
    let file_name = database_path
        .file_name()
        .unwrap_or_default()
        .to_string_lossy();
    let timestamp = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_nanos();
    for _ in 0..100 {
        let sequence = DATABASE_COPY_SEQUENCE.fetch_add(1, Ordering::Relaxed);
        let path = parent.join(format!(
            "{file_name}.{purpose}-{}-{timestamp}-{sequence}.sqlite",
            std::process::id()
        ));
        if !path.exists() {
            return Ok(path);
        }
    }
    Err(AssetError::Database(
        "could not allocate a unique SQLite recovery filename".into(),
    ))
}

fn same_path(left: &Path, right: &Path) -> Result<bool> {
    let left_absolute = if left.exists() {
        fs::canonicalize(left).map_err(|error| AssetError::Database(error.to_string()))?
    } else {
        absolute_path(left)?
    };
    let right_absolute =
        fs::canonicalize(right).map_err(|error| AssetError::Database(error.to_string()))?;
    Ok(left_absolute == right_absolute)
}

fn absolute_path(path: &Path) -> Result<PathBuf> {
    let absolute = if path.is_absolute() {
        path.to_path_buf()
    } else {
        std::env::current_dir()
            .map_err(|error| AssetError::Database(error.to_string()))?
            .join(path)
    };
    let parent = absolute.parent().unwrap_or_else(|| Path::new("."));
    let canonical_parent = fs::canonicalize(parent).map_err(|error| {
        AssetError::Database(format!(
            "could not resolve backup folder {}: {error}",
            parent.display()
        ))
    })?;
    Ok(canonical_parent.join(absolute.file_name().unwrap_or_default()))
}

fn backup_connection_to_path(source: &Connection, destination_path: &Path) -> Result<()> {
    let parent = destination_path
        .parent()
        .filter(|parent| !parent.as_os_str().is_empty())
        .unwrap_or_else(|| Path::new("."));
    if !parent.is_dir() {
        return Err(AssetError::Database(format!(
            "backup folder does not exist: {}",
            parent.display()
        )));
    }
    let mut reservation = OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(destination_path)
        .map_err(|error| {
            if error.kind() == io::ErrorKind::AlreadyExists {
                AssetError::Database(format!(
                    "backup destination already exists and was not overwritten: {}",
                    destination_path.display()
                ))
            } else {
                AssetError::Database(format!(
                    "could not create backup {}: {error}",
                    destination_path.display()
                ))
            }
        })?;
    let reservation_result = reservation.flush().and_then(|()| reservation.sync_all());
    drop(reservation);
    if let Err(error) = reservation_result {
        let _ = fs::remove_file(destination_path);
        return Err(AssetError::Database(format!(
            "could not reserve backup destination {}: {error}",
            destination_path.display()
        )));
    }

    let backup_result = (|| -> Result<()> {
        let mut destination = Connection::open(destination_path).map_err(db_error)?;
        destination
            .busy_timeout(std::time::Duration::from_secs(5))
            .map_err(db_error)?;
        {
            let backup =
                rusqlite::backup::Backup::new(source, &mut destination).map_err(db_error)?;
            backup
                .run_to_completion(8, std::time::Duration::from_millis(100), None)
                .map_err(db_error)?;
        }
        validate_connection(&destination)
    })();
    if backup_result.is_err() {
        let _ = fs::remove_file(destination_path);
    }
    backup_result
}

fn validate_database_file(path: &Path) -> Result<()> {
    let connection =
        Connection::open_with_flags(path, OpenFlags::SQLITE_OPEN_READ_ONLY).map_err(|error| {
            AssetError::Database(format!("could not open backup {}: {error}", path.display()))
        })?;
    validate_connection(&connection).map_err(|error| {
        AssetError::Database(format!(
            "backup {} failed SQLite integrity validation: {error}",
            path.display()
        ))
    })
}

fn validate_connection(connection: &Connection) -> Result<()> {
    let result: String = connection
        .query_row("PRAGMA quick_check", [], |row| row.get(0))
        .map_err(db_error)?;
    if !result.eq_ignore_ascii_case("ok") {
        return Err(AssetError::Database(format!(
            "SQLite quick_check reported: {result}"
        )));
    }
    Ok(())
}

fn table_uses_without_rowid(connection: &Connection, table: &str) -> Result<bool> {
    let mut statement = connection.prepare("PRAGMA table_list").map_err(db_error)?;
    let rows = statement
        .query_map([], |row| {
            Ok((
                row.get::<_, String>(0)?,
                row.get::<_, String>(1)?,
                row.get::<_, String>(2)?,
                row.get::<_, i64>(4)? != 0,
            ))
        })
        .map_err(db_error)?;
    for row in rows {
        let (schema, name, kind, without_rowid) = row.map_err(db_error)?;
        if schema.eq_ignore_ascii_case("main")
            && kind.eq_ignore_ascii_case("table")
            && name.eq_ignore_ascii_case(table)
        {
            return Ok(without_rowid);
        }
    }
    Err(AssetError::Database(format!(
        "table '{table}' does not exist in the main database"
    )))
}

fn table_uses_without_rowid(connection: &Connection, table: &str) -> Result<bool> {
    let mut statement = connection.prepare("PRAGMA table_list").map_err(db_error)?;
    let rows = statement
        .query_map([], |row| {
            Ok((
                row.get::<_, String>(0)?,
                row.get::<_, String>(1)?,
                row.get::<_, String>(2)?,
                row.get::<_, i64>(4)? != 0,
            ))
        })
        .map_err(db_error)?;
    for row in rows {
        let (schema, name, kind, without_rowid) = row.map_err(db_error)?;
        if schema.eq_ignore_ascii_case("main")
            && kind.eq_ignore_ascii_case("table")
            && name.eq_ignore_ascii_case(table)
        {
            return Ok(without_rowid);
        }
    }
    Err(AssetError::Database(format!(
        "table '{table}' does not exist in the main database"
    )))
}

fn validate_identifier(value: &str) -> Result<()> {
    if value.is_empty() || value.contains('\0') {
        return Err(AssetError::Database("invalid SQLite identifier".into()));
    }
    Ok(())
}
fn quote_identifier(value: &str) -> String {
    format!("\"{}\"", value.replace('"', "\"\""))
}
fn db_error(error: rusqlite::Error) -> AssetError {
    AssetError::Database(error.to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn fixture_path() -> std::path::PathBuf {
        use std::sync::atomic::{AtomicU64, Ordering};

        static NEXT_FIXTURE_ID: AtomicU64 = AtomicU64::new(0);
        let fixture_id = NEXT_FIXTURE_ID.fetch_add(1, Ordering::Relaxed);

        std::env::temp_dir().join(format!(
            "aurora-content-db-{}-{fixture_id}.sqlite",
            std::process::id()
        ))
    }

    #[test]
    fn backup_includes_committed_wal_contents_without_checkpointing_source() {
        let path = fixture_path();
        let backup = path.with_extension("wal-backup.sqlite");
        let wal_connection = Connection::open(&path).unwrap();
        let mode: String = wal_connection
            .query_row("PRAGMA journal_mode=WAL", [], |row| row.get(0))
            .unwrap();
        assert_eq!(mode.to_ascii_lowercase(), "wal");
        wal_connection
            .execute_batch(
                "CREATE TABLE WalValues (Id INTEGER PRIMARY KEY, Value TEXT);
                INSERT INTO WalValues VALUES (1, 'committed in WAL');",
            )
            .unwrap();
        let wal_file = path.with_extension("sqlite-wal");
        assert!(wal_file.exists(), "the test must keep an active WAL file");
        {
            let database = ContentDatabase::open(&path).unwrap();
            database.backup_to(&backup).unwrap();
        }
        drop(wal_connection);
        {
            let connection =
                Connection::open_with_flags(&backup, OpenFlags::SQLITE_OPEN_READ_ONLY).unwrap();
            let value: String = connection
                .query_row("SELECT Value FROM WalValues WHERE Id=1", [], |row| {
                    row.get(0)
                })
                .unwrap();
            assert_eq!(value, "committed in WAL");
            validate_connection(&connection).unwrap();
        }
        let _ = fs::remove_file(&backup);
        let _ = fs::remove_file(&path);
        let _ = fs::remove_file(path.with_extension("sqlite-wal"));
        let _ = fs::remove_file(path.with_extension("sqlite-shm"));
    }

    #[test]
    fn backup_refuses_existing_destinations_without_overwriting_them() {
        let path = fixture_path();
        let backup = path.with_extension("existing-backup.sqlite");
        {
            let connection = Connection::open(&path).unwrap();
            connection.execute_batch("CREATE TABLE ValuesTable (Value TEXT); INSERT INTO ValuesTable VALUES ('source');").unwrap();
        }
        fs::write(&backup, b"do not overwrite this backup").unwrap();
        {
            let database = ContentDatabase::open(&path).unwrap();
            let error = database.backup_to(&backup).unwrap_err();
            assert!(error.to_string().contains("already exists"));
        }
        assert_eq!(fs::read(&backup).unwrap(), b"do not overwrite this backup");
        let _ = fs::remove_file(path);
        let _ = fs::remove_file(backup);
    }

    #[test]
    fn failed_backup_creation_leaves_source_unchanged_and_no_partial_file() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection.execute_batch("CREATE TABLE ValuesTable (Value TEXT); INSERT INTO ValuesTable VALUES ('source');").unwrap();
        }
        let missing_folder = path.with_extension("missing-folder").join("backup.sqlite");
        {
            let database = ContentDatabase::open(&path).unwrap();
            assert!(database.backup_to(&missing_folder).is_err());
            let value: String = database
                .connection
                .query_row("SELECT Value FROM ValuesTable", [], |row| row.get(0))
                .unwrap();
            assert_eq!(value, "source");
        }
        assert!(!missing_folder.exists());
        let _ = fs::remove_file(path);
    }

    #[test]
    fn restore_rejects_corrupted_backup_without_changing_source_database() {
        let path = fixture_path();
        let corrupt = path.with_extension("corrupt.sqlite");
        {
            let connection = Connection::open(&path).unwrap();
            connection.execute_batch("CREATE TABLE ValuesTable (Value TEXT); INSERT INTO ValuesTable VALUES ('keep');").unwrap();
        }
        fs::write(&corrupt, b"not a SQLite database").unwrap();
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let error = database.restore_from_backup(&corrupt).unwrap_err();
            assert!(
                error.to_string().contains("quick_check")
                    || error.to_string().contains("open backup")
                    || error.to_string().contains("file is not a database")
            );
            let value: String = database
                .connection
                .query_row("SELECT Value FROM ValuesTable", [], |row| row.get(0))
                .unwrap();
            assert_eq!(value, "keep");
        }
        let _ = fs::remove_file(path);
        let _ = fs::remove_file(corrupt);
    }

    #[test]
    fn restore_rejects_the_database_as_its_own_source() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch("CREATE TABLE ValuesTable (Value TEXT);")
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let error = database.restore_from_backup(&path).unwrap_err();
            assert!(error.to_string().contains("separate backup"));
        }
        let _ = fs::remove_file(path);
    }

    #[test]
    fn restore_recovers_previous_data_and_keeps_backup_source_immutable() {
        let path = fixture_path();
        let backup = path.with_extension("restore-source.sqlite");
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ValuesTable (Value TEXT);
                    INSERT INTO ValuesTable VALUES ('original state');",
                )
                .unwrap();
        }
        {
            let database = ContentDatabase::open(&path).unwrap();
            database.backup_to(&backup).unwrap();
        }
        let backup_before = fs::read(&backup).unwrap();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute("UPDATE ValuesTable SET Value='later state'", [])
                .unwrap();
        }
        let rollback_path;
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            rollback_path = database.restore_from_backup(&backup).unwrap();
            assert!(rollback_path.exists());
            let restored: String = database
                .connection
                .query_row("SELECT Value FROM ValuesTable", [], |row| row.get(0))
                .unwrap();
            assert_eq!(restored, "original state");
            validate_connection(&database.connection).unwrap();

            let rollback_connection =
                Connection::open_with_flags(&rollback_path, OpenFlags::SQLITE_OPEN_READ_ONLY)
                    .unwrap();
            let previous: String = rollback_connection
                .query_row("SELECT Value FROM ValuesTable", [], |row| row.get(0))
                .unwrap();
            assert_eq!(previous, "later state");
        }
        assert_eq!(fs::read(&backup).unwrap(), backup_before);
        let _ = fs::remove_file(path);
        let _ = fs::remove_file(backup);
        let _ = fs::remove_file(rollback_path);
    }

    #[test]
    fn browses_tables_and_applies_metadata_transactionally() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection.execute_batch(
                "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT, Description TEXT, Publisher TEXT, Developer TEXT, ReleaseDate TEXT);
                 INSERT INTO ContentItems VALUES (1297287142, 'Old title', NULL, NULL, NULL, NULL);"
            ).unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            assert_eq!(database.table_names().unwrap(), vec!["ContentItems"]);
            assert_eq!(database.page("ContentItems", 10, 0).unwrap().total_rows, 1);
            let backup = path.with_extension("backup.sqlite");
            database.backup_to(&backup).unwrap();
            let backup_connection = Connection::open(&backup).unwrap();
            let backup_rows: i64 = backup_connection
                .query_row("SELECT COUNT(*) FROM ContentItems", [], |row| row.get(0))
                .unwrap();
            assert_eq!(backup_rows, 1);
            drop(backup_connection);
            let _ = std::fs::remove_file(backup);
            let metadata = GameMetadata {
                title_name: Some("New title".into()),
                publisher: Some("Publisher".into()),
                ..GameMetadata::default()
            };
            let changes = database.preview_metadata("4D5307E6", &metadata).unwrap();
            assert_eq!(changes.len(), 2);
            assert_eq!(database.apply_metadata("4D5307E6", &metadata).unwrap(), 1);
            let page = database.page("ContentItems", 10, 0).unwrap();
            assert_eq!(page.rows[0][1].as_deref(), Some("New title"));
            assert_eq!(page.rows[0][3].as_deref(), Some("Publisher"));
            let mut edited = page.clone();
            edited.rows[0][2] = Some("Edited description".into());
            assert_eq!(
                database
                    .save_changes("ContentItems", &page, &edited)
                    .unwrap(),
                1
            );
            assert_eq!(
                database.page("ContentItems", 10, 0).unwrap().rows[0][2].as_deref(),
                Some("Edited description")
            );
            assert!(database
                .preview_metadata("00000001", &metadata)
                .unwrap()
                .is_empty());
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn metadata_preview_and_apply_cover_every_matching_table_and_row() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT);
                 CREATE TABLE DvdCache (TitleId INTEGER, TitleName TEXT);
                 INSERT INTO ContentItems VALUES (1297287142, 'Old A'), (1297287142, 'Old B');
                 INSERT INTO DvdCache VALUES (1297287142, 'Old C');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let metadata = GameMetadata {
                title_name: Some("New title".into()),
                ..GameMetadata::default()
            };
            let preview = database.preview_metadata("4D5307E6", &metadata).unwrap();
            assert_eq!(preview.len(), 3, "preview changes: {preview:#?}");
            assert_eq!(
                preview
                    .iter()
                    .filter(|change| change.table == "ContentItems")
                    .count(),
                2
            );
            assert_eq!(
                preview
                    .iter()
                    .filter(|change| change.table == "DvdCache")
                    .count(),
                1
            );
            assert!(preview.iter().all(|change| change.row_id > 0));
            assert_eq!(database.apply_metadata("4D5307E6", &metadata).unwrap(), 3);
            assert!(database
                .page("ContentItems", 10, 0)
                .unwrap()
                .rows
                .iter()
                .all(|row| row[1].as_deref() == Some("New title")));
            assert!(database
                .page("DvdCache", 10, 0)
                .unwrap()
                .rows
                .iter()
                .all(|row| row[1].as_deref() == Some("New title")));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn preview_includes_live_rating_and_apply_uses_the_exact_reviewed_values() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (
                        TitleId INTEGER,
                        TitleName TEXT,
                        Description TEXT,
                        LiveRating REAL
                    );
                    INSERT INTO ContentItems VALUES (
                        1397032971,
                        'Old title',
                        'Old description',
                        NULL
                    );",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let metadata = GameMetadata {
                title_name: Some("Halo: Combat Evolved".into()),
                description: Some("Original Xbox synopsis".into()),
                live_rating: Some(4.7),
                ..GameMetadata::default()
            };
            let preview = database.preview_metadata("5345080B", &metadata).unwrap();
            assert_eq!(preview.len(), 3, "preview changes: {preview:#?}");
            assert!(preview
                .iter()
                .any(|change| { change.field == "LiveRating" && change.new_value == "4.7" }));
            assert!(preview.iter().all(|change| change.title_id == 1397032971));

            assert_eq!(
                database
                    .apply_preview_changes("5345080B", &preview)
                    .unwrap(),
                1
            );
            let row = database.page("ContentItems", 10, 0).unwrap().rows.remove(0);
            assert_eq!(row[1].as_deref(), Some("Halo: Combat Evolved"));
            assert_eq!(row[2].as_deref(), Some("Original Xbox synopsis"));
            assert_eq!(row[3].as_deref(), Some("4.7"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn exact_preview_apply_updates_all_region_and_cache_rows_once() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT, LiveRating REAL);
                    CREATE TABLE DvdCache (TitleId INTEGER, TitleName TEXT, LiveRating REAL);
                    INSERT INTO ContentItems VALUES
                        (1297287142, 'North America', NULL),
                        (1297287142, 'Europe', NULL);
                    INSERT INTO DvdCache VALUES (1297287142, 'Cache copy', NULL);",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let metadata = GameMetadata {
                title_name: Some("Updated exact-title name".into()),
                live_rating: Some(4.123456789012345),
                ..GameMetadata::default()
            };
            let preview = database.preview_metadata("4D5307E6", &metadata).unwrap();
            assert_eq!(preview.len(), 6);
            assert_eq!(
                database
                    .apply_preview_changes("4D5307E6", &preview)
                    .unwrap(),
                3,
                "return the number of distinct rows, not cells"
            );
            for table in ["ContentItems", "DvdCache"] {
                assert!(database
                    .page(table, 20, 0)
                    .unwrap()
                    .rows
                    .iter()
                    .all(|row| row[1].as_deref() == Some("Updated exact-title name")));
            }
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn applying_a_stale_preview_rolls_back_all_prior_field_updates() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT, Publisher TEXT);
                    INSERT INTO ContentItems VALUES (1297287142, 'Old title', 'Old publisher');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let metadata = GameMetadata {
                title_name: Some("New title".into()),
                publisher: Some("New publisher".into()),
                ..GameMetadata::default()
            };
            let preview = database.preview_metadata("4D5307E6", &metadata).unwrap();
            let external = Connection::open(&path).unwrap();
            external
                .execute(
                    "UPDATE ContentItems SET Publisher='External publisher' WHERE rowid=1",
                    [],
                )
                .unwrap();
            drop(external);

            assert!(database
                .apply_preview_changes("4D5307E6", &preview)
                .is_err());
            let row = database.page("ContentItems", 10, 0).unwrap().rows.remove(0);
            assert_eq!(row[1].as_deref(), Some("Old title"));
            assert_eq!(row[2].as_deref(), Some("External publisher"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn preview_cannot_be_applied_after_the_target_row_title_id_changes() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT);
                    INSERT INTO ContentItems VALUES (1297287142, 'Old title');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let metadata = GameMetadata {
                title_name: Some("New title".into()),
                ..GameMetadata::default()
            };
            let preview = database.preview_metadata("4D5307E6", &metadata).unwrap();
            let external = Connection::open(&path).unwrap();
            external
                .execute("UPDATE ContentItems SET TitleId=1 WHERE rowid=1", [])
                .unwrap();
            drop(external);

            assert!(database
                .apply_preview_changes("4D5307E6", &preview)
                .is_err());
            let row = database.page("ContentItems", 10, 0).unwrap().rows.remove(0);
            assert_eq!(row[0], Some("1".into()));
            assert_eq!(row[1].as_deref(), Some("Old title"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn all_title_ids_enumerates_unique_ids_from_both_metadata_tables() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT);
                     CREATE TABLE DvdCache (TitleId INTEGER, TitleName TEXT);
                     INSERT INTO ContentItems VALUES
                        (1297287142, 'A'), (1297287142, 'A duplicate'), (0, 'Zero'),
                        (-1, 'Negative'), (4294967296, 'Out of range');
                     INSERT INTO DvdCache VALUES
                        (1397032971, 'B'), (1297287142, 'A cache duplicate');",
                )
                .unwrap();
        }
        {
            let database = ContentDatabase::open(&path).unwrap();
            assert_eq!(
                database.all_title_ids_hex().unwrap(),
                vec!["4D5307E6".to_owned(), "5345080B".to_owned()]
            );
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn batch_preview_respects_field_selection_and_keeps_per_title_context() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT, Description TEXT);
                     CREATE TABLE DvdCache (TitleId INTEGER, TitleName TEXT, Description TEXT);
                     INSERT INTO ContentItems VALUES
                        (1297287142, 'Old A', 'Description A'),
                        (1297287142, 'Old A duplicate', 'Description A duplicate');
                     INSERT INTO DvdCache VALUES (1397032971, 'Old B', 'Description B');",
                )
                .unwrap();
        }
        {
            let database = ContentDatabase::open(&path).unwrap();
            let items = vec![
                MetadataBatchItem {
                    title_id: "4D5307E6".into(),
                    metadata: GameMetadata {
                        title_name: Some("New A".into()),
                        description: Some("New description A".into()),
                        ..GameMetadata::default()
                    },
                    source: "Original Xbox + x360db".into(),
                },
                MetadataBatchItem {
                    title_id: "5345080B".into(),
                    metadata: GameMetadata {
                        title_name: Some("New B".into()),
                        description: Some("New description B".into()),
                        ..GameMetadata::default()
                    },
                    source: "Original Xbox".into(),
                },
            ];
            let selection = MetadataFieldSelection {
                title_name: true,
                description: false,
                publisher: false,
                developer: false,
                release_date: false,
                live_rating: false,
                live_raters: false,
            };

            let previews = database.preview_metadata_batch(&items, selection).unwrap();

            assert_eq!(previews.len(), 2);
            assert_eq!(previews[0].title_id, "4D5307E6");
            assert_eq!(previews[0].current_title_name.as_deref(), Some("Old A"));
            assert_eq!(previews[0].source, "Original Xbox + x360db");
            assert_eq!(previews[0].changes.len(), 2);
            assert!(previews[0]
                .changes
                .iter()
                .all(|change| change.field == "TitleName"));
            assert_eq!(previews[1].title_id, "5345080B");
            assert_eq!(previews[1].changes.len(), 1);
            assert!(previews[1]
                .changes
                .iter()
                .all(|change| change.field == "TitleName"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn batch_apply_is_atomic_per_title_and_reports_partial_failures() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT, Description TEXT);
                     CREATE TABLE DvdCache (TitleId INTEGER, TitleName TEXT, Description TEXT);
                     INSERT INTO ContentItems VALUES
                        (1297287142, 'A row 1', 'A desc 1'),
                        (1297287142, 'A row 2', 'A desc 2'),
                        (1397032971, 'B row 1', 'B desc 1');
                     INSERT INTO DvdCache VALUES
                        (1297287142, 'A cache row', 'A cache desc'),
                        (1397032971, 'B cache row', 'B cache desc');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let items = vec![
                MetadataBatchItem {
                    title_id: "4D5307E6".into(),
                    metadata: GameMetadata {
                        title_name: Some("Updated A".into()),
                        description: Some("Updated A description".into()),
                        ..GameMetadata::default()
                    },
                    source: "Original Xbox".into(),
                },
                MetadataBatchItem {
                    title_id: "5345080B".into(),
                    metadata: GameMetadata {
                        title_name: Some("Updated B".into()),
                        description: Some("Updated B description".into()),
                        ..GameMetadata::default()
                    },
                    source: "Xbox 360".into(),
                },
            ];
            let selection = MetadataFieldSelection {
                title_name: true,
                description: true,
                publisher: false,
                developer: false,
                release_date: false,
                live_rating: false,
                live_raters: false,
            };
            let previews = database.preview_metadata_batch(&items, selection).unwrap();
            assert_eq!(previews.len(), 2);
            assert_eq!(previews[0].changes.len(), 6);
            assert_eq!(previews[1].changes.len(), 4);

            let external = Connection::open(&path).unwrap();
            external
                .execute(
                    "UPDATE ContentItems SET TitleName='External edit' WHERE rowid=2",
                    [],
                )
                .unwrap();
            drop(external);

            let results = database.apply_preview_batch(&previews, &AtomicBool::new(false));

            assert_eq!(results.len(), 2);
            assert_eq!(results[0].state, MetadataBatchApplyState::Failed);
            assert_eq!(results[0].updated_rows, 0);
            assert!(results[0].message.contains("changed after preview"));
            assert_eq!(results[1].state, MetadataBatchApplyState::Applied);
            assert_eq!(results[1].updated_rows, 2);

            let a_rows = database.page("ContentItems", 10, 0).unwrap();
            assert_eq!(a_rows.rows[0][1].as_deref(), Some("A row 1"));
            assert_eq!(a_rows.rows[0][2].as_deref(), Some("A desc 1"));
            assert_eq!(a_rows.rows[1][1].as_deref(), Some("External edit"));
            assert_eq!(a_rows.rows[1][2].as_deref(), Some("A desc 2"));
            let b_rows = database.page("ContentItems", 10, 0).unwrap();
            assert_eq!(b_rows.rows[2][1].as_deref(), Some("Updated B"));
            assert_eq!(b_rows.rows[2][2].as_deref(), Some("Updated B description"));
            let b_cache = database.page("DvdCache", 10, 0).unwrap();
            assert_eq!(b_cache.rows[1][1].as_deref(), Some("Updated B"));
            assert_eq!(b_cache.rows[1][2].as_deref(), Some("Updated B description"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn batch_apply_honors_cancellation_before_writing_any_title() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT);
                     INSERT INTO ContentItems VALUES (1297287142, 'Original');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let items = vec![MetadataBatchItem {
                title_id: "4D5307E6".into(),
                metadata: GameMetadata {
                    title_name: Some("Updated".into()),
                    ..GameMetadata::default()
                },
                source: "Test".into(),
            }];
            let previews = database
                .preview_metadata_batch(&items, MetadataFieldSelection::all())
                .unwrap();
            let cancelled = AtomicBool::new(true);

            let results = database.apply_preview_batch(&previews, &cancelled);

            assert_eq!(results.len(), 1);
            assert_eq!(results[0].state, MetadataBatchApplyState::Cancelled);
            assert_eq!(
                database.page("ContentItems", 10, 0).unwrap().rows[0][1].as_deref(),
                Some("Original")
            );
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn batch_preview_rejects_duplicate_title_ids_and_empty_field_selection() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT);
                     INSERT INTO ContentItems VALUES (1297287142, 'Original');",
                )
                .unwrap();
        }
        {
            let database = ContentDatabase::open(&path).unwrap();
            let item = MetadataBatchItem {
                title_id: "4D5307E6".into(),
                metadata: GameMetadata {
                    title_name: Some("Updated".into()),
                    ..GameMetadata::default()
                },
                source: "Test".into(),
            };
            assert!(database
                .preview_metadata_batch(&[item.clone(), item], MetadataFieldSelection::all())
                .is_err());
            let none_selected = MetadataFieldSelection {
                title_name: false,
                description: false,
                publisher: false,
                developer: false,
                release_date: false,
                live_rating: false,
                live_raters: false,
            };
            assert!(database.preview_metadata_batch(&[], none_selected).is_err());
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn editor_uses_rowid_for_tables_without_a_declared_primary_key() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE NoDeclaredKey (Value TEXT, Notes TEXT);
                    INSERT INTO NoDeclaredKey VALUES ('First', 'Keep');
                    INSERT INTO NoDeclaredKey VALUES ('Second', 'Also keep');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let original = database.page("NoDeclaredKey", 10, 0).unwrap();
            assert_eq!(original.row_ids.len(), 2);
            let mut edited = original.clone();
            edited.rows[1][0] = Some("Updated".into());

            assert_eq!(
                database
                    .save_changes("NoDeclaredKey", &original, &edited)
                    .unwrap(),
                1
            );
            let page = database.page("NoDeclaredKey", 10, 0).unwrap();
            assert_eq!(page.rows[0][0].as_deref(), Some("First"));
            assert_eq!(page.rows[1][0].as_deref(), Some("Updated"));
            assert_eq!(page.rows[1][1].as_deref(), Some("Also keep"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn editor_supports_composite_primary_keys_on_rowid_tables() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE CompositeKey (
                        Region TEXT NOT NULL,
                        GameId INTEGER NOT NULL,
                        Title TEXT,
                        PRIMARY KEY (Region, GameId)
                    );
                    INSERT INTO CompositeKey VALUES ('NA', 1, 'North America');
                    INSERT INTO CompositeKey VALUES ('EU', 1, 'Europe');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let original = database.page("CompositeKey", 10, 0).unwrap();
            assert_eq!(original.row_ids.len(), 2);
            let mut edited = original.clone();
            edited.rows[1][2] = Some("Europe updated".into());

            assert_eq!(
                database
                    .save_changes("CompositeKey", &original, &edited)
                    .unwrap(),
                1
            );
            let actual = database.page("CompositeKey", 10, 0).unwrap();
            assert_eq!(actual.rows[0][2].as_deref(), Some("North America"));
            assert_eq!(actual.rows[1][2].as_deref(), Some("Europe updated"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn editor_rejects_without_rowid_using_sqlite_schema_metadata() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE CompositeKey (
                        Region TEXT NOT NULL,
                        GameId INTEGER NOT NULL,
                        Title TEXT,
                        PRIMARY KEY (Region, GameId)
                    ) WITHOUT ROWID;
                    INSERT INTO CompositeKey VALUES ('NA', 1, 'North America');",
                )
                .unwrap();
        }
        {
            let database = ContentDatabase::open(&path).unwrap();
            let error = database.page("CompositeKey", 10, 0).unwrap_err();
            assert!(error.to_string().contains("WITHOUT ROWID"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn editor_does_not_misread_without_rowid_in_comments_as_schema_metadata() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "-- WITHOUT ROWID is mentioned in a comment only.\nCREATE TABLE CommentedSchema (Id INTEGER PRIMARY KEY, Value TEXT);\nINSERT INTO CommentedSchema VALUES (1, 'Readable');",
                )
                .unwrap();
        }
        {
            let database = ContentDatabase::open(&path).unwrap();
            let page = database.page("CommentedSchema", 10, 0).unwrap();
            assert_eq!(page.rows[0][1].as_deref(), Some("Readable"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn editor_rejects_schema_changes_after_the_table_was_loaded() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE SchemaChanges (Id INTEGER PRIMARY KEY, Title TEXT);
                    INSERT INTO SchemaChanges VALUES (1, 'Original');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let original = database.page("SchemaChanges", 10, 0).unwrap();
            let mut edited = original.clone();
            edited.rows[0][1] = Some("Edited".into());
            let external = Connection::open(&path).unwrap();
            external
                .execute("ALTER TABLE SchemaChanges ADD COLUMN Publisher TEXT", [])
                .unwrap();
            drop(external);

            let error = database
                .save_changes("SchemaChanges", &original, &edited)
                .unwrap_err();

            assert!(error.to_string().contains("schema"));
            assert!(error.to_string().contains("reload"));
            let page = database.page("SchemaChanges", 10, 0).unwrap();
            assert_eq!(page.rows[0][1].as_deref(), Some("Original"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn all_title_ids_enumerates_unique_ids_from_both_metadata_tables() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT);
                     CREATE TABLE DvdCache (TitleId INTEGER, TitleName TEXT);
                     INSERT INTO ContentItems VALUES
                        (1297287142, 'A'), (1297287142, 'A duplicate'), (0, 'Zero'),
                        (-1, 'Negative'), (4294967296, 'Out of range');
                     INSERT INTO DvdCache VALUES
                        (1397032971, 'B'), (1297287142, 'A cache duplicate');",
                )
                .unwrap();
        }
        {
            let database = ContentDatabase::open(&path).unwrap();
            assert_eq!(
                database.all_title_ids_hex().unwrap(),
                vec!["4D5307E6".to_owned(), "5345080B".to_owned()]
            );
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn batch_preview_respects_field_selection_and_keeps_per_title_context() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT, Description TEXT);
                     CREATE TABLE DvdCache (TitleId INTEGER, TitleName TEXT, Description TEXT);
                     INSERT INTO ContentItems VALUES
                        (1297287142, 'Old A', 'Description A'),
                        (1297287142, 'Old A duplicate', 'Description A duplicate');
                     INSERT INTO DvdCache VALUES (1397032971, 'Old B', 'Description B');",
                )
                .unwrap();
        }
        {
            let database = ContentDatabase::open(&path).unwrap();
            let items = vec![
                MetadataBatchItem {
                    title_id: "4D5307E6".into(),
                    metadata: GameMetadata {
                        title_name: Some("New A".into()),
                        description: Some("New description A".into()),
                        ..GameMetadata::default()
                    },
                    source: "Original Xbox + x360db".into(),
                },
                MetadataBatchItem {
                    title_id: "5345080B".into(),
                    metadata: GameMetadata {
                        title_name: Some("New B".into()),
                        description: Some("New description B".into()),
                        ..GameMetadata::default()
                    },
                    source: "Original Xbox".into(),
                },
            ];
            let selection = MetadataFieldSelection {
                title_name: true,
                description: false,
                publisher: false,
                developer: false,
                release_date: false,
                live_rating: false,
                live_raters: false,
            };

            let previews = database.preview_metadata_batch(&items, selection).unwrap();

            assert_eq!(previews.len(), 2);
            assert_eq!(previews[0].title_id, "4D5307E6");
            assert_eq!(previews[0].current_title_name.as_deref(), Some("Old A"));
            assert_eq!(previews[0].source, "Original Xbox + x360db");
            assert_eq!(previews[0].changes.len(), 2);
            assert!(previews[0]
                .changes
                .iter()
                .all(|change| change.field == "TitleName"));
            assert_eq!(previews[1].title_id, "5345080B");
            assert_eq!(previews[1].changes.len(), 1);
            assert!(previews[1]
                .changes
                .iter()
                .all(|change| change.field == "TitleName"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn batch_apply_is_atomic_per_title_and_reports_partial_failures() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT, Description TEXT);
                     CREATE TABLE DvdCache (TitleId INTEGER, TitleName TEXT, Description TEXT);
                     INSERT INTO ContentItems VALUES
                        (1297287142, 'A row 1', 'A desc 1'),
                        (1297287142, 'A row 2', 'A desc 2'),
                        (1397032971, 'B row 1', 'B desc 1');
                     INSERT INTO DvdCache VALUES
                        (1297287142, 'A cache row', 'A cache desc'),
                        (1397032971, 'B cache row', 'B cache desc');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let items = vec![
                MetadataBatchItem {
                    title_id: "4D5307E6".into(),
                    metadata: GameMetadata {
                        title_name: Some("Updated A".into()),
                        description: Some("Updated A description".into()),
                        ..GameMetadata::default()
                    },
                    source: "Original Xbox".into(),
                },
                MetadataBatchItem {
                    title_id: "5345080B".into(),
                    metadata: GameMetadata {
                        title_name: Some("Updated B".into()),
                        description: Some("Updated B description".into()),
                        ..GameMetadata::default()
                    },
                    source: "Xbox 360".into(),
                },
            ];
            let selection = MetadataFieldSelection {
                title_name: true,
                description: true,
                publisher: false,
                developer: false,
                release_date: false,
                live_rating: false,
                live_raters: false,
            };
            let previews = database.preview_metadata_batch(&items, selection).unwrap();
            assert_eq!(previews.len(), 2);
            assert_eq!(previews[0].changes.len(), 6);
            assert_eq!(previews[1].changes.len(), 4);

            let external = Connection::open(&path).unwrap();
            external
                .execute(
                    "UPDATE ContentItems SET TitleName='External edit' WHERE rowid=2",
                    [],
                )
                .unwrap();
            drop(external);

            let results = database.apply_preview_batch(&previews, &AtomicBool::new(false));

            assert_eq!(results.len(), 2);
            assert_eq!(results[0].state, MetadataBatchApplyState::Failed);
            assert_eq!(results[0].updated_rows, 0);
            assert!(results[0].message.contains("changed after preview"));
            assert_eq!(results[1].state, MetadataBatchApplyState::Applied);
            assert_eq!(results[1].updated_rows, 2);

            let a_rows = database.page("ContentItems", 10, 0).unwrap();
            assert_eq!(a_rows.rows[0][1].as_deref(), Some("A row 1"));
            assert_eq!(a_rows.rows[0][2].as_deref(), Some("A desc 1"));
            assert_eq!(a_rows.rows[1][1].as_deref(), Some("External edit"));
            assert_eq!(a_rows.rows[1][2].as_deref(), Some("A desc 2"));
            let b_rows = database.page("ContentItems", 10, 0).unwrap();
            assert_eq!(b_rows.rows[2][1].as_deref(), Some("Updated B"));
            assert_eq!(b_rows.rows[2][2].as_deref(), Some("Updated B description"));
            let b_cache = database.page("DvdCache", 10, 0).unwrap();
            assert_eq!(b_cache.rows[1][1].as_deref(), Some("Updated B"));
            assert_eq!(b_cache.rows[1][2].as_deref(), Some("Updated B description"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn batch_apply_honors_cancellation_before_writing_any_title() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT);
                     INSERT INTO ContentItems VALUES (1297287142, 'Original');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let items = vec![MetadataBatchItem {
                title_id: "4D5307E6".into(),
                metadata: GameMetadata {
                    title_name: Some("Updated".into()),
                    ..GameMetadata::default()
                },
                source: "Test".into(),
            }];
            let previews = database
                .preview_metadata_batch(&items, MetadataFieldSelection::all())
                .unwrap();
            let cancelled = AtomicBool::new(true);

            let results = database.apply_preview_batch(&previews, &cancelled);

            assert_eq!(results.len(), 1);
            assert_eq!(results[0].state, MetadataBatchApplyState::Cancelled);
            assert_eq!(
                database.page("ContentItems", 10, 0).unwrap().rows[0][1].as_deref(),
                Some("Original")
            );
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn batch_preview_rejects_duplicate_title_ids_and_empty_field_selection() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT);
                     INSERT INTO ContentItems VALUES (1297287142, 'Original');",
                )
                .unwrap();
        }
        {
            let database = ContentDatabase::open(&path).unwrap();
            let item = MetadataBatchItem {
                title_id: "4D5307E6".into(),
                metadata: GameMetadata {
                    title_name: Some("Updated".into()),
                    ..GameMetadata::default()
                },
                source: "Test".into(),
            };
            assert!(database
                .preview_metadata_batch(&[item.clone(), item], MetadataFieldSelection::all())
                .is_err());
            let none_selected = MetadataFieldSelection {
                title_name: false,
                description: false,
                publisher: false,
                developer: false,
                release_date: false,
                live_rating: false,
                live_raters: false,
            };
            assert!(database.preview_metadata_batch(&[], none_selected).is_err());
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn editor_uses_rowid_for_tables_without_a_declared_primary_key() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE NoDeclaredKey (Value TEXT, Notes TEXT);
                    INSERT INTO NoDeclaredKey VALUES ('First', 'Keep');
                    INSERT INTO NoDeclaredKey VALUES ('Second', 'Also keep');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let original = database.page("NoDeclaredKey", 10, 0).unwrap();
            assert_eq!(original.row_ids.len(), 2);
            let mut edited = original.clone();
            edited.rows[1][0] = Some("Updated".into());

            assert_eq!(
                database
                    .save_changes("NoDeclaredKey", &original, &edited)
                    .unwrap(),
                1
            );
            let page = database.page("NoDeclaredKey", 10, 0).unwrap();
            assert_eq!(page.rows[0][0].as_deref(), Some("First"));
            assert_eq!(page.rows[1][0].as_deref(), Some("Updated"));
            assert_eq!(page.rows[1][1].as_deref(), Some("Also keep"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn editor_supports_composite_primary_keys_on_rowid_tables() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE CompositeKey (
                        Region TEXT NOT NULL,
                        GameId INTEGER NOT NULL,
                        Title TEXT,
                        PRIMARY KEY (Region, GameId)
                    );
                    INSERT INTO CompositeKey VALUES ('NA', 1, 'North America');
                    INSERT INTO CompositeKey VALUES ('EU', 1, 'Europe');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let original = database.page("CompositeKey", 10, 0).unwrap();
            assert_eq!(original.row_ids.len(), 2);
            let mut edited = original.clone();
            edited.rows[1][2] = Some("Europe updated".into());

            assert_eq!(
                database
                    .save_changes("CompositeKey", &original, &edited)
                    .unwrap(),
                1
            );
            let actual = database.page("CompositeKey", 10, 0).unwrap();
            assert_eq!(actual.rows[0][2].as_deref(), Some("North America"));
            assert_eq!(actual.rows[1][2].as_deref(), Some("Europe updated"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn editor_rejects_without_rowid_using_sqlite_schema_metadata() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE CompositeKey (
                        Region TEXT NOT NULL,
                        GameId INTEGER NOT NULL,
                        Title TEXT,
                        PRIMARY KEY (Region, GameId)
                    ) WITHOUT ROWID;
                    INSERT INTO CompositeKey VALUES ('NA', 1, 'North America');",
                )
                .unwrap();
        }
        {
            let database = ContentDatabase::open(&path).unwrap();
            let error = database.page("CompositeKey", 10, 0).unwrap_err();
            assert!(error.to_string().contains("WITHOUT ROWID"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn editor_does_not_misread_without_rowid_in_comments_as_schema_metadata() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "-- WITHOUT ROWID is mentioned in a comment only.\nCREATE TABLE CommentedSchema (Id INTEGER PRIMARY KEY, Value TEXT);\nINSERT INTO CommentedSchema VALUES (1, 'Readable');",
                )
                .unwrap();
        }
        {
            let database = ContentDatabase::open(&path).unwrap();
            let page = database.page("CommentedSchema", 10, 0).unwrap();
            assert_eq!(page.rows[0][1].as_deref(), Some("Readable"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn editor_rejects_schema_changes_after_the_table_was_loaded() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE SchemaChanges (Id INTEGER PRIMARY KEY, Title TEXT);
                    INSERT INTO SchemaChanges VALUES (1, 'Original');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let original = database.page("SchemaChanges", 10, 0).unwrap();
            let mut edited = original.clone();
            edited.rows[0][1] = Some("Edited".into());
            let external = Connection::open(&path).unwrap();
            external
                .execute("ALTER TABLE SchemaChanges ADD COLUMN Publisher TEXT", [])
                .unwrap();
            drop(external);

            let error = database
                .save_changes("SchemaChanges", &original, &edited)
                .unwrap_err();

            assert!(error.to_string().contains("schema"));
            assert!(error.to_string().contains("reload"));
            let page = database.page("SchemaChanges", 10, 0).unwrap();
            assert_eq!(page.rows[0][1].as_deref(), Some("Original"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn table_save_rejects_external_changes_to_other_columns_in_the_row() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT, Publisher TEXT);
                 INSERT INTO ContentItems VALUES (1, 'Original', 'Original publisher');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let original = database.page("ContentItems", 10, 0).unwrap();
            let mut edited = original.clone();
            edited.rows[0][2] = Some("New publisher".into());
            let external = Connection::open(&path).unwrap();
            external
                .execute(
                    "UPDATE ContentItems SET TitleName='External edit' WHERE rowid=1",
                    [],
                )
                .unwrap();
            drop(external);
            assert!(database
                .save_changes("ContentItems", &original, &edited)
                .is_err());
            let actual = database.page("ContentItems", 10, 0).unwrap();
            assert_eq!(actual.rows[0][1].as_deref(), Some("External edit"));
            assert_eq!(actual.rows[0][2].as_deref(), Some("Original publisher"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn table_save_rejects_malformed_page_row_shapes_without_panicking() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleName TEXT, Publisher TEXT);
                     INSERT INTO ContentItems VALUES ('Original', 'Original publisher');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let original = database.page("ContentItems", 10, 0).unwrap();

            let mut short_current_row = original.clone();
            short_current_row.rows[0].pop();
            assert!(database
                .save_changes("ContentItems", &original, &short_current_row)
                .is_err());

            let mut short_original_row = original.clone();
            short_original_row.rows[0].pop();
            assert!(database
                .save_changes("ContentItems", &short_original_row, &original)
                .is_err());

            let mut short_blob_flags = original.clone();
            short_blob_flags.blob_cells[0].pop();
            assert!(database
                .save_changes("ContentItems", &original, &short_blob_flags)
                .is_err());

            let unchanged = database.page("ContentItems", 10, 0).unwrap();
            assert_eq!(unchanged.rows[0][0].as_deref(), Some("Original"));
            assert_eq!(unchanged.rows[0][1].as_deref(), Some("Original publisher"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn opening_missing_database_does_not_create_an_empty_file() {
        let path = fixture_path();
        assert!(!path.exists());

        assert!(ContentDatabase::open(&path).is_err());
        assert!(!path.exists());
    }

    #[test]
    fn table_save_preserves_integer_real_text_and_null_storage_classes() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection.execute_batch(
                "CREATE TABLE TypedValues (IntegerValue INTEGER, RealValue REAL, TextValue TEXT, NullInteger INTEGER, BinaryValue BLOB);
                 INSERT INTO TypedValues VALUES (7, 1.25, 'before', NULL, X'010203');"
            ).unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let original = database.page("TypedValues", 10, 0).unwrap();
            assert_eq!(
                original.value_types[0],
                vec![
                    DatabaseValueType::Integer,
                    DatabaseValueType::Real,
                    DatabaseValueType::Text,
                    DatabaseValueType::Null,
                    DatabaseValueType::Blob,
                ]
            );

            let mut edited = original.clone();
            edited.rows[0][0] = Some("8".into());
            edited.rows[0][1] = Some("2.5".into());
            edited.rows[0][2] = Some("after".into());
            edited.rows[0][3] = Some("42".into());
            assert_eq!(
                database
                    .save_changes("TypedValues", &original, &edited)
                    .unwrap(),
                1
            );

            let types: (String, String, String, String, String) = database.connection
                .query_row(
                    "SELECT typeof(IntegerValue), typeof(RealValue), typeof(TextValue), typeof(NullInteger), typeof(BinaryValue) FROM TypedValues",
                    [],
                    |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?, row.get(3)?, row.get(4)?)),
                ).unwrap();
            assert_eq!(
                types,
                (
                    "integer".into(),
                    "real".into(),
                    "text".into(),
                    "integer".into(),
                    "blob".into()
                )
            );
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn table_save_rejects_invalid_numeric_edits_without_changing_the_row() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE TypedValues (IntegerValue INTEGER, RealValue REAL);
                 INSERT INTO TypedValues VALUES (7, 1.25);",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let original = database.page("TypedValues", 10, 0).unwrap();
            let mut edited = original.clone();
            edited.rows[0][0] = Some("not an integer".into());
            assert!(database
                .save_changes("TypedValues", &original, &edited)
                .is_err());

            let saved = database.page("TypedValues", 10, 0).unwrap();
            assert_eq!(saved.rows[0][0].as_deref(), Some("7"));
            assert_eq!(saved.rows[0][1].as_deref(), Some("1.25"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn without_rowid_tables_return_a_clear_unsupported_error() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE CompositeKey (
                        FirstKey TEXT NOT NULL,
                        SecondKey TEXT NOT NULL,
                        Value TEXT,
                        PRIMARY KEY (FirstKey, SecondKey)
                    ) WITHOUT ROWID;
                    INSERT INTO CompositeKey VALUES ('A', 'B', 'Value');",
                )
                .unwrap();
        }
        {
            let database = ContentDatabase::open(&path).unwrap();
            let error = database.page("CompositeKey", 10, 0).unwrap_err();
            assert!(error.to_string().contains("WITHOUT ROWID"));
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn text_values_matching_blob_display_are_still_editable() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleName TEXT, Artwork BLOB);
                 INSERT INTO ContentItems VALUES ('<4 bytes of binary data>', X'01020304');",
                )
                .unwrap();
        }
        {
            let mut database = ContentDatabase::open(&path).unwrap();
            let original = database.page("ContentItems", 10, 0).unwrap();
            assert_eq!(original.blob_cells, vec![vec![false, true]]);
            let mut edited = original.clone();
            edited.rows[0][0] = Some("Edited text".into());
            assert_eq!(
                database
                    .save_changes("ContentItems", &original, &edited)
                    .unwrap(),
                1
            );
            let saved = database.page("ContentItems", 10, 0).unwrap();
            assert_eq!(saved.rows[0][0].as_deref(), Some("Edited text"));
            assert!(saved.blob_cells[0][1]);
            let mut invalid_blob_edit = saved.clone();
            invalid_blob_edit.rows[0][1] = Some("Changed blob".into());
            assert!(database
                .save_changes("ContentItems", &saved, &invalid_blob_edit)
                .is_err());
        }
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn table_save_creates_a_verified_recovery_copy_before_writing() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleName TEXT);
                     INSERT INTO ContentItems VALUES ('Before');",
                )
                .unwrap();
        }
        let mut database = ContentDatabase::open(&path).unwrap();
        let original = database.page("ContentItems", 10, 0).unwrap();
        let mut edited = original.clone();
        edited.rows[0][0] = Some("After".into());
        assert_eq!(
            database
                .save_changes("ContentItems", &original, &edited)
                .unwrap(),
            1
        );
        let backup = database
            .last_recovery_backup_path()
            .expect("table save retains its recovery backup path")
            .to_path_buf();
        let backup_connection =
            Connection::open_with_flags(&backup, OpenFlags::SQLITE_OPEN_READ_ONLY).unwrap();
        let before: String = backup_connection
            .query_row("SELECT TitleName FROM ContentItems", [], |row| row.get(0))
            .unwrap();
        let after: String = database
            .connection
            .query_row("SELECT TitleName FROM ContentItems", [], |row| row.get(0))
            .unwrap();
        assert_eq!(before, "Before");
        assert_eq!(after, "After");
        drop(backup_connection);
        drop(database);
        let _ = fs::remove_file(backup);
        let _ = fs::remove_file(path);
    }

    #[test]
    fn metadata_apply_creates_a_verified_recovery_copy_before_writing() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT);
                     INSERT INTO ContentItems VALUES (1397035009, 'Before');",
                )
                .unwrap();
        }
        let mut database = ContentDatabase::open(&path).unwrap();
        let metadata = GameMetadata {
            title_name: Some("After".into()),
            ..GameMetadata::default()
        };
        let preview = database.preview_metadata("53450001", &metadata).unwrap();
        assert_eq!(
            database
                .apply_preview_changes("53450001", &preview)
                .unwrap(),
            1
        );
        let backup = database
            .last_recovery_backup_path()
            .expect("metadata apply retains its recovery backup path")
            .to_path_buf();
        let backup_connection =
            Connection::open_with_flags(&backup, OpenFlags::SQLITE_OPEN_READ_ONLY).unwrap();
        let before: String = backup_connection
            .query_row("SELECT TitleName FROM ContentItems", [], |row| row.get(0))
            .unwrap();
        let after: String = database
            .connection
            .query_row("SELECT TitleName FROM ContentItems", [], |row| row.get(0))
            .unwrap();
        assert_eq!(before, "Before");
        assert_eq!(after, "After");
        drop(backup_connection);
        drop(database);
        let _ = fs::remove_file(backup);
        let _ = fs::remove_file(path);
    }

    #[test]
    fn batch_metadata_apply_uses_one_pre_batch_recovery_copy() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT);
                     INSERT INTO ContentItems VALUES (1397035009, 'Before One');
                     INSERT INTO ContentItems VALUES (1397035010, 'Before Two');",
                )
                .unwrap();
        }
        let mut database = ContentDatabase::open(&path).unwrap();
        let first = database
            .preview_metadata(
                "53450001",
                &GameMetadata {
                    title_name: Some("After One".into()),
                    ..GameMetadata::default()
                },
            )
            .unwrap();
        let second = database
            .preview_metadata(
                "53450002",
                &GameMetadata {
                    title_name: Some("After Two".into()),
                    ..GameMetadata::default()
                },
            )
            .unwrap();
        let previews = vec![
            MetadataBatchPreview {
                title_id: "53450001".into(),
                current_title_name: Some("Before One".into()),
                source: "test".into(),
                changes: first,
            },
            MetadataBatchPreview {
                title_id: "53450002".into(),
                current_title_name: Some("Before Two".into()),
                source: "test".into(),
                changes: second,
            },
        ];
        let results = database.apply_preview_batch(&previews, &AtomicBool::new(false));
        assert!(results
            .iter()
            .all(|result| result.state == MetadataBatchApplyState::Applied));
        let backup = database
            .last_recovery_backup_path()
            .expect("batch apply retains its pre-batch recovery backup path")
            .to_path_buf();
        let backup_connection =
            Connection::open_with_flags(&backup, OpenFlags::SQLITE_OPEN_READ_ONLY).unwrap();
        let mut statement = backup_connection
            .prepare("SELECT TitleName FROM ContentItems ORDER BY TitleId")
            .unwrap();
        let before: Vec<String> = statement
            .query_map([], |row| row.get(0))
            .unwrap()
            .collect::<rusqlite::Result<Vec<_>>>()
            .unwrap();
        assert_eq!(before, vec!["Before One", "Before Two"]);
        drop(backup_connection);
        drop(database);
        let _ = fs::remove_file(backup);
        let _ = fs::remove_file(path);
    }

    #[test]
    fn metadata_batch_does_not_write_when_recovery_backup_fails() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE ContentItems (TitleId INTEGER, TitleName TEXT);
                     INSERT INTO ContentItems VALUES (1397035009, 'Before');",
                )
                .unwrap();
        }
        let mut database = ContentDatabase::open(&path).unwrap();
        let changes = database
            .preview_metadata(
                "53450001",
                &GameMetadata {
                    title_name: Some("After".into()),
                    ..GameMetadata::default()
                },
            )
            .unwrap();
        database.path = path
            .parent()
            .unwrap()
            .join("missing-recovery-directory")
            .join("content.db");
        let results = database.apply_preview_batch(
            &[MetadataBatchPreview {
                title_id: "53450001".into(),
                current_title_name: Some("Before".into()),
                source: "test".into(),
                changes,
            }],
            &AtomicBool::new(false),
        );
        assert_eq!(results[0].state, MetadataBatchApplyState::Failed);
        assert!(results[0].message.contains("recovery backup failed"));
        assert!(database.last_recovery_backup_path().is_none());
        let current: String = database
            .connection
            .query_row("SELECT TitleName FROM ContentItems", [], |row| row.get(0))
            .unwrap();
        assert_eq!(current, "Before");
        drop(database);
        let _ = fs::remove_file(path);
    }

    #[test]
    fn release_dates_must_be_valid_iso_dates() {
        assert!(valid_iso_date("2024-02-29"));
        assert!(!valid_iso_date("2025-02-29"));
        assert!(!valid_iso_date("2025-13-01"));
        assert!(!valid_iso_date("11/22/2005"));
    }

    #[test]
    fn accepts_lowercase_and_uppercase_hex_prefixes() {
        assert_eq!(parse_title_id("0x4D5307E6").unwrap(), 1_297_287_142);
        assert_eq!(parse_title_id("0X4D5307E6").unwrap(), 1_297_287_142);
    }

    #[test]
    fn rejects_malformed_title_ids() {
        assert!(parse_title_id("4D5307E").is_err());
        assert!(parse_title_id("not-a-hex").is_err());
    }
    #[test]
    fn reports_without_rowid_tables_as_unsupported() {
        let path = fixture_path();
        {
            let connection = Connection::open(&path).unwrap();
            connection
                .execute_batch(
                    "CREATE TABLE CompositeKey (
                        FirstKey TEXT NOT NULL,
                        SecondKey TEXT NOT NULL,
                        Value TEXT,
                        PRIMARY KEY (FirstKey, SecondKey)
                    ) WITHOUT ROWID;
                    INSERT INTO CompositeKey VALUES ('A', 'B', 'Value');",
                )
                .unwrap();
        }

        let database = ContentDatabase::open(&path).unwrap();
        let error = database.page("CompositeKey", 10, 0).unwrap_err();
        assert!(error.to_string().contains("WITHOUT ROWID"));
        drop(database);
        let _ = std::fs::remove_file(path);
    }
}
