using Microsoft.Data.Sqlite;

namespace AuroraAssetTool.AssetFormat;

public sealed record ContentDbFieldChange(string Field, string? OldValue, string? NewValue);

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
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT TitleName, Description, Publisher, Developer, ReleaseDate FROM \"{table}\" WHERE TitleId = @titleId LIMIT 1";
            cmd.Parameters.AddWithValue("@titleId", titleId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) continue;

            AddIfChanged(changes, "TitleName", reader.IsDBNull(0) ? null : reader.GetString(0), titleName);
            AddIfChanged(changes, "Description", reader.IsDBNull(1) ? null : reader.GetString(1), description);
            AddIfChanged(changes, "Publisher", reader.IsDBNull(2) ? null : reader.GetString(2), publisher);
            AddIfChanged(changes, "Developer", reader.IsDBNull(3) ? null : reader.GetString(3), developer);
            AddIfChanged(changes, "ReleaseDate", reader.IsDBNull(4) ? null : reader.GetString(4), releaseDate);
            break; // ContentItems and DvdCache should already agree with each other where both exist
        }

        return changes;
    }

    private static void AddIfChanged(List<ContentDbFieldChange> changes, string field, string? oldValue, string? newValue)
    {
        if (string.IsNullOrWhiteSpace(newValue)) return; // never propose blanking a field
        if (string.Equals(oldValue?.Trim(), newValue.Trim(), StringComparison.Ordinal)) return;
        changes.Add(new ContentDbFieldChange(field, oldValue, newValue));
    }

    /// <summary>
    /// Applies the given metadata to every row (across ContentItems and DvdCache) matching this
    /// Title ID. Only non-empty fields are written. Returns the total number of rows updated.
    /// </summary>
    public static int ApplyChanges(string databasePath, string hexTitleId,
        string? titleName, string? description, string? publisher, string? developer, string? releaseDate)
    {
        long titleId = HexTitleIdToDecimal(hexTitleId);
        int totalUpdated = 0;

        using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        connection.Open();
        using var transaction = connection.BeginTransaction();

        foreach (string table in TablesWithMetadata)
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
}
