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
    public void DatabasePathsContainingSemicolons_AreHandledAsLiteralPaths()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"aurorix;sqlite-path-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "content.db");
        string? backupPath = null;

        try
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Pooling = false,
            };
            using (var connection = new SqliteConnection(connectionString.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE ContentItems (
                        TitleId INTEGER NOT NULL,
                        TitleName TEXT,
                        Description TEXT,
                        Publisher TEXT,
                        Developer TEXT,
                        ReleaseDate TEXT
                    );
                    INSERT INTO ContentItems (TitleId, TitleName)
                    VALUES (1297287142, 'Original title');
                    """;
                command.ExecuteNonQuery();
            }

            var preview = ContentDbUpdater.PreviewChanges(
                path, "4D5307E6", "Updated title", null, null, null, null);
            Assert.Single(preview);

            backupPath = ContentDbUpdater.BackupDatabase(path);
            Assert.True(File.Exists(backupPath));
            Assert.Equal(1, ContentDbUpdater.ApplyPreviewChanges(path, preview, createBackup: false));

            using var backup = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = backupPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
            backup.Open();
            using var read = backup.CreateCommand();
            read.CommandText = "SELECT TitleName FROM ContentItems";
            Assert.Equal("Original title", Convert.ToString(read.ExecuteScalar()));
        }
        finally
        {
            if (backupPath is not null && File.Exists(backupPath)) File.Delete(backupPath);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BackupDatabase_IncludesCommittedWalDataAndProducesHealthyCopy()
    {
        string path = Path.Combine(Path.GetTempPath(), $"aurorix-content-wal-{Guid.NewGuid():N}.db");
        try
        {
            using var writer = new SqliteConnection($"Data Source={path};Pooling=False");
            writer.Open();

            using (var journal = writer.CreateCommand())
            {
                journal.CommandText = "PRAGMA journal_mode=WAL";
                Assert.Equal("wal", Convert.ToString(journal.ExecuteScalar()));
            }
            using (var checkpoint = writer.CreateCommand())
            {
                checkpoint.CommandText = "PRAGMA wal_autocheckpoint=0";
                checkpoint.ExecuteNonQuery();
            }
            using (var write = writer.CreateCommand())
            {
                write.CommandText = """
                    CREATE TABLE WalData (Id INTEGER PRIMARY KEY, Value TEXT NOT NULL);
                    INSERT INTO WalData (Value) VALUES ('committed but not checkpointed');
                    """;
                write.ExecuteNonQuery();
            }

            Assert.True(File.Exists(path + "-wal"));
            Assert.True(new FileInfo(path + "-wal").Length > 0);

            string backupPath = ContentDbUpdater.BackupDatabase(path);

            using var backup = new SqliteConnection(
                $"Data Source={backupPath};Mode=ReadOnly;Pooling=False");
            backup.Open();
            using (var integrity = backup.CreateCommand())
            {
                integrity.CommandText = "PRAGMA quick_check";
                Assert.Equal("ok", Convert.ToString(integrity.ExecuteScalar()));
            }
            using (var read = backup.CreateCommand())
            {
                read.CommandText = "SELECT Value FROM WalData WHERE Id = 1";
                Assert.Equal("committed but not checkpointed", Convert.ToString(read.ExecuteScalar()));
            }
            Assert.True(File.Exists(backupPath));
        }
        finally
        {
            CleanupDatabaseFiles(path);
        }
    }

    [Fact]
    public void BackupDatabase_CanRestoreTheExactPreChangeDatabase()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"aurorix-content-restore-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string databasePath = Path.Combine(directory, "content.db");
        string restoredPath = Path.Combine(directory, "content-restored.db");

        try
        {
            using (var database = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                database.Open();
                using var command = database.CreateCommand();
                command.CommandText = """
                    CREATE TABLE Metadata (Id INTEGER PRIMARY KEY, Value TEXT NOT NULL);
                    INSERT INTO Metadata (Value) VALUES ('before update');
                    """;
                command.ExecuteNonQuery();
            }

            string backupPath = ContentDbUpdater.BackupDatabase(databasePath);
            Assert.True(File.Exists(backupPath));

            using (var database = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                database.Open();
                using var update = database.CreateCommand();
                update.CommandText = "UPDATE Metadata SET Value = 'after update' WHERE Id = 1";
                Assert.Equal(1, update.ExecuteNonQuery());
            }

            using (var backup = new SqliteConnection(
                $"Data Source={backupPath};Mode=ReadOnly;Pooling=False"))
            using (var restored = new SqliteConnection(
                $"Data Source={restoredPath};Mode=ReadWriteCreate;Pooling=False"))
            {
                backup.Open();
                restored.Open();
                backup.BackupDatabase(restored);
            }

            using (var restored = new SqliteConnection(
                $"Data Source={restoredPath};Mode=ReadOnly;Pooling=False"))
            {
                restored.Open();
                using var integrity = restored.CreateCommand();
                integrity.CommandText = "PRAGMA quick_check";
                Assert.Equal("ok", Convert.ToString(integrity.ExecuteScalar()));

                using var read = restored.CreateCommand();
                read.CommandText = "SELECT Value FROM Metadata WHERE Id = 1";
                Assert.Equal("before update", Convert.ToString(read.ExecuteScalar()));
            }

            using (var original = new SqliteConnection(
                $"Data Source={databasePath};Mode=ReadOnly;Pooling=False"))
            {
                original.Open();
                using var read = original.CreateCommand();
                read.CommandText = "SELECT Value FROM Metadata WHERE Id = 1";
                Assert.Equal("after update", Convert.ToString(read.ExecuteScalar()));
            }
        }
        finally
        {
            CleanupDatabaseFiles(databasePath);
            CleanupDatabaseFiles(restoredPath);
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BackupDatabase_RejectsMissingSourceWithoutCreatingAnEmptyDatabase()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"aurorix-missing-db-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "content.db");

        try
        {
            var error = Assert.Throws<FileNotFoundException>(
                () => ContentDbUpdater.BackupDatabase(path));

            Assert.Contains("does not exist", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(path));
            Assert.Empty(Directory.GetFiles(directory, "content.backup-*.db*"));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BackupDatabase_WhenSourceIsMalformed_PreservesSourceAndRemovesTemporaryBackup()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"aurorix-malformed-db-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "content.db");
        byte[] original = System.Text.Encoding.UTF8.GetBytes("not a SQLite database");
        File.WriteAllBytes(path, original);

        try
        {
            Exception? error = Record.Exception(() => ContentDbUpdater.BackupDatabase(path));

            Assert.NotNull(error);
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Empty(Directory.GetFiles(directory, "content.backup-*.db*"));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ApplyPreviewBatch_WhenDatabaseWriteFails_RollsBackAllChangesAndKeepsRestorableBackup()
    {
        string path = CreateDatabase(includeContentItems: true, includeDvdCache: true);
        try
        {
            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TRIGGER RejectDvdCacheUpdate
                    BEFORE UPDATE ON DvdCache
                    BEGIN
                        SELECT RAISE(ABORT, 'injected write failure');
                    END;
                    """;
                command.ExecuteNonQuery();
            }

            var item = new ContentDbBatchItem(
                "4D5307E6",
                new ContentDbMetadata("Updated title", null, null, null, null));
            var preview = ContentDbUpdater.PreviewBatch(path, new[] { item });
            Assert.Single(preview);
            Assert.Equal(3, preview[0].Changes.Count);

            var error = Assert.Throws<SqliteException>(
                () => ContentDbUpdater.ApplyPreviewBatch(path, preview));
            Assert.Contains("injected write failure", error.Message, StringComparison.OrdinalIgnoreCase);

            string[] expected = { "Old A", "Old B", "Old C" };
            using (var verify = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                verify.Open();
                using var read = verify.CreateCommand();
                read.CommandText = """
                    SELECT TitleName FROM ContentItems
                    UNION ALL
                    SELECT TitleName FROM DvdCache
                    ORDER BY TitleName
                    """;
                using var reader = read.ExecuteReader();
                var actual = new List<string>();
                while (reader.Read())
                    actual.Add(reader.GetString(0));
                Assert.Equal(expected, actual);
            }

            string[] backups = Directory.GetFiles(
                Path.GetDirectoryName(path)!,
                $"{Path.GetFileNameWithoutExtension(path)}.backup-*.db");
            string backupPath = Assert.Single(backups);
            using (var backup = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = backupPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString()))
            {
                backup.Open();
                using var integrity = backup.CreateCommand();
                integrity.CommandText = "PRAGMA quick_check";
                Assert.Equal("ok", Convert.ToString(integrity.ExecuteScalar()));

                using var read = backup.CreateCommand();
                read.CommandText = """
                    SELECT TitleName FROM ContentItems
                    UNION ALL
                    SELECT TitleName FROM DvdCache
                    ORDER BY TitleName
                    """;
                using var reader = read.ExecuteReader();
                var backupTitles = new List<string>();
                while (reader.Read())
                    backupTitles.Add(reader.GetString(0));
                Assert.Equal(expected, backupTitles);
            }
        }
        finally
        {
            CleanupDatabaseFiles(path);
        }
    }

    [Fact]
    public void ApplyPreviewBatch_WhenChildProcessTerminatesBeforeCommit_RollsBackAndKeepsRestorableBackup()
    {
        string path = CreateDatabase(includeContentItems: true, includeDvdCache: true);
        try
        {
            int exitCode = CrashHarnessRunner.Run("--crash-db-batch", path);
            Assert.NotEqual(0, exitCode);

            string[] expected = { "Old A", "Old B", "Old C" };
            using (var verify = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                verify.Open();
                using var read = verify.CreateCommand();
                read.CommandText = """
                    SELECT TitleName FROM ContentItems
                    UNION ALL
                    SELECT TitleName FROM DvdCache
                    ORDER BY TitleName
                    """;
                using var reader = read.ExecuteReader();
                var actual = new List<string>();
                while (reader.Read())
                    actual.Add(reader.GetString(0));
                Assert.Equal(expected, actual);
            }

            string[] backups = Directory.GetFiles(
                Path.GetDirectoryName(path)!,
                $"{Path.GetFileNameWithoutExtension(path)}.backup-*.db");
            string backupPath = Assert.Single(backups);
            using var backup = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = backupPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString());
            backup.Open();

            using (var integrity = backup.CreateCommand())
            {
                integrity.CommandText = "PRAGMA quick_check";
                Assert.Equal("ok", Convert.ToString(integrity.ExecuteScalar()));
            }

            using var backupRead = backup.CreateCommand();
            backupRead.CommandText = """
                SELECT TitleName FROM ContentItems
                UNION ALL
                SELECT TitleName FROM DvdCache
                ORDER BY TitleName
                """;
            using var backupReader = backupRead.ExecuteReader();
            var backupTitles = new List<string>();
            while (backupReader.Read())
                backupTitles.Add(backupReader.GetString(0));
            Assert.Equal(expected, backupTitles);
        }
        finally
        {
            CleanupDatabaseFiles(path);
        }
    }

    [Fact]
    public void ApplyPreviewBatch_WhenChildProcessTerminatesBeforeCommit_RollsBackAndKeepsRestorableBackup()
    {
        string path = CreateDatabase(includeContentItems: true, includeDvdCache: true);
        try
        {
            int exitCode = AuroraAssetTool.Tests.CrashHarnessRunner.Run("--crash-db-batch", path);
            Assert.NotEqual(0, exitCode);

            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT TitleName FROM ContentItems ORDER BY rowid";
                using var reader = command.ExecuteReader();
                Assert.True(reader.Read());
                Assert.Equal("Old A", reader.GetString(0));
                Assert.True(reader.Read());
                Assert.Equal("Old B", reader.GetString(0));
                Assert.False(reader.Read());
            }

            string directory = Path.GetDirectoryName(path)!;
            string baseName = Path.GetFileNameWithoutExtension(path);
            string backupPath = Assert.Single(Directory.GetFiles(directory, $"{baseName}.backup-*.db"));
            using var backup = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = backupPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
            backup.Open();
            using var integrity = backup.CreateCommand();
            integrity.CommandText = "PRAGMA quick_check";
            Assert.Equal("ok", Convert.ToString(integrity.ExecuteScalar()));

            using var backupRead = backup.CreateCommand();
            backupRead.CommandText = "SELECT TitleName FROM ContentItems ORDER BY rowid";
            using var backupReader = backupRead.ExecuteReader();
            Assert.True(backupReader.Read());
            Assert.Equal("Old A", backupReader.GetString(0));
            Assert.True(backupReader.Read());
            Assert.Equal("Old B", backupReader.GetString(0));
            Assert.False(backupReader.Read());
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
        string[] sidecars = { path, path + "-wal", path + "-shm", path + "-journal" };
        foreach (string file in Directory.GetFiles(directory, $"{baseName}.backup-*.db").Concat(sidecars))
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
