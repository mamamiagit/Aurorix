using System.IO.Compression;
using System.Reflection;
using System.Security;
using System.Text;
using AuroraAssetTool.AssetFormat;
using Xunit;
using Microsoft.Data.Sqlite;

namespace AuroraAssetTool.Tests;

public sealed class OriginalXboxMetadataClientTests
{
    [Fact]
    public async Task SqliteCacheValidation_RejectsNonDatabaseContent()
    {
        string path = Path.Combine(Path.GetTempPath(), $"og-xbox-invalid-{Guid.NewGuid():N}.db");
        try
        {
            await File.WriteAllTextAsync(path, "<html>upstream error</html>");
            Assert.False(await ValidateSqliteCacheAsync(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task SqliteCacheValidation_AcceptsHealthyDatabase()
    {
        string path = Path.Combine(Path.GetTempPath(), $"og-xbox-valid-{Guid.NewGuid():N}.db");
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            };
            await using (var connection = new SqliteConnection(builder.ToString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE Metadata (Id INTEGER PRIMARY KEY);";
                await command.ExecuteNonQueryAsync();
            }

            Assert.True(await ValidateSqliteCacheAsync(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static Task<bool> ValidateSqliteCacheAsync(string path)
    {
        var method = typeof(OriginalXboxMetadataClient).GetMethod(
            "IsValidSqliteDatabaseAsync", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return (Task<bool>)method!.Invoke(null, new object[] { path, CancellationToken.None })!;
    }

    [Fact]
    public void SynopsisLookup_CleansRegionalSuffixesAndMergesAcrossWorksheets()
    {
        string path = Path.Combine(Path.GetTempPath(), $"og-xbox-synopsis-{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                AddWorksheet(archive, "xl/worksheets/sheet1.xml", new[]
                {
                    new[] { "Game Name", "Publisher", "Synopsis", "Developer", "Release Date", "Genre" },
                    new[] { "Grand Theft Auto - Vice City (USA)", "Rockstar Games", "", "", "", "" },
                    new[] { "Scarface - The World Is Yours (USA)", "Vivendi Universal Games", "", "", "", "" },
                    new[] { "Simpsons Hit & Run", "Vivendi Universal Games", "A Springfield adventure", "Radical Entertainment", "2003-09-16", "Action" },
                });
                AddWorksheet(archive, "xl/worksheets/sheet2.xml", new[]
                {
                    new[] { "Game Name", "Publisher", "Synopsis", "Developer", "Release Date", "Genre" },
                    new[] { "Grand Theft Auto: Vice City (Europe)", "", "Vice City synopsis", "Rockstar North", "2002-10-29", "Action" },
                    new[] { "Scarface: The World Is Yours (Europe)", "", "Scarface synopsis", "Radical Entertainment", "2006-10-08", "Action" },
                });
            }

            AssertSynopsis(path, "Grand Theft Auto: Vice City",
                "Vice City synopsis", "Rockstar Games", "Rockstar North", "2002-10-29");
            AssertSynopsis(path, "Scarface: The World Is Yours",
                "Scarface synopsis", "Vivendi Universal Games", "Radical Entertainment", "2006-10-08");
            AssertSynopsis(path, "The Simpsons: Hit & Run",
                "A Springfield adventure", "Vivendi Universal Games", "Radical Entertainment", "2003-09-16");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }


    [Fact]
    public void FallbackPolicy_QueriesXbox360WhenAnyImportantFieldIsMissing()
    {
        Assert.True(MetadataFallbackPolicy.ShouldQueryXbox360Fallback(null));
        Assert.True(MetadataFallbackPolicy.ShouldQueryXbox360Fallback(
            new OriginalXboxGameInfo("12345678", "Game", "Description", null, "Developer", "2000-01-01", "Action")));
        Assert.True(MetadataFallbackPolicy.ShouldQueryXbox360Fallback(
            new OriginalXboxGameInfo("12345678", "Game", null, "Publisher", "Developer", "2000-01-01", "Action")));
        Assert.False(MetadataFallbackPolicy.ShouldQueryXbox360Fallback(
            new OriginalXboxGameInfo("12345678", "Game", "Description", "Publisher", "Developer", "2000-01-01", "Action")));
        Assert.Equal("Fallback", MetadataFallbackPolicy.FirstAvailable(" ", "Fallback"));
        Assert.Equal("Primary", MetadataFallbackPolicy.FirstAvailable("Primary", "Fallback"));
        Assert.Null(MetadataFallbackPolicy.FirstAvailable(null, null));
    }

    [Fact]
    public void LookupDiagnostics_SeparateMissingGamesFromProviderErrors()
    {
        bool[] metadataFound = { true, false, false, false, false };
        bool[] originalFailures = { true, false, true, false, false };
        bool[] x360Failures = { true, true, false, false, false };

        Assert.Equal(3, MetadataLookupDiagnostics.CountGamesWithErrors(originalFailures, x360Failures));
        Assert.Equal(2, MetadataLookupDiagnostics.CountUnresolvedGamesWithErrors(
            metadataFound, originalFailures, x360Failures));
        Assert.Equal(2, MetadataLookupDiagnostics.CountNotFoundGames(
            metadataFound, originalFailures, x360Failures));
    }

    [Fact]
    public void LookupDiagnostics_RejectMismatchedProviderLists()
    {
        Assert.Throws<ArgumentException>(() => MetadataLookupDiagnostics.CountGamesWithErrors(
            new[] { true }, Array.Empty<bool>()));
    }

    private static void AssertSynopsis(string workbookPath, string title, string description,
        string publisher, string developer, string releaseDate)
    {
        var method = typeof(OriginalXboxMetadataClient).GetMethod(
            "FindSynopsis", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        object? result = method!.Invoke(null, new object[] { workbookPath, title });
        Assert.NotNull(result);
        Type resultType = result!.GetType();

        Assert.Equal(description, resultType.GetProperty("Description")!.GetValue(result));
        Assert.Equal(publisher, resultType.GetProperty("Publisher")!.GetValue(result));
        Assert.Equal(developer, resultType.GetProperty("Developer")!.GetValue(result));
        Assert.Equal(releaseDate, resultType.GetProperty("ReleaseDate")!.GetValue(result));
    }

    private static void AddWorksheet(ZipArchive archive, string path, string[][] rows)
    {
        var entry = archive.CreateEntry(path);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        for (int rowIndex = 0; rowIndex < rows.Length; rowIndex++)
        {
            int rowNumber = rowIndex + 1;
            writer.Write($"<row r=\"{rowNumber}\">");
            for (int columnIndex = 0; columnIndex < rows[rowIndex].Length; columnIndex++)
            {
                string value = rows[rowIndex][columnIndex];
                if (string.IsNullOrEmpty(value)) continue;
                string cell = $"{ColumnName(columnIndex)}{rowNumber}";
                writer.Write($"<c r=\"{cell}\" t=\"inlineStr\"><is><t>{SecurityElement.Escape(value)}</t></is></c>");
            }
            writer.Write("</row>");
        }
        writer.Write("</sheetData></worksheet>");
    }

    private static string ColumnName(int index)
    {
        string result = "";
        for (index++; index > 0; index = (index - 1) / 26)
            result = (char)('A' + (index - 1) % 26) + result;
        return result;
    }
}
