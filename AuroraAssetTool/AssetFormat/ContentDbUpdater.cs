using Microsoft.Data.Sqlite;

namespace AuroraAssetTool.AssetFormat;

public sealed record ContentDbFieldChange(
    string Field, string? OldValue, string? NewValue,
    string? Table = null, int? RowIndex = null, long? RowId = null);

/// <summary>
/// Targeted updater for Aurora's content.db - specifically for filling in game metadata
/// (title, description, publisher, developer, release date) the way Aurora's own online
/// metadata download would. Only touches ContentItems and DvdCache - the two tables confirmed,
/// from a real content.db, to hold this per-game metadata - and only UPDATEs rows that already
/// exist there (matched by TitleId). It never creates rows: Aurora itself owns discovering
/// content and creating those rows via its own directory scan, and this only fills in blanks
/// on top of that. Fields are only overwritten when the incoming value is non-empty, so a
/// source with partial data can never blank out something already there.
/// </summary>
public static class ContentDbUpdater
{
    private static readonly string[] TablesWithMetadata = { "ContentItems", "DvdCache" };

    /// <summary>Converts an 8-character hex Title ID (e.g. "4D5307E6") to the decimal value
    /// content.db actually stores in its TitleId column.</summary>
    public static long HexTitleIdToDecimal(string hexTitleId)
    {
        if (hexTitleId is null || hexTitleId.Length != 8 || !hexTitleId.All(Uri.IsHexDigit))
            throw new ArgumentException("Title ID must be exactly 8 hexadecimal characters.", nameof(hexTitleId));

        return Convert.ToUInt32(hexTitleId, 16);
    }

    /// <summary>
    /// Compares proposed metadata against what's currently in content.db for this Title ID and
    /// returns only the fields that would actually change - lets the caller show a before/after
    /// preview instead of writing blind. Returns an empty list if the Title ID isn't found in
    /// either table, or if nothing would change.
    /// </summary>
    public static List<ContentDbFieldChange> PreviewChanges(string databasePath, string hexTitleId,
        string? titleName, string? description, string? publisher, string? developer, string? releaseDate)
    {
        long titleId = HexTitleIdToDecimal(hexTitleId);
        var changes = new List<ContentDbFieldChange>();

        using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        connection.Open();

        foreach (string table in TablesWithMetadata)
        {
            if (!TableExists(connection, table)) continue;

            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT rowid, TitleName, Description, Publisher, Developer, ReleaseDate FROM \"{table}\" WHERE TitleId = @titleId ORDER BY rowid";
            cmd.Parameters.AddWithValue("@titleId", titleId);
            using var reader = cmd.ExecuteReader();
            int rowIndex = 0;
            while (reader.Read())
            {
                rowIndex++;
                long rowId = reader.GetInt64(0);
                AddIfChanged(changes, "TitleName", reader.IsDBNull(1) ? null : reader.GetString(1), titleName, table, rowIndex, rowId);
                AddIfChanged(changes, "Description", reader.IsDBNull(2) ? null : reader.GetString(2), description, table, rowIndex, rowId);
                AddIfChanged(changes, "Publisher", reader.IsDBNull(3) ? null : reader.GetString(3), publisher, table, rowIndex, rowId);
                AddIfChanged(changes, "Developer", reader.IsDBNull(4) ? null : reader.GetString(4), developer, table, rowIndex, rowId);
                AddIfChanged(changes, "ReleaseDate", reader.IsDBNull(5) ? null : reader.GetString(5), releaseDate, table, rowIndex, rowId);
            }
        }

        return changes;
    }

    private static void AddIfChanged(
        List<ContentDbFieldChange> changes, string field, string? oldValue, string? newValue,
        string table, int rowIndex, long rowId)
    {
        if (string.IsNullOrWhiteSpace(newValue)) return; // never propose blanking a field
        if (string.Equals(oldValue?.Trim(), newValue.Trim(), StringComparison.Ordinal)) return;
        changes.Add(new ContentDbFieldChange(field, oldValue, newValue, table, rowIndex, rowId));
    }

    /// <summary>
    /// Applies the given metadata to every row (across ContentItems and DvdCache) matching this
    /// Title ID. Only non-empty fields are written. Returns the total number of rows updated.
    /// </summary>
    public static int ApplyChanges(string databasePath, string hexTitleId,
        string? titleName, string? description, string? publisher, string? developer, string? releaseDate)
    {
        long titleId = HexTitleIdToDecimal(hexTitleId);
        if (PreviewChanges(databasePath, hexTitleId, titleName, description, publisher, developer, releaseDate).Count == 0)
            return 0;

        // Preserve a consistent recovery copy before changing the user's library database.
        BackupDatabase(databasePath);
        int totalUpdated = 0;

        using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        connection.Open();
        var existingTables = TablesWithMetadata.Where(table => TableExists(connection, table)).ToList();
        using var transaction = connection.BeginTransaction();

        foreach (string table in existingTables)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;

            var setClauses = new List<string>();
            void AddSet(string column, string? value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                setClauses.Add($"{column} = @{column}");
                cmd.Parameters.AddWithValue($"@{column}", value);
            }

            AddSet("TitleName", titleName);
            AddSet("Description", description);
            AddSet("Publisher", publisher);
            AddSet("Developer", developer);
            AddSet("ReleaseDate", releaseDate);

            if (setClauses.Count == 0) continue;

            cmd.CommandText = $"UPDATE \"{table}\" SET {string.Join(", ", setClauses)} WHERE TitleId = @titleId";
            cmd.Parameters.AddWithValue("@titleId", titleId);

            totalUpdated += cmd.ExecuteNonQuery();
        }

        transaction.Commit();
        return totalUpdated;
    }
    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = @name LIMIT 1";
        cmd.Parameters.AddWithValue("@name", table);
        return cmd.ExecuteScalar() is not null;
    }


    /// <summary>Creates a consistent SQLite backup next to the database before an edit.</summary>
    public static string BackupDatabase(string databasePath)
    {
        string fullPath = Path.GetFullPath(databasePath);
        string directory = Path.GetDirectoryName(fullPath)!;
        string baseName = Path.GetFileNameWithoutExtension(fullPath);
        string backupPath = Path.Combine(
            directory,
            $"{baseName}.backup-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.db");

        using var source = new SqliteConnection($"Data Source={fullPath};Pooling=False");
        using var destination = new SqliteConnection($"Data Source={backupPath};Pooling=False");
        source.Open();
        destination.Open();
        source.BackupDatabase(destination);
        return backupPath;
    }


}
