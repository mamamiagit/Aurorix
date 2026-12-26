using System.Collections;
using AuroraAssetTool.AssetFormat;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aurorix.Tests;

public sealed class ContentDbUpdaterTests
{
    [Fact]
    public void PreviewChanges_IncludesEveryMatchingRowAcrossBothTables()
    {
        string path = CreateDatabase(includeContentItems: true, includeDvdCache: true);
        try
        {
            const string titleId = "4D5307E6";
            var changes = ContentDbUpdater.PreviewChanges(
                path, titleId, "Updated title", null, null, null, null);

            Assert.Equal(3, changes.Count);
            var identities = changes.Select(change => (change.Table, change.RowId)).Distinct().ToList();
            Assert.True(identities.Count == 3,
                $"Expected three distinct table/row identities, got {identities.Count}: " +
                string.Join(", ", changes.Select(change => $"{change.Table}:{change.RowId}:{change.Field}")));
            Assert.Contains(changes, change => change.Table == "ContentItems");
            Assert.Contains(changes, change => change.Table == "DvdCache");

            int updated = ContentDbUpdater.ApplyChanges(
                path, titleId, "Updated title", null, null, null, null);
            Assert.Equal(3, updated);

            string baseName = Path.GetFileNameWithoutExtension(path);
            string[] backups = Directory.GetFiles(Path.GetDirectoryName(path)!, $"{baseName}.backup-*.db");
            Assert.Single(backups);
            using (var backupConnection = new SqliteConnection($"Data Source={backups[0]};Pooling=False"))
            {
                backupConnection.Open();
                using var backupCommand = backupConnection.CreateCommand();
                backupCommand.CommandText = "SELECT COUNT(*) FROM (SELECT TitleName FROM ContentItems UNION ALL SELECT TitleName FROM DvdCache) WHERE TitleName LIKE 'Old %'";
                Assert.Equal(3L, (long)backupCommand.ExecuteScalar()!);
            }

            using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM (SELECT TitleName FROM ContentItems UNION ALL SELECT TitleName FROM DvdCache) WHERE TitleName = 'Updated title'";
            Assert.Equal(3L, (long)command.ExecuteScalar()!);
        }
        finally
        {
            CleanupDatabaseFiles(path);
        }
    }

    [Fact]
    public void ApplyPreviewChanges_ReturnsTheBackupCreatedBeforeWriting()
    {
        string path = CreateDatabase(includeContentItems: true, includeDvdCache: true);
        try
        {
            var preview = ContentDbUpdater.PreviewChanges(
                path, "4D5307E6", "Updated title", null, null, null, null);

            int updated = ContentDbUpdater.ApplyPreviewChanges(path, preview, out string? backupPath);

            Assert.Equal(3, updated);
            Assert.NotNull(backupPath);
            Assert.True(File.Exists(backupPath));
            using var backup = new SqliteConnection($"Data Source={backupPath};Pooling=False");
            backup.Open();
            using var command = backup.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM (SELECT TitleName FROM ContentItems UNION ALL SELECT TitleName FROM DvdCache) WHERE TitleName LIKE 'Old %'";
            Assert.Equal(3L, (long)command.ExecuteScalar()!);
        }
        finally
        {
            CleanupDatabaseFiles(path);
        }
    }

    [Fact]
    public void PreviewAndApply_SkipMetadataTablesThatDoNotExist()
    {
        string path = CreateDatabase(includeContentItems: false, includeDvdCache: true);
        try
        {
            const string titleId = "4D5307E6";
            var changes = ContentDbUpdater.PreviewChanges(
                path, titleId, "Updated title", null, null, null, null);

            Assert.Single(changes);
            Assert.Equal("DvdCache", changes[0].Table);
            Assert.Equal(1, ContentDbUpdater.ApplyChanges(
                path, titleId, "Updated title", null, null, null, null));
        }
        finally
        {
            CleanupDatabaseFiles(path);
        }
    }


    [Fact]
    public void ApplyBatch_EnumeratesSingleUseInputOnlyOnce()
    {
        string path = CreateDatabase(includeContentItems: true, includeDvdCache: true);
        try
        {
            var items = new SingleUseEnumerable<ContentDbBatchItem>(
                new[]
                {
                    new ContentDbBatchItem(
                        "4D5307E6",
                        new ContentDbMetadata("Updated title", null, null, null, null))
                });

            int updated = ContentDbUpdater.ApplyBatch(path, items);

            Assert.Equal(3, updated);
            string baseName = Path.GetFileNameWithoutExtension(path);
            string[] backups = Directory.GetFiles(Path.GetDirectoryName(path)!, $"{baseName}.backup-*.db");
            Assert.Single(backups);
            using (var backupConnection = new SqliteConnection($"Data Source={backups[0]};Pooling=False"))
            {
                backupConnection.Open();
                using var backupCommand = backupConnection.CreateCommand();
                backupCommand.CommandText = "SELECT COUNT(*) FROM (SELECT TitleName FROM ContentItems UNION ALL SELECT TitleName FROM DvdCache) WHERE TitleName LIKE 'Old %'";
                Assert.Equal(3L, (long)backupCommand.ExecuteScalar()!);
            }

            using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM (SELECT TitleName FROM ContentItems UNION ALL SELECT TitleName FROM DvdCache) WHERE TitleName = 'Updated title'";
            Assert.Equal(3L, (long)command.ExecuteScalar()!);
        }
        finally
        {
            CleanupDatabaseFiles(path);
        }
    }

    [Fact]
    public void ApplyPreviewChanges_RejectsExternalEditsMadeAfterPreview()
    {
        string path = CreateDatabase(includeContentItems: true, includeDvdCache: true);
        try
        {
            const string titleId = "4D5307E6";
            var preview = ContentDbUpdater.PreviewChanges(
                path, titleId, "Updated title", null, null, null, null);
            Assert.Equal(3, preview.Count);

            using (var external = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                external.Open();
                using var command = external.CreateCommand();
                command.CommandText = "UPDATE ContentItems SET TitleName = 'External edit' WHERE rowid = (SELECT MIN(rowid) FROM ContentItems)";
                command.ExecuteNonQuery();
            }

            var error = Assert.Throws<InvalidOperationException>(
                () => ContentDbUpdater.ApplyPreviewChanges(path, preview));
            Assert.Contains("preview is stale", error.Message);

            using var verify = new SqliteConnection($"Data Source={path};Pooling=False");
            verify.Open();
            using var read = verify.CreateCommand();
            read.CommandText = "SELECT TitleName FROM ContentItems UNION ALL SELECT TitleName FROM DvdCache ORDER BY TitleName";
            using var reader = read.ExecuteReader();
            var values = new List<string>();
            while (reader.Read()) values.Add(reader.GetString(0));
            Assert.Equal(new[] { "External edit", "Old B", "Old C" }, values);
        }
        finally
        {
            CleanupDatabaseFiles(path);
        }
    }

    [Fact]
    public void ApplyPreviewBatch_RejectsExternalEditsAndRollsBackTheWholeBatch()
    {
        string path = CreateDatabase(includeContentItems: true, includeDvdCache: true);
        try
        {
            var item = new ContentDbBatchItem(
                "4D5307E6",
                new ContentDbMetadata("Updated title", null, null, null, null));
            var preview = ContentDbUpdater.PreviewBatch(path, new[] { item });
            Assert.Single(preview);
            Assert.Equal(3, preview[0].Changes.Count);

            using (var external = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                external.Open();
                using var command = external.CreateCommand();
                command.CommandText = "UPDATE DvdCache SET TitleName = 'External edit' WHERE rowid = (SELECT MIN(rowid) FROM DvdCache)";
                command.ExecuteNonQuery();
            }

            var error = Assert.Throws<InvalidOperationException>(
                () => ContentDbUpdater.ApplyPreviewBatch(path, preview));
            Assert.Contains("preview is stale", error.Message, StringComparison.OrdinalIgnoreCase);

            using var verify = new SqliteConnection($"Data Source={path};Pooling=False");
            verify.Open();
            using var read = verify.CreateCommand();
            read.CommandText = "SELECT TitleName FROM ContentItems UNION ALL SELECT TitleName FROM DvdCache ORDER BY TitleName";
            using var reader = read.ExecuteReader();
            var values = new List<string>();
            while (reader.Read()) values.Add(reader.GetString(0));
            Assert.Equal(new[] { "External edit", "Old A", "Old B" }, values);
        }
        finally
        {
            CleanupDatabaseFiles(path);
        }
    }

    private sealed class SingleUseEnumerable<T>(IEnumerable<T> values) : IEnumerable<T>
    {
        private bool _enumerated;

        public IEnumerator<T> GetEnumerator()
        {
            if (_enumerated)
                throw new InvalidOperationException("This enumerable can only be enumerated once.");
            _enumerated = true;
            return values.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void CleanupDatabaseFiles(string path)
    {
        string directory = Path.GetDirectoryName(path)!;
        string baseName = Path.GetFileNameWithoutExtension(path);
        foreach (string file in Directory.GetFiles(directory, $"{baseName}.backup-*.db").Append(path))
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string CreateDatabase(bool includeContentItems, bool includeDvdCache)
    {
        string path = Path.Combine(Path.GetTempPath(), $"aurorix-content-db-{Guid.NewGuid():N}.db");
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();

        foreach (string table in new[] { "ContentItems", "DvdCache" })
        {
            if (table == "ContentItems" && !includeContentItems) continue;
            if (table == "DvdCache" && !includeDvdCache) continue;

            using var create = connection.CreateCommand();
            create.CommandText = $"CREATE TABLE {table} (TitleId INTEGER NOT NULL, TitleName TEXT, Description TEXT, Publisher TEXT, Developer TEXT, ReleaseDate TEXT)";
            create.ExecuteNonQuery();
        }

        long id = ContentDbUpdater.HexTitleIdToDecimal("4D5307E6");
        if (includeContentItems)
        {
            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO ContentItems (TitleId, TitleName) VALUES (@id, 'Old A'), (@id, 'Old B')";
            insert.Parameters.AddWithValue("@id", id);
            insert.ExecuteNonQuery();
        }
        if (includeDvdCache)
        {
            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO DvdCache (TitleId, TitleName) VALUES (@id, 'Old C')";
            insert.Parameters.AddWithValue("@id", id);
            insert.ExecuteNonQuery();
        }

        return path;
    }
}
