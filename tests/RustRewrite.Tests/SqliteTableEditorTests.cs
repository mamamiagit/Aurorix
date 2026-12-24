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
