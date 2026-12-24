using Microsoft.Data.Sqlite;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace Aurorix.Tests;

public sealed class SqliteTableEditorTypeTests : IDisposable
{
    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"aurorix-sqlite-types-{Guid.NewGuid():N}.db");

    [Fact]
    public void LoadAndSave_PreservesNumericAndBlobColumnTypes()
    {
        using (var connection = Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE TypedValues (
                    Id INTEGER PRIMARY KEY,
                    Name TEXT,
                    Ratio REAL,
                    BlobData BLOB
                );
                INSERT INTO TypedValues (Id, Name, Ratio, BlobData)
                VALUES (7, 'before', 1.25, X'010203');
                """;
            command.ExecuteNonQuery();
        }

        using (var editor = new SqliteTableEditor(_databasePath))
        {
            var table = editor.LoadTable("TypedValues");
            Assert.Equal(typeof(long), table.Columns["Id"]!.DataType);
            Assert.Equal(typeof(double), table.Columns["Ratio"]!.DataType);
            Assert.Equal(typeof(byte[]), table.Columns["BlobData"]!.DataType);
            Assert.True(table.Columns["rowid"]!.ReadOnly);
            Assert.True(table.Columns["BlobData"]!.ReadOnly);
            Assert.Equal(7L, (long)table.Rows[0]["Id"]);
            Assert.Equal(1.25d, (double)table.Rows[0]["Ratio"]);
            Assert.Equal(new byte[] { 1, 2, 3 }, (byte[])table.Rows[0]["BlobData"]);

            table.Rows[0]["Name"] = "after";
            table.Rows[0]["Ratio"] = 2.5d;
            Assert.Equal(1, editor.SaveChanges(table));
        }

        using var verify = Open();
        using var read = verify.CreateCommand();
        read.CommandText = "SELECT typeof(Id), typeof(Ratio), typeof(BlobData), Name, Ratio, hex(BlobData) FROM TypedValues WHERE Id = 7";
        using var reader = read.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("integer", reader.GetString(0));
        Assert.Equal("real", reader.GetString(1));
        Assert.Equal("blob", reader.GetString(2));
        Assert.Equal("after", reader.GetString(3));
        Assert.Equal(2.5d, reader.GetDouble(4));
        Assert.Equal("010203", reader.GetString(5));
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_databasePath};Pooling=False");
        connection.Open();
        return connection;
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(_databasePath))
                File.Delete(_databasePath);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
