using System.Net;
using System.Text;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class GameTitleDatabaseTests
{
    [Fact]
    public void ImportFiles_supports_ISO2GOD_tab_and_comma_delimited_lists()
    {
        string directory = CreateTemporaryDirectory();
        string xbox360Path = Path.Combine(directory, "gamelist_xbox360.csv");
        string originalPath = Path.Combine(directory, "gamelist_xbox.csv");
        string cachePath = Path.Combine(directory, "cache");
        try
        {
            File.WriteAllText(xbox360Path,
                "title_id\tmedia_id\ttitle_name\r\n" +
                "5343080B\t1BBF41A8\tBatman: Arkham Asylum GOTY\r\n" +
                "545408A7\t\tGrand Theft Auto V\r\n");

            File.WriteAllText(originalPath,
                "title_id,xbe_md5,title_name\r\n" +
                "4541000D,053432B5CF87CF74D44ACD73E948CC8A,\"007: Agent Under Fire, Special Edition\"\r\n");

            using var database = new GameTitleDatabase(cachePath);
            GameListImportResult result = database.ImportFiles(new[] { originalPath, xbox360Path });

            Assert.Equal(2, result.Xbox360Titles);
            Assert.Equal(1, result.OriginalXboxTitles);
            Assert.Equal("Batman: Arkham Asylum GOTY", database.LookupTitleName("5343080B"));
            Assert.Equal("Grand Theft Auto V", database.LookupTitleName("545408A7"));
            Assert.Equal("007: Agent Under Fire, Special Edition", database.LookupTitleName("4541000D"));
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Fact]
    public void Invalid_import_does_not_replace_an_existing_offline_list()
    {
        string directory = CreateTemporaryDirectory();
        string cachePath = Path.Combine(directory, "cache");
        string validPath = Path.Combine(directory, "valid.csv");
        string invalidPath = Path.Combine(directory, "invalid.csv");
        try
        {
            File.WriteAllText(validPath,
                "title_id\tmedia_id\ttitle_name\r\n5343080B\t1BBF41A8\tBatman Arkham Asylum\r\n");
            File.WriteAllText(invalidPath,
                "title_id,title_name\r\n5343080B,Broken list\r\n");

            using var database = new GameTitleDatabase(cachePath);
            database.ImportFiles(new[] { validPath });

            Assert.Throws<InvalidDataException>(() => database.ImportFiles(new[] { invalidPath }));
            Assert.Equal("Batman Arkham Asylum", database.LookupTitleName("5343080B"));
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task Refresh_downloads_valid_lists_and_the_next_instance_uses_them_offline()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string xbox360Csv = CreateList(isXbox360: true, "Xbox 360 Game ");
            string originalCsv = CreateList(isXbox360: false, "Original Xbox Game ");

            using var http = new HttpClient(new FixtureHandler(request =>
            {
                string path = request.RequestUri!.AbsolutePath;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        path.EndsWith("gamelist_xbox360.csv", StringComparison.Ordinal)
                            ? xbox360Csv
                            : originalCsv,
                        Encoding.UTF8,
                        "text/csv")
                };
            }));

            GameListRefreshResult refreshed;
            using (var database = new GameTitleDatabase(directory, http))
            {
                refreshed = await database.RefreshAsync();
                Assert.True(refreshed.Updated);
                Assert.Empty(refreshed.Failures);
                Assert.Equal(100, refreshed.Xbox360Titles);
                Assert.Equal(100, refreshed.OriginalXboxTitles);
            }

            using var offlineDatabase = new GameTitleDatabase(directory);
            Assert.Equal("Xbox 360 Game 00000000", offlineDatabase.LookupTitleName("00000000"));
            Assert.Equal("Original Xbox Game 00000000", offlineDatabase.LookupTitleName("00000000") is null
                ? null
                : offlineDatabase.LookupTitleName("00000000"));
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Fact]
    public void Xbox_360_title_name_wins_when_a_Title_ID_is_present_in_both_lists()
    {
        string directory = CreateTemporaryDirectory();
        string xbox360Path = Path.Combine(directory, "xbox360.csv");
        string originalPath = Path.Combine(directory, "original.csv");
        try
        {
            File.WriteAllText(xbox360Path,
                "title_id\tmedia_id\ttitle_name\r\n5343080B\t1BBF41A8\tXbox 360 Name\r\n");
            File.WriteAllText(originalPath,
                "title_id\txbe_md5\ttitle_name\r\n5343080B\t053432B5CF87CF74D44ACD73E948CC8A\tOriginal Xbox Name\r\n");

            using var database = new GameTitleDatabase(Path.Combine(directory, "cache"));
            database.ImportFiles(new[] { xbox360Path, originalPath });

            Assert.Equal("Xbox 360 Name", database.LookupTitleName("5343080B"));
            Assert.Equal("Xbox 360 Name", database.LookupTitleName("0x5343080b"));
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    private static string CreateList(bool isXbox360, string prefix)
    {
        var builder = new StringBuilder();
        builder.AppendLine(isXbox360
            ? "title_id\tmedia_id\ttitle_name"
            : "title_id\txbe_md5\ttitle_name");

        for (int index = 0; index < 100; index++)
        {
            string titleId = index.ToString("X8");
            if (isXbox360)
                builder.Append(titleId).Append('\t').Append("1BBF41A8").Append('\t');
            else
                builder.Append(titleId).Append('\t').Append("053432B5CF87CF74D44ACD73E948CC8A").Append('\t');

            builder.Append(prefix).Append(titleId).AppendLine();
        }

        return builder.ToString();
    }

    private static string CreateTemporaryDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "AurorixGameTitleDatabaseTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class FixtureHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
