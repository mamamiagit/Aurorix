using Microsoft.Data.Sqlite;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace RustRewrite.Tests;

public sealed class SqliteTableEditorTests : IDisposable
{
    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"aurorix-sqlite-identifiers-{Guid.NewGuid():N}.db");

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_databasePath};Pooling=False");
        connection.Open();
        return connection;
    }

    [Fact]
    public void LoadAndSave_QuotesTableAndColumnIdentifiers()
    {
        using (var connection = Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE "Game""Library" (
                    Id INTEGER PRIMARY KEY,
                    "Display""Name" TEXT
                );
                INSERT INTO "Game""Library" ("Display""Name") VALUES ('Old title');
                """;
            command.ExecuteNonQuery();
        }

        using (var editor = new SqliteTableEditor(_databasePath))
        {
            var table = editor.LoadTable("Game\"Library");
            table.Rows[0]["Display\"Name"] = "New title";

            Assert.Equal(1, editor.SaveChanges(table));
        }

        using var verify = Open();
        using var read = verify.CreateCommand();
        read.CommandText = """SELECT "Display""Name" FROM "Game""Library" """;
        Assert.Equal("New title", read.ExecuteScalar());
    }

    [Fact]
    public void SaveChanges_TreatsNullAndEmptyStringAsDifferentValues()
    {
        using (var connection = Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE ValuesTable (Value TEXT);
                INSERT INTO ValuesTable (Value) VALUES (NULL), ('');
                """;
            command.ExecuteNonQuery();
        }

        using (var editor = new SqliteTableEditor(_databasePath))
        {
            var table = editor.LoadTable("ValuesTable");
            table.Rows[0]["Value"] = "";
            table.Rows[1]["Value"] = DBNull.Value;

            Assert.Equal(2, editor.SaveChanges(table));
        }

        using var verify = Open();
        using var read = verify.CreateCommand();
        read.CommandText = "SELECT Value FROM ValuesTable ORDER BY rowid";
        using var reader = read.ExecuteReader();
        Assert.True(reader.Read());
        Assert.False(reader.IsDBNull(0));
        Assert.Equal("", reader.GetString(0));
        Assert.True(reader.Read());
        Assert.True(reader.IsDBNull(0));
    }

    [Fact]
    public void SaveChanges_RejectsCellsChangedByAnotherWriter()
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

        using var verify = Open();
        using var read = verify.CreateCommand();
        read.CommandText = "SELECT TitleName FROM Games WHERE Id = 1";
        Assert.Equal("External title", read.ExecuteScalar());
    }

    [Fact]
    public void CreateBackup_CapturesConsistentDatabaseSnapshot()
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

        string backupPath;
        using (var editor = new SqliteTableEditor(_databasePath))
            backupPath = editor.CreateBackup();

        try
        {
            using (var external = Open())
            {
                using var command = external.CreateCommand();
                command.CommandText = "UPDATE Games SET TitleName = 'Later title' WHERE Id = 1";
                command.ExecuteNonQuery();
            }

            using var backup = new SqliteConnection($"Data Source={backupPath};Pooling=False");
            backup.Open();
            using var read = backup.CreateCommand();
            read.CommandText = "SELECT TitleName FROM Games WHERE Id = 1";
            Assert.Equal("Original title", read.ExecuteScalar());
        }
        finally
        {
            if (File.Exists(backupPath)) File.Delete(backupPath);
        }
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(_databasePath))
                File.Delete(_databasePath);
        }
        catch
        {
            // Best-effort cleanup for temporary test files.
        }
    }
}
