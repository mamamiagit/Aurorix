using Microsoft.Data.Sqlite;

namespace AuroraAssetTool.AssetFormat;

public sealed record ContentDbFieldChange(string Field, string? OldValue, string? NewValue, string? Table = null, int? RowIndex = null, long? RowId = null);

/// <summary>Metadata fields this tool can write. Null/empty values mean "no value to offer". LiveRating is a 0-5 average; LiveRaters is a count when a provider supplies one.</summary>
public sealed record ContentDbMetadata(
    string? TitleName, string? Description, string? Publisher, string? Developer, string? ReleaseDate,
    double? LiveRating = null, int? LiveRaters = null);

/// <summary>One game (by 8-character hex Title ID) and the metadata to apply to it.</summary>
public sealed record ContentDbBatchItem(string HexTitleId, ContentDbMetadata Metadata);

/// <summary>What would change for one game in a batch: its current name plus the changed fields.</summary>
public sealed record ContentDbBatchChange(string HexTitleId, string? CurrentTitleName, List<ContentDbFieldChange> Changes);

/// <summary>
/// Targeted updater for Aurora's content.db. It updates existing ContentItems and DvdCache
/// rows by TitleId and never creates rows. Text fields and optional LiveRating/LiveRaters values
/// are only written when a provider supplies a non-empty value. Optional rating columns are
/// checked by name so older or customized database schemas remain usable. GenreFlag is not
/// written because its Aurora bit encoding is not verified.
/// </summary>
public static class ContentDbUpdater
{
    private static readonly string[] TablesWithMetadata = { "ContentItems", "DvdCache" };

    /// <summary>Converts an 8-character hex Title ID (e.g. "4D5307E6") to the decimal value
    /// content.db actually stores in its TitleId column.</summary>
    public static long HexTitleIdToDecimal(string hexTitleId)
    {
        if (hexTitleId is null || hexTitleId.Length != 8 || !hexTitleId.All(Uri.IsHexDigit))
            throw new ArgumentException("Title ID must contain exactly eight hexadecimal characters.", nameof(hexTitleId));

        return Convert.ToUInt32(hexTitleId, 16);
    }

    /// <summary>
    /// Compares proposed metadata against what's currently in content.db for this Title ID and
    /// returns only the fields that would actually change - lets the caller show a before/after
    /// preview instead of writing blind. Returns an empty list if the Title ID isn't found in
    /// either table, or if nothing would change.
    /// </summary>
    public static List<ContentDbFieldChange> PreviewChanges(string databasePath, string hexTitleId,
        string? titleName, string? description, string? publisher, string? developer, string? releaseDate,
        double? liveRating = null, int? liveRaters = null)
    {
        long titleId = HexTitleIdToDecimal(hexTitleId);
        var changes = new List<ContentDbFieldChange>();

        using var connection = CreateConnection(databasePath);
        connection.Open();

        foreach (string table in TablesWithMetadata)
        {
            if (!TableExists(connection, table)) continue;
            var columns = GetTableColumns(connection, table);
            bool hasLiveRating = columns.Contains("LiveRating");
            bool hasLiveRaters = columns.Contains("LiveRaters");
            string optional = (hasLiveRating ? ", LiveRating" : "") + (hasLiveRaters ? ", LiveRaters" : "");

            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT rowid, TitleName, Description, Publisher, Developer, ReleaseDate{optional} FROM \"{table}\" WHERE TitleId = @titleId ORDER BY rowid";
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
                if (hasLiveRating || hasLiveRaters)
                    AddRatingChanges(changes, reader, columns, 6,
                        new ContentDbMetadata(null, null, null, null, null, liveRating, liveRaters), table, rowIndex, rowId);
            }
        }

        return changes;
    }

    private static void AddIfChanged(List<ContentDbFieldChange> changes, string field, string? oldValue, string? newValue, string table, int rowIndex, long rowId)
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
        string? titleName, string? description, string? publisher, string? developer, string? releaseDate,
        double? metadataLiveRating = null, int? metadataLiveRaters = null)
    {
        var previewChanges = PreviewChanges(databasePath, hexTitleId, titleName, description, publisher, developer, releaseDate,
            metadataLiveRating, metadataLiveRaters);
        return ApplyPreviewChanges(databasePath, previewChanges);
    }

    /// <summary>
    /// Applies the exact changes shown to the user in a metadata preview. The original values
    /// are checked atomically in each UPDATE so a stale preview cannot overwrite external edits.
    /// </summary>
    public static int ApplyPreviewChanges(
        string databasePath,
        IReadOnlyCollection<ContentDbFieldChange> previewChanges,
        bool createBackup = true)
    {
        if (previewChanges.Count == 0)
            return 0;

        if (createBackup)
            BackupDatabase(databasePath);

        using var connection = CreateConnection(databasePath);
        connection.Open();
        using var transaction = connection.BeginTransaction();

        int updatedRows = ApplyPreviewChanges(connection, transaction, previewChanges);
        transaction.Commit();
        return updatedRows;
    }

    // ---------------- Batch (all games at once) ----------------
    // These follow exactly the same rules as PreviewChanges/ApplyChanges above (only existing
    // rows, only non-empty incoming values, never blank a field) - they just do many games on
    // one connection, and ApplyBatch writes everything in ONE transaction so a failure part-way
    // through leaves content.db exactly as it was.

    /// <summary>
    /// Applies only the cells represented by the preview. Each UPDATE includes the original
    /// value in its WHERE clause, so a concurrent edit after preview creation is detected
    /// atomically with the write rather than checked in a separate query.
    /// </summary>
    private static int ApplyPreviewChanges(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyCollection<ContentDbFieldChange> changes)
    {
        var allowedFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TitleName", "Description", "Publisher", "Developer", "ReleaseDate",
            "LiveRating", "LiveRaters"
        };
        var updatedRows = new HashSet<(string Table, long RowId)>();

        foreach (var change in changes)
        {
            if (change.Table is not string table || change.RowId is not long rowId ||
                !TablesWithMetadata.Contains(table) || !allowedFields.Contains(change.Field))
                throw new InvalidOperationException("The metadata preview contains an invalid row or field reference. Rebuild the preview before applying changes.");

            string quotedTable = $"\"{table.Replace("\"", "\"\"")}\"";
            string quotedField = $"\"{change.Field.Replace("\"", "\"\"")}\"";
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"UPDATE {quotedTable} SET {quotedField} = @newValue WHERE rowid = @rowId AND {quotedField} IS @oldValue";
            command.Parameters.AddWithValue("@newValue", (object?)change.NewValue ?? DBNull.Value);
            command.Parameters.AddWithValue("@rowId", rowId);
            command.Parameters.AddWithValue("@oldValue", (object?)change.OldValue ?? DBNull.Value);

            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException($"The metadata preview is stale: '{change.Field}' in row {rowId} of '{table}' changed after the preview was created. No metadata changes were committed. Rebuild the preview.");

            updatedRows.Add((table, rowId));
        }

        return updatedRows.Count;
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = @name LIMIT 1";
        cmd.Parameters.AddWithValue("@name", table);
        return cmd.ExecuteScalar() is not null;
    }

    private static HashSet<string> GetTableColumns(SqliteConnection connection, string table)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{table.Replace("\"", "\"\"")}\")";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            columns.Add(reader.GetString(1));
        return columns;
    }

    private static string FormatNumber(double value) =>
        value.ToString("0.################", System.Globalization.CultureInfo.InvariantCulture);

    private static string FormatNumber(int value) =>
        value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static void AddRatingChanges(List<ContentDbFieldChange> changes, SqliteDataReader reader,
        HashSet<string> columns, int firstOptionalIndex, ContentDbMetadata metadata, string table, int rowIndex, long rowId)
    {
        int index = firstOptionalIndex;
        if (columns.Contains("LiveRating"))
        {
            string? oldValue = reader.IsDBNull(index) ? null :
                Convert.ToString(reader.GetValue(index), System.Globalization.CultureInfo.InvariantCulture);
            if (metadata.LiveRating is double rating &&
                (!double.TryParse(oldValue, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double oldRating) ||
                 Math.Abs(oldRating - rating) > 0.0000001))
                changes.Add(new ContentDbFieldChange("LiveRating", oldValue, FormatNumber(rating), table, rowIndex, rowId));
            index++;
        }
        if (columns.Contains("LiveRaters"))
        {
            string? oldValue = reader.IsDBNull(index) ? null :
                Convert.ToString(reader.GetValue(index), System.Globalization.CultureInfo.InvariantCulture);
            if (metadata.LiveRaters is int raters &&
                (!int.TryParse(oldValue, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int oldRaters) ||
                 oldRaters != raters))
                changes.Add(new ContentDbFieldChange("LiveRaters", oldValue, FormatNumber(raters), table, rowIndex, rowId));
        }
    }

    /// <summary>Every distinct Title ID present in ContentItems or DvdCache, as 8-character hex
    /// (the form x360db and the GameData folders use). Title ID 0 and NULLs are skipped.</summary>
    public static List<string> GetAllTitleIdsHex(string databasePath)
    {
        var ids = new SortedSet<uint>();

        using var connection = CreateConnection(databasePath);
        connection.Open();

        foreach (string table in TablesWithMetadata)
        {
            if (!TableExists(connection, table)) continue;

            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT DISTINCT TitleId FROM \"{table}\" WHERE TitleId IS NOT NULL";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long value = reader.GetInt64(0);
                if (value <= 0 || value > uint.MaxValue) continue;
                ids.Add((uint)value);
            }
        }

        return ids.Select(id => id.ToString("X8")).ToList();
    }

    /// <summary>Compares proposed metadata for many games against content.db and returns only
    /// the games that would actually change (with just their changed fields).</summary>
    public static List<ContentDbBatchChange> PreviewBatch(string databasePath, IEnumerable<ContentDbBatchItem> items)
    {
        var results = new List<ContentDbBatchChange>();

        using var connection = CreateConnection(databasePath);
        connection.Open();
        var tables = TablesWithMetadata.Where(t => TableExists(connection, t)).ToList();

        foreach (var item in items)
        {
            long titleId = HexTitleIdToDecimal(item.HexTitleId);
            string? currentName = null;
            var changes = new List<ContentDbFieldChange>();

            foreach (string table in tables)
            {
                using var cmd = connection.CreateCommand();
                var columns = GetTableColumns(connection, table);
                bool hasLiveRating = columns.Contains("LiveRating");
                bool hasLiveRaters = columns.Contains("LiveRaters");
                string optional = (hasLiveRating ? ", LiveRating" : "") + (hasLiveRaters ? ", LiveRaters" : "");
                cmd.CommandText = $"SELECT rowid, TitleName, Description, Publisher, Developer, ReleaseDate{optional} FROM \"{table}\" WHERE TitleId = @titleId ORDER BY rowid";
                cmd.Parameters.AddWithValue("@titleId", titleId);
                using var reader = cmd.ExecuteReader();
                int rowIndex = 0;
                while (reader.Read())
                {
                    rowIndex++;
                    long rowId = reader.GetInt64(0);
                    currentName ??= reader.IsDBNull(1) ? null : reader.GetString(1);
                    AddIfChanged(changes, "TitleName", reader.IsDBNull(1) ? null : reader.GetString(1), item.Metadata.TitleName, table, rowIndex, rowId);
                    AddIfChanged(changes, "Description", reader.IsDBNull(2) ? null : reader.GetString(2), item.Metadata.Description, table, rowIndex, rowId);
                    AddIfChanged(changes, "Publisher", reader.IsDBNull(3) ? null : reader.GetString(3), item.Metadata.Publisher, table, rowIndex, rowId);
                    AddIfChanged(changes, "Developer", reader.IsDBNull(4) ? null : reader.GetString(4), item.Metadata.Developer, table, rowIndex, rowId);
                    AddIfChanged(changes, "ReleaseDate", reader.IsDBNull(5) ? null : reader.GetString(5), item.Metadata.ReleaseDate, table, rowIndex, rowId);
                    if (hasLiveRating || hasLiveRaters)
                        AddRatingChanges(changes, reader, columns, 6, item.Metadata, table, rowIndex, rowId);
                }
            }

            if (changes.Count > 0)
                results.Add(new ContentDbBatchChange(item.HexTitleId, currentName, changes));
        }

        return results;
    }

    /// <summary>Applies metadata to every row (in both tables) of every listed game, in a single
    /// transaction. Returns the total number of rows updated.</summary>
    public static int ApplyBatch(string databasePath, IEnumerable<ContentDbBatchItem> items)
    {
        var batchItems = items.ToList();
        if (batchItems.Count == 0)
            return 0;

        var previewChanges = PreviewBatch(databasePath, batchItems);
        return ApplyPreviewBatch(databasePath, previewChanges);
    }

    /// <summary>
    /// Applies the exact per-game preview shown to the user for a batch update.
    /// This operation is synchronous and does not expose a mid-transaction cancellation point.
    /// Callers should check cancellation before starting. Once the transaction begins, SQLite
    /// either commits the complete batch or rolls it back if the process exits before commit.
    /// </summary>
    public static int ApplyPreviewBatch(
        string databasePath,
        IReadOnlyCollection<ContentDbBatchChange> previewChanges,
        bool createBackup = true) =>
        ApplyPreviewBatch(databasePath, previewChanges, createBackup, beforeCommit: null);

    internal static int ApplyPreviewBatch(
        string databasePath,
        IReadOnlyCollection<ContentDbBatchChange> previewChanges,
        bool createBackup,
        Action? beforeCommit)
    {
        var fieldChanges = previewChanges.SelectMany(item => item.Changes).ToList();
        if (fieldChanges.Count == 0)
            return 0;

        if (createBackup)
            BackupDatabase(databasePath);

        using var connection = CreateConnection(databasePath);
        connection.Open();
        using var transaction = connection.BeginTransaction();

        int updatedRows = ApplyPreviewChanges(connection, transaction, fieldChanges);
        beforeCommit?.Invoke();
        transaction.Commit();
        return updatedRows;
    }

    /// <summary>Saves a full copy of the database next to it (content.backup-yyyyMMdd-HHmmss.db)
    /// using SQLite's own backup routine, so the copy is consistent even if the file is in use.
    /// Returns the path of the copy.</summary>
    public static string BackupDatabase(string databasePath) =>
        BackupDatabase(databasePath, (sourcePath, destinationPath) => File.Move(sourcePath, destinationPath));

    internal static string BackupDatabase(string databasePath, Action<string, string> promoteBackup)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(promoteBackup);
        if (!File.Exists(databasePath))
            throw new FileNotFoundException(
                $"The content database '{databasePath}' does not exist. No backup was created.",
                databasePath);

        string directory = Path.GetDirectoryName(databasePath) ?? ".";
        string baseName = Path.GetFileNameWithoutExtension(databasePath);
        string backupPath = Path.Combine(directory, $"{baseName}.backup-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db");
        string temporaryBackupPath = backupPath + $".{Guid.NewGuid():N}.tmp";

        try
        {
            // Build the backup under a temporary name. A failed backup or validation must
            // never leave a partial file that looks like a completed recovery point.
            using (var source = CreateConnection(databasePath))
            using (var destination = CreateConnection(temporaryBackupPath))
            {
                source.Open();
                destination.Open();
                source.BackupDatabase(destination);
            }

            using (var verification = CreateConnection(temporaryBackupPath, SqliteOpenMode.ReadOnly))
            {
                verification.Open();
                using var command = verification.CreateCommand();
                command.CommandText = "PRAGMA quick_check";
                object? result = command.ExecuteScalar();
                if (!string.Equals(Convert.ToString(result), "ok", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The SQLite backup did not pass PRAGMA quick_check.");
            }

            promoteBackup(temporaryBackupPath, backupPath);
            return backupPath;
        }
        catch
        {
            try { if (File.Exists(temporaryBackupPath)) File.Delete(temporaryBackupPath); }
            catch { /* preserve the original backup failure */ }
            throw;
        }
    }
    private static SqliteConnection CreateConnection(
        string databasePath,
        SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = mode,
            Pooling = false,
        };
        return new SqliteConnection(connectionString.ToString());
    }

}
