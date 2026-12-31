using Microsoft.Data.Sqlite;
using Aurorix.AssetFormat;
using Xunit;

namespace Aurorix.Tests;

public sealed class SqliteTableEditorTests : IDisposable
{
    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"aurorix-sqlite-editor-{Guid.NewGuid():N}.db");
    private readonly List<string> _backupFiles = new();

    public void Dispose()
    {
        foreach (string path in _backupFiles.Append(_databasePath))
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Best-effort cleanup for temporary test files.
            }
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_databasePath};Pooling=False");
        connection.Open();
        return connection;
    }

    [Fact]
    public void Editor_OpensDatabasePathContainingSemicolons()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"aurorix;sqlite-editor-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "content.db");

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
                command.CommandText = "CREATE TABLE Games (Id INTEGER PRIMARY KEY, TitleName TEXT); INSERT INTO Games (TitleName) VALUES ('Halo');";
                command.ExecuteNonQuery();
            }

            using var editor = new SqliteTableEditor(path);
            var table = editor.LoadTable("Games");
            Assert.Equal("Halo", table.Rows[0]["TitleName"]);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SaveChanges_QuotesTableAndColumnIdentifiers_AndOnlyWritesEditedCells()
    {
        using (var connection = Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE "Game""Library" (
                    Id INTEGER PRIMARY KEY,
                    "Display""Name" TEXT,
                    Publisher TEXT
                );
                INSERT INTO "Game""Library" ("Display""Name", Publisher)
                VALUES ('Old title', 'Original publisher');
                """;
            command.ExecuteNonQuery();
        }

        using (var editor = new SqliteTableEditor(_databasePath))
        {
            var table = editor.LoadTable("Game\"Library");
            table.Rows[0]["Display\"Name"] = "New title";

            Assert.Equal(1, editor.SaveChanges(table));
            Assert.NotNull(editor.LastBackupPath);
            Assert.True(File.Exists(editor.LastBackupPath));
            _backupFiles.Add(editor.LastBackupPath!);
        }

        using var verify = Open();
        using var read = verify.CreateCommand();
        read.CommandText = """SELECT "Display""Name", Publisher FROM "Game""Library" """;
        using var reader = read.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("New title", reader.GetString(0));
        Assert.Equal("Original publisher", reader.GetString(1));
    }

    [Fact]
    public void SaveChanges_RejectsAChangedCellThatWasModifiedExternally()
    {
        using (var connection = Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE Games (
                    Id INTEGER PRIMARY KEY,
                    TitleName TEXT,
                    Publisher TEXT
                );
                INSERT INTO Games (TitleName, Publisher)
                VALUES ('Original title', 'Original publisher');
                """;
            command.ExecuteNonQuery();
        }

        using var editor = new SqliteTableEditor(_databasePath);
        var table = editor.LoadTable("Games");
        table.Rows[0]["TitleName"] = "My title";

        using (var external = Open())
        {
            using var command = external.CreateCommand();
            command.CommandText = "UPDATE Games SET TitleName = 'External title' WHERE Id = 1";
            command.ExecuteNonQuery();
        }

        var error = Assert.Throws<InvalidOperationException>(() => editor.SaveChanges(table));
        Assert.Contains("changed after it was loaded", error.Message);
        Assert.NotNull(editor.LastBackupPath);
        Assert.True(File.Exists(editor.LastBackupPath));
        _backupFiles.Add(editor.LastBackupPath!);

        using var verify = Open();
        using var read = verify.CreateCommand();
        read.CommandText = "SELECT TitleName, Publisher FROM Games WHERE Id = 1";
        using var reader = read.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("External title", reader.GetString(0));
        Assert.Equal("Original publisher", reader.GetString(1));
    }
    [Fact]
    public void LoadTable_MarksDatabaseRowsAsUnchangedUntilTheUserEditsThem()
    {
        using (var connection = Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE Games (
                    Id INTEGER PRIMARY KEY,
                    TitleName TEXT NOT NULL,
                    Publisher TEXT NOT NULL
                );
                INSERT INTO Games (TitleName, Publisher)
                VALUES ('Call of Duty: Modern Warfare 2', 'Activision'),
                       ('Halo 3', 'Microsoft Game Studios');
                """;
            command.ExecuteNonQuery();
        }

        using var editor = new SqliteTableEditor(_databasePath);
        var table = editor.LoadTable("Games");

        Assert.Null(table.GetChanges());
        Assert.All(table.Rows.Cast<System.Data.DataRow>(),
            row => Assert.Equal(System.Data.DataRowState.Unchanged, row.RowState));

        table.Rows[0]["TitleName"] = "Edited title";
        Assert.NotNull(table.GetChanges());
    }

    [Fact]
    public void LoadTable_UsesRowidForTableWithoutDeclaredPrimaryKey()
    {
        using (var connection = Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE NoDeclaredKey (
                    Value TEXT,
                    Notes TEXT
                );
                INSERT INTO NoDeclaredKey VALUES ('First', 'Keep');
                INSERT INTO NoDeclaredKey VALUES ('Second', 'Also keep');
                """;
            command.ExecuteNonQuery();
        }

        using var editor = new SqliteTableEditor(_databasePath);
        var table = editor.LoadTable("NoDeclaredKey");

        Assert.Equal(2, table.Rows.Count);
        Assert.True(table.Columns["rowid"]!.ReadOnly);
        table.Rows[1]["Value"] = "Updated";

        Assert.Equal(1, editor.SaveChanges(table));
        Assert.NotNull(editor.LastBackupPath);
        Assert.True(File.Exists(editor.LastBackupPath));
        _backupFiles.Add(editor.LastBackupPath!);

        using var verify = Open();
        using var read = verify.CreateCommand();
        read.CommandText = "SELECT Value, Notes FROM NoDeclaredKey ORDER BY rowid";
        using var reader = read.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("First", reader.GetString(0));
        Assert.Equal("Keep", reader.GetString(1));
        Assert.True(reader.Read());
        Assert.Equal("Updated", reader.GetString(0));
        Assert.Equal("Also keep", reader.GetString(1));
    }

    [Fact]
    public void LoadTable_DoesNotMisidentifyCommentTextAsWithoutRowid()
    {
        using (var connection = Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                -- WITHOUT ROWID is mentioned here, but this is a normal rowid table.
                CREATE TABLE CommentedSchema (Value TEXT);
                INSERT INTO CommentedSchema VALUES ('Readable');
                """;
            command.ExecuteNonQuery();
        }

        using var editor = new SqliteTableEditor(_databasePath);
        var table = editor.LoadTable("CommentedSchema");

        Assert.Single(table.Rows);
        Assert.Equal("Readable", table.Rows[0]["Value"]);
    }

    [Fact]
    public void LoadTable_ReportsWithoutRowidTablesAsUnsupported()
    {
        using (var connection = Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE CompositeKey (
                    FirstKey TEXT NOT NULL,
                    SecondKey TEXT NOT NULL,
                    Value TEXT,
                    PRIMARY KEY (FirstKey, SecondKey)
                ) WITHOUT ROWID;
                INSERT INTO CompositeKey VALUES ('A', 'B', 'Value');
                """;
            command.ExecuteNonQuery();
        }

        using var editor = new SqliteTableEditor(_databasePath);
        var error = Assert.Throws<NotSupportedException>(() => editor.LoadTable("CompositeKey"));
        Assert.Contains("WITHOUT ROWID", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SaveChanges_TreatsNullAndEmptyStringAsDifferentValues()
    {
        using (var connection = Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE ValuesTable (Value TEXT); INSERT INTO ValuesTable VALUES (NULL);";
            command.ExecuteNonQuery();
        }

        using (var editor = new SqliteTableEditor(_databasePath))
        {
            var table = editor.LoadTable("ValuesTable");
            table.Rows[0]["Value"] = string.Empty;
            Assert.Equal(1, editor.SaveChanges(table));
            Assert.NotNull(editor.LastBackupPath);
            _backupFiles.Add(editor.LastBackupPath!);

            var reloaded = editor.LoadTable("ValuesTable");
            Assert.Equal(string.Empty, reloaded.Rows[0]["Value"]);
            reloaded.Rows[0]["Value"] = DBNull.Value;
            Assert.Equal(1, editor.SaveChanges(reloaded));
            Assert.NotNull(editor.LastBackupPath);
            _backupFiles.Add(editor.LastBackupPath!);
        }

        using var verify = Open();
        using var read = verify.CreateCommand();
        read.CommandText = "SELECT Value FROM ValuesTable";
        using var reader = read.ExecuteReader();
        Assert.True(reader.Read());
        Assert.True(reader.IsDBNull(0));
    }


    [Fact]
    public void RestoreFromBackup_CreatesSafetyCopyAndRestoresVerifiedDatabase()
    {
        using (var connection = Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE Games (Id INTEGER PRIMARY KEY, TitleName TEXT);
                INSERT INTO Games (TitleName) VALUES ('Original title');
                """;
            command.ExecuteNonQuery();
        }

        string selectedBackup = ContentDbUpdater.BackupDatabase(_databasePath);
        _backupFiles.Add(selectedBackup);

        using (var connection = Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE Games SET TitleName = 'Changed title' WHERE Id = 1";
            command.ExecuteNonQuery();
        }

        using var editor = new SqliteTableEditor(_databasePath);
        var beforeRestore = editor.LoadTable("Games");
        Assert.Equal("Changed title", beforeRestore.Rows[0]["TitleName"]);

        string safetyBackup = editor.RestoreFromBackup(selectedBackup);
        _backupFiles.Add(safetyBackup);
        var restored = editor.LoadTable("Games");

        Assert.Equal("Original title", restored.Rows[0]["TitleName"]);
        Assert.True(File.Exists(safetyBackup));
        Assert.True(File.Exists(selectedBackup));
    }

}
