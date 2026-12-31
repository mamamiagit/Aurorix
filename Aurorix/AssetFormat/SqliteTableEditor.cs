using System.Data;
using Microsoft.Data.Sqlite;

namespace Aurorix.AssetFormat;

/// <summary>
/// Minimal SQLite table browser/editor. Loads a table into a DataTable (with a hidden rowid
/// column used to target updates), and can write back any rows the user has changed. This is
/// a small, purpose-built stand-in for a tool like "DB Browser for SQLite" - it isn't a general
/// SQL client, just enough to look at and fix content.db values from inside the app.
/// </summary>
public sealed class SqliteTableEditor : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly string _databasePath;
    private DataTable? _originalSnapshot;

    public string? LastBackupPath { get; private set; }
    public string DatabasePath => _databasePath;

    /// <summary>
    /// Restores a verified SQLite backup into the currently open database connection.
    /// A fresh recovery copy is created first and is restored if the selected backup fails validation.
    /// </summary>
    public string RestoreFromBackup(string backupPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        if (!File.Exists(backupPath))
            throw new FileNotFoundException("The selected database backup does not exist.", backupPath);
        if (string.Equals(Path.GetFullPath(backupPath), Path.GetFullPath(_databasePath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The live database cannot be restored from itself.");

        string recoveryBackup = ContentDbUpdater.BackupDatabase(_databasePath);
        try
        {
            RestoreBackupIntoOpenConnection(backupPath);
            ValidateOpenDatabase();
            _originalSnapshot = null;
            return recoveryBackup;
        }
        catch (Exception restoreError)
        {
            try
            {
                RestoreBackupIntoOpenConnection(recoveryBackup);
                ValidateOpenDatabase();
            }
            catch (Exception recoveryError)
            {
                throw new AggregateException(
                    "The selected backup could not be restored, and automatic recovery from the safety backup also failed. Keep both files and recover manually.",
                    restoreError, recoveryError);
            }
            throw new InvalidDataException(
                "The selected backup could not be restored. Aurorix restored the safety copy and left the database unchanged.",
                restoreError);
        }
    }

    private void RestoreBackupIntoOpenConnection(string backupPath)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = backupPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        using var source = new SqliteConnection(builder.ToString());
        source.Open();
        source.BackupDatabase(_connection);
    }

    private void ValidateOpenDatabase()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check";
        object? result = command.ExecuteScalar();
        if (!string.Equals(Convert.ToString(result), "ok", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The restored database did not pass PRAGMA quick_check.");
    }

    public SqliteTableEditor(string databasePath)
    {
        _databasePath = databasePath;
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };
        _connection = new SqliteConnection(connectionString.ToString());
        _connection.Open();
    }

    public List<string> GetTableNames()
    {
        var names = new List<string>();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            names.Add(reader.GetString(0));
        return names;
    }

    /// <summary>Loads a table's rows into a DataTable. First column is a hidden "rowid".</summary>
    public DataTable LoadTable(string tableName)
    {
        // PRAGMA table_list exposes SQLite's parsed WITHOUT ROWID flag (wr). Inspecting
        // the CREATE TABLE SQL text with Contains() is unsafe because comments or string
        // literals can contain the same words without changing the table's storage mode.
        bool tableFound = false;
        bool withoutRowId = false;
        using (var schemaCommand = _connection.CreateCommand())
        {
            schemaCommand.CommandText = "PRAGMA table_list";
            using var schemaReader = schemaCommand.ExecuteReader();
            while (schemaReader.Read())
            {
                // PRAGMA table_list columns: schema, name, type, ncol, wr, strict.
                if (!string.Equals(schemaReader.GetString(0), "main", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(schemaReader.GetString(1), tableName, StringComparison.OrdinalIgnoreCase))
                    continue;

                tableFound = true;
                withoutRowId = schemaReader.GetInt64(4) != 0;
                break;
            }
        }

        if (!tableFound)
            throw new InvalidOperationException($"Table '{tableName}' no longer exists in the database.");

        if (withoutRowId)
            throw new NotSupportedException($"Table '{tableName}' uses WITHOUT ROWID. The current editor cannot safely edit this table because it only supports rowid-based updates.");

        var table = new DataTable(tableName);

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"SELECT rowid AS rowid, * FROM {QuoteIdentifier(tableName)}";
        using var reader = cmd.ExecuteReader();

        for (int i = 0; i < reader.FieldCount; i++)
        {
            Type fieldType = reader.GetFieldType(i);
            table.Columns.Add(reader.GetName(i), fieldType);
        }

        while (reader.Read())
        {
            var row = table.NewRow();
            for (int i = 0; i < reader.FieldCount; i++)
                row[i] = reader.IsDBNull(i) ? DBNull.Value : reader.GetValue(i);
            table.Rows.Add(row);
        }

        // Rows created with DataTable.Rows.Add begin in the Added state. The rows were
        // loaded from SQLite, not created by the user, so accept that baseline immediately.
        // Without this, the editor asks users to save/discard changes when they leave a
        // freshly loaded table even though they have not edited a cell.
        table.AcceptChanges();

        // Keep the hidden row key and binary values visible but non-editable. Converting every
        // SQLite value to text can silently change numeric values and corrupt BLOB fields.
        table.Columns["rowid"]!.ReadOnly = true;
        foreach (DataColumn column in table.Columns)
        {
            if (column.DataType == typeof(byte[]))
                column.ReadOnly = true;
        }

        _originalSnapshot = table.Copy();
        return table;
    }

    /// <summary>
    /// Writes back any rows in the given DataTable whose values differ from what was loaded.
    /// Only the cells that actually changed are written - untouched columns in the same row
    /// are left exactly as they were in the database. Returns the number of rows updated.
    /// </summary>
    public int SaveChanges(DataTable current)
    {
        if (_originalSnapshot is null || _originalSnapshot.TableName != current.TableName)
            throw new InvalidOperationException("SaveChanges called with a table that wasn't loaded via LoadTable.");

        var originalByRowId = _originalSnapshot.Rows.Cast<DataRow>()
            .ToDictionary(r => r["rowid"]!.ToString()!, r => r);

        var dataColumnNames = current.Columns.Cast<DataColumn>()
            .Select(c => c.ColumnName)
            .Where(name => name != "rowid")
            .ToList();

        var pendingUpdates = new List<(long RowId, DataRow Row, DataRow Original, List<string> ChangedColumns)>();
        foreach (DataRow row in current.Rows)
        {
            string rowIdText = row["rowid"]!.ToString()!;
            if (!originalByRowId.TryGetValue(rowIdText, out var original)) continue;
            if (!long.TryParse(rowIdText, out long rowId)) continue;

            var changedColumns = dataColumnNames
                .Where(name => !Equals(row[name], original[name]))
                .ToList();
            if (changedColumns.Count > 0)
                pendingUpdates.Add((rowId, row, original, changedColumns));
        }

        if (pendingUpdates.Count == 0)
        {
            LastBackupPath = null;
            return 0;
        }

        LastBackupPath = ContentDbUpdater.BackupDatabase(_databasePath);
        int updated = 0;
        using var transaction = _connection.BeginTransaction();

        foreach (var pending in pendingUpdates)
        {
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = transaction;
            string setClause = string.Join(", ", pending.ChangedColumns.Select((name, i) => $"{QuoteIdentifier(name)} = @p{i}"));
            string concurrencyClause = string.Join(" AND ", pending.ChangedColumns.Select((name, i) => $"{QuoteIdentifier(name)} IS @original{i}"));
            cmd.CommandText = $"UPDATE {QuoteIdentifier(current.TableName)} SET {setClause} WHERE rowid = @rowid AND {concurrencyClause}";

            for (int i = 0; i < pending.ChangedColumns.Count; i++)
            {
                string name = pending.ChangedColumns[i];
                cmd.Parameters.AddWithValue($"@p{i}", pending.Row[name]);
                cmd.Parameters.AddWithValue($"@original{i}", pending.Original[name]);
            }
            cmd.Parameters.AddWithValue("@rowid", pending.RowId);

            if (cmd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException(
                    $"Row {pending.RowId} in table '{current.TableName}' changed after it was loaded. Reload the table before saving.");
            updated++;
        }

        transaction.Commit();
        _originalSnapshot = current.Copy();
        return updated;
    }

    private static string QuoteIdentifier(string identifier) =>
        $"\"{identifier.Replace("\"", "\"\"")}\"";

    public void Dispose() => _connection.Dispose();
}
