using System.Data;
using Microsoft.Data.Sqlite;

namespace AuroraAssetTool.AssetFormat;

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

    public SqliteTableEditor(string databasePath)
    {
        _databasePath = Path.GetFullPath(databasePath);
        _connection = new SqliteConnection($"Data Source={_databasePath};Mode=ReadWriteCreate;Pooling=False;");
        _connection.Open();
    }

    /// <summary>Creates a consistent SQLite backup before editing the database.</summary>
    public string CreateBackup()
    {
        string directory = Path.GetDirectoryName(_databasePath)!;
        string name = Path.GetFileNameWithoutExtension(_databasePath);
        string backupPath = Path.Combine(
            directory,
            $"{name}.{DateTime.UtcNow:yyyyMMddHHmmssfff}.{Guid.NewGuid():N}.bak");

        using var destination = new SqliteConnection(
            $"Data Source={backupPath};Mode=ReadWriteCreate;Pooling=False;");
        destination.Open();
        _connection.BackupDatabase(destination);
        return backupPath;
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
        var table = new DataTable(tableName);

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"SELECT rowid AS rowid, * FROM {QuoteIdentifier(tableName)}";
        using var reader = cmd.ExecuteReader();

        for (int i = 0; i < reader.FieldCount; i++)
        {
            Type fieldType = reader.GetFieldType(i);
            if (fieldType == typeof(object))
                fieldType = typeof(string);
            table.Columns.Add(reader.GetName(i), fieldType);
        }

        while (reader.Read())
        {
            var row = table.NewRow();
            for (int i = 0; i < reader.FieldCount; i++)
                row[i] = reader.IsDBNull(i) ? DBNull.Value : reader.GetValue(i);
            table.Rows.Add(row);
        }

        // Keep the internal row key and binary values visible but non-editable. Stringifying
        // every SQLite value silently changed integer/real values to TEXT and made BLOB editing
        // write the literal "System.Byte[]" back to the database.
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

        // Column NAMES, not DataColumn objects: the snapshot is a separate copy of the table,
        // so its DataColumn objects are different from current's. Indexing a row with a column
        // object from the other table throws "Column 'X' does not belong to table Y".
        var dataColumnNames = current.Columns.Cast<DataColumn>()
            .Select(c => c.ColumnName)
            .Where(name => name != "rowid")
            .ToList();

        int updated = 0;
        using var transaction = _connection.BeginTransaction();

        foreach (DataRow row in current.Rows)
        {
            string rowIdText = row["rowid"]!.ToString()!;
            if (!originalByRowId.TryGetValue(rowIdText, out var original)) continue;
            if (!long.TryParse(rowIdText, out long rowId)) continue;

            var changedColumns = dataColumnNames
                .Where(name => !Equals(row[name], original[name]))
                .ToList();
            if (changedColumns.Count == 0) continue;

            using var cmd = _connection.CreateCommand();
            cmd.Transaction = transaction;
            string setClause = string.Join(", ", changedColumns.Select((name, i) => $"{QuoteIdentifier(name)} = @p{i}"));
            string concurrencyClause = string.Join(" AND ", changedColumns.Select((name, i) => $"{QuoteIdentifier(name)} IS @original{i}"));
            cmd.CommandText = $"UPDATE {QuoteIdentifier(current.TableName)} SET {setClause} WHERE rowid = @rowid AND {concurrencyClause}";

            for (int i = 0; i < changedColumns.Count; i++)
            {
                string name = changedColumns[i];
                cmd.Parameters.AddWithValue($"@p{i}", row[name]);
                cmd.Parameters.AddWithValue($"@original{i}", original[name]);
            }
            cmd.Parameters.AddWithValue("@rowid", rowId);

            if (cmd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException(
                    $"Row {rowId} in table '{current.TableName}' changed after it was loaded. Reload the table before saving.");
            updated++;
        }

        transaction.Commit();
        _originalSnapshot = current.Copy();
        return updated;
    }

    private static string QuoteIdentifier(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"") + "\"";

    public void Dispose() => _connection.Dispose();
}
