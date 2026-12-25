using AuroraAssetTool.AssetFormat;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AuroraAssetTool.Tests;

/// <summary>Tests for the "apply metadata to all games" code, run against a throwaway SQLite
/// file that mimics the parts of Aurora's content.db this tool touches.</summary>
public sealed class ContentDbBatchTests : IDisposable
{
    // Title IDs as the decimal integers content.db stores, and as the hex the app uses.
    private const long HaloDecimal = 0x4D5307E6;   // 4D5307E6
    private const long ForzaDecimal = 0x4D530910;  // 4D530910
    private const long OtherDecimal = 0x41560817;  // 41560817 (never found on x360db in these tests)

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aurora-test-{Guid.NewGuid():N}.db");
    private readonly List<string> _extraFiles = new();

    public ContentDbBatchTests()
    {
        using var connection = Open(_dbPath);
        foreach (string table in new[] { "ContentItems", "DvdCache" })
        {
            Exec(connection, $"CREATE TABLE \"{table}\" (Id INTEGER PRIMARY KEY, TitleId INTEGER, TitleName TEXT, " +
                             "Description TEXT, Publisher TEXT, Developer TEXT, ReleaseDate TEXT, GenreFlag INTEGER, LiveRating REAL, LiveRaters INTEGER)");
        }

        // Halo: in both tables, wrong name, no publisher.
        Exec(connection, $"INSERT INTO ContentItems (TitleId, TitleName, Description, GenreFlag, LiveRating, LiveRaters) VALUES ({HaloDecimal}, 'halo 3 (my name)', 'old text', 7, 4.5, 120)");
        Exec(connection, $"INSERT INTO DvdCache (TitleId, TitleName) VALUES ({HaloDecimal}, 'halo 3 (my name)')");
        // Forza: already matches what we will offer.
        Exec(connection, $"INSERT INTO ContentItems (TitleId, TitleName, Publisher) VALUES ({ForzaDecimal}, 'Forza Motorsport 3', 'Microsoft Game Studios')");
        // A game x360db will not know, plus junk rows that must be ignored.
        Exec(connection, $"INSERT INTO ContentItems (TitleId, TitleName) VALUES ({OtherDecimal}, 'Mystery Homebrew')");
        Exec(connection, "INSERT INTO ContentItems (TitleId, TitleName) VALUES (0, 'zero id')");
        Exec(connection, "INSERT INTO ContentItems (TitleId, TitleName) VALUES (NULL, 'null id')");
    }

    public void Dispose()
    {
        foreach (string path in _extraFiles.Append(_dbPath))
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
        }
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        return connection;
    }

    private static void Exec(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static T? Scalar<T>(string path, string sql)
    {
        using var connection = Open(path);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        object? value = cmd.ExecuteScalar();
        return value is null or DBNull ? default : (T)Convert.ChangeType(value, typeof(T));
    }

    private static ContentDbMetadata HaloMeta() => new("Halo 3", "The finale.", "Microsoft Game Studios", "Bungie", "2007-09-25");
    private static ContentDbMetadata ForzaMeta() => new("Forza Motorsport 3", "", "Microsoft Game Studios", null, null);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("123456789")]
    [InlineData("GGGGGGGG")]
    public void HexTitleIdToDecimal_RejectsMalformedTitleIds(string? titleId)
    {
        Assert.Throws<ArgumentException>(() => ContentDbUpdater.HexTitleIdToDecimal(titleId!));
    }

    [Fact]
    public void GetAllTitleIdsHex_ListsEachGameOnce_AndSkipsZeroAndNull()
    {
        var ids = ContentDbUpdater.GetAllTitleIdsHex(_dbPath);

        Assert.Equal(new[] { "41560817", "4D5307E6", "4D530910" }, ids);
    }

    [Fact]
    public void PreviewBatch_ListsOnlyGamesThatWouldChange()
    {
        var items = new[]
        {
            new ContentDbBatchItem("4D5307E6", HaloMeta()),
            new ContentDbBatchItem("4D530910", ForzaMeta()),   // already matches (blank fields are ignored)
            new ContentDbBatchItem("FFFFFFFF", HaloMeta()),    // not in content.db at all
        };

        var changes = ContentDbUpdater.PreviewBatch(_dbPath, items);

        var halo = Assert.Single(changes);
        Assert.Equal("4D5307E6", halo.HexTitleId);
        Assert.Equal("halo 3 (my name)", halo.CurrentTitleName);
        Assert.Contains(halo.Changes, c => c is { Field: "TitleName", NewValue: "Halo 3" });
        Assert.Contains(halo.Changes, c => c.Field == "Publisher");
        Assert.Equal(10, halo.Changes.Count);
        Assert.Contains(halo.Changes, c => c is { Field: "TitleName", Table: "DvdCache" });
    }

    [Fact]
    public void PreviewChanges_ReportsEveryDuplicateRowThatApplyChangesWillUpdate()
    {
        using (var connection = Open(_dbPath))
        {
            Exec(connection, $@"INSERT INTO ContentItems (TitleId, TitleName)
                VALUES ({HaloDecimal}, 'Halo 3 duplicate row')");
        }

        var changes = ContentDbUpdater.PreviewChanges(_dbPath, "4D5307E6",
            "Halo 3", "The finale.", "Microsoft Game Studios", "Bungie", "2007-09-25");

        Assert.Equal(15, changes.Count);
        Assert.Contains(changes, change => change.Table == "ContentItems" && change.RowIndex == 2 && change.RowId == 6);
    }

    [Fact]
    public void PreviewBatch_ReportsEveryDuplicateRowThatApplyBatchWillUpdate()
    {
        using (var connection = Open(_dbPath))
        {
            Exec(connection, $@"INSERT INTO ContentItems (TitleId, TitleName)
                VALUES ({HaloDecimal}, 'Halo 3 duplicate row')");
        }

        var changes = ContentDbUpdater.PreviewBatch(_dbPath, new[]
        {
            new ContentDbBatchItem("4D5307E6", HaloMeta()),
        });

        var halo = Assert.Single(changes);
        Assert.Equal(15, halo.Changes.Count);
        Assert.Equal(10, halo.Changes.Count(c => c.Table == "ContentItems"));
        Assert.Equal(5, halo.Changes.Count(c => c.Table == "DvdCache"));
        Assert.All(halo.Changes.Where(c => c.Table == "ContentItems" && c.RowIndex == 2),
            change => Assert.Equal(6, change.RowId));

        var singlePreview = ContentDbUpdater.PreviewChanges(_dbPath, "4D5307E6",
            "Halo 3", "The finale.", "Microsoft Game Studios", "Bungie", "2007-09-25");
        Assert.Equal(15, singlePreview.Count);
    }

    [Fact]
    public void PreviewBatch_ReportsDvdCacheChangesEvenWhenContentItemsAlreadyMatches()
    {
        using (var connection = Open(_dbPath))
        {
            Exec(connection, $@"UPDATE ContentItems SET TitleName = 'Halo 3', Description = 'The finale.',
                Publisher = 'Microsoft Game Studios', Developer = 'Bungie', ReleaseDate = '2007-09-25'
                WHERE TitleId = {HaloDecimal}");
        }

        var changes = ContentDbUpdater.PreviewBatch(_dbPath, new[]
        {
            new ContentDbBatchItem("4D5307E6", HaloMeta()),
        });

        var halo = Assert.Single(changes);
        Assert.NotEmpty(halo.Changes);
        Assert.All(halo.Changes, change => Assert.Equal("DvdCache", change.Table));
    }

    [Fact]
    public void ApplyBatch_UpdatesBothTables_AndNeverTouchesOtherColumnsOrGames()
    {
        string backupPattern = $"{Path.GetFileNameWithoutExtension(_dbPath)}.backup-*.db";
        var backupsBefore = Directory.GetFiles(Path.GetDirectoryName(_dbPath)!, backupPattern).ToHashSet();

        int rows = ContentDbUpdater.ApplyBatch(_dbPath, new[]
        {
            new ContentDbBatchItem("4D5307E6", HaloMeta()),
            new ContentDbBatchItem("4D530910", ForzaMeta()),
        });

        // Only the two Halo rows have actual previewed changes. Forza already matches and is not rewritten.
        Assert.Equal(2, rows);
        var createdBackups = Directory.GetFiles(Path.GetDirectoryName(_dbPath)!, backupPattern)
            .Where(path => !backupsBefore.Contains(path))
            .ToArray();
        Assert.Single(createdBackups);
        _extraFiles.AddRange(createdBackups);
        Assert.Equal("halo 3 (my name)", Scalar<string>(createdBackups[0], $"SELECT TitleName FROM ContentItems WHERE TitleId = {HaloDecimal}"));
        Assert.Equal("Halo 3", Scalar<string>(_dbPath, $"SELECT TitleName FROM ContentItems WHERE TitleId = {HaloDecimal}"));
        Assert.Equal("Halo 3", Scalar<string>(_dbPath, $"SELECT TitleName FROM DvdCache WHERE TitleId = {HaloDecimal}"));
        Assert.Equal("Bungie", Scalar<string>(_dbPath, $"SELECT Developer FROM ContentItems WHERE TitleId = {HaloDecimal}"));
        Assert.Equal("2007-09-25", Scalar<string>(_dbPath, $"SELECT ReleaseDate FROM ContentItems WHERE TitleId = {HaloDecimal}"));

        // With no incoming rating data, existing rating values and GenreFlag are preserved.
        Assert.Equal(7, Scalar<int>(_dbPath, $"SELECT GenreFlag FROM ContentItems WHERE TitleId = {HaloDecimal}"));
        Assert.Equal(4.5, Scalar<double>(_dbPath, $"SELECT LiveRating FROM ContentItems WHERE TitleId = {HaloDecimal}"));
        Assert.Equal(120, Scalar<int>(_dbPath, $"SELECT LiveRaters FROM ContentItems WHERE TitleId = {HaloDecimal}"));

        // A blank incoming value never blanks an existing one; other games are untouched.
        Assert.Equal("Microsoft Game Studios", Scalar<string>(_dbPath, $"SELECT Publisher FROM ContentItems WHERE TitleId = {ForzaDecimal}"));
        Assert.Equal("Mystery Homebrew", Scalar<string>(_dbPath, $"SELECT TitleName FROM ContentItems WHERE TitleId = {OtherDecimal}"));
    }

    [Fact]
    public void PreviewAndApplyBatch_UpdateLiveRatingAndRatersWhenSupplied()
    {
        var metadata = new ContentDbMetadata(
            "Halo 3", null, null, null, null, LiveRating: 4.25, LiveRaters: 987);

        var items = new[] { new ContentDbBatchItem("4D5307E6", metadata) };
        var preview = ContentDbUpdater.PreviewBatch(_dbPath, items);
        var changes = Assert.Single(preview).Changes;

        Assert.Contains(changes, c => c is { Field: "LiveRating", NewValue: "4.25" });
        Assert.Contains(changes, c => c is { Field: "LiveRaters", NewValue: "987" });

        ContentDbUpdater.ApplyBatch(_dbPath, items);

        Assert.Equal(4.25, Scalar<double>(_dbPath, $"SELECT LiveRating FROM ContentItems WHERE TitleId = {HaloDecimal}"));
        Assert.Equal(987, Scalar<int>(_dbPath, $"SELECT LiveRaters FROM ContentItems WHERE TitleId = {HaloDecimal}"));
    }

    [Fact]
    public void PreviewAndApplyChanges_UpdateLiveRatingAndRatersWhenSupplied()
    {
        var preview = ContentDbUpdater.PreviewChanges(_dbPath, "4D5307E6",
            null, null, null, null, null, liveRating: 4.75, liveRaters: 321);

        Assert.Contains(preview, c => c is { Field: "LiveRating", NewValue: "4.75" });
        Assert.Contains(preview, c => c is { Field: "LiveRaters", NewValue: "321" });

        int rows = ContentDbUpdater.ApplyChanges(_dbPath, "4D5307E6",
            null, null, null, null, null, metadataLiveRating: 4.75, metadataLiveRaters: 321);

        Assert.Equal(2, rows);
        Assert.Equal(4.75, Scalar<double>(_dbPath, $"SELECT LiveRating FROM ContentItems WHERE TitleId = {HaloDecimal}"));
        Assert.Equal(321, Scalar<int>(_dbPath, $"SELECT LiveRaters FROM ContentItems WHERE TitleId = {HaloDecimal}"));
    }

    [Fact]
    public void ApplyBatch_AfterwardsPreviewShowsNothingLeftToChange()
    {
        var items = new[] { new ContentDbBatchItem("4D5307E6", HaloMeta()) };

        ContentDbUpdater.ApplyBatch(_dbPath, items);

        Assert.Empty(ContentDbUpdater.PreviewBatch(_dbPath, items));
    }

    [Fact]
    public void ApplyBatch_FailsAsAWhole_AndLeavesTheDatabaseUnchanged()
    {
        // "ZZZZ" is not a valid hex Title ID, so the second item throws part-way through.
        var items = new[]
        {
            new ContentDbBatchItem("4D5307E6", HaloMeta()),
            new ContentDbBatchItem("ZZZZ", HaloMeta()),
        };

        Assert.ThrowsAny<Exception>(() => { ContentDbUpdater.ApplyBatch(_dbPath, items); });

        Assert.Equal("halo 3 (my name)", Scalar<string>(_dbPath, $"SELECT TitleName FROM ContentItems WHERE TitleId = {HaloDecimal}"));
    }

    [Fact]
    public void BackupDatabase_MakesAnIdenticalCopyNextToTheOriginal()
    {
        string backupPath = ContentDbUpdater.BackupDatabase(_dbPath);
        _extraFiles.Add(backupPath);

        Assert.True(File.Exists(backupPath));
        Assert.Equal(Path.GetDirectoryName(_dbPath), Path.GetDirectoryName(backupPath));
        Assert.Equal(5, Scalar<int>(backupPath, "SELECT COUNT(*) FROM ContentItems"));
        Assert.Equal("halo 3 (my name)", Scalar<string>(backupPath, $"SELECT TitleName FROM ContentItems WHERE TitleId = {HaloDecimal}"));

        string secondBackupPath = ContentDbUpdater.BackupDatabase(_dbPath);
        _extraFiles.Add(secondBackupPath);
        Assert.NotEqual(backupPath, secondBackupPath);
        Assert.True(File.Exists(secondBackupPath));
    }

    [Fact]
    public void SingleGameAndBatchPreview_AgreeOnTheSameGame()
    {
        var meta = HaloMeta();

        var single = ContentDbUpdater.PreviewChanges(_dbPath, "4D5307E6",
            meta.TitleName, meta.Description, meta.Publisher, meta.Developer, meta.ReleaseDate);
        var batch = ContentDbUpdater.PreviewBatch(_dbPath, new[] { new ContentDbBatchItem("4D5307E6", meta) });

        Assert.Equal(single, Assert.Single(batch).Changes);
    }
}
