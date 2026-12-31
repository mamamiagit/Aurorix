using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security;
using System.Text;
using Aurorix.AssetFormat;
using Xunit;
using Microsoft.Data.Sqlite;

namespace Aurorix.Tests;

public sealed class OriginalXboxMetadataClientTests
{
    [Fact]
    public async Task FindTitleIdsByNameAsync_UsesExactNormalizedNameAndReturnsAmbiguousIds()
    {
        string cache = Path.Combine(Path.GetTempPath(), $"og-xbox-name-lookup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cache);
        string dbPath = Path.Combine(cache, "fixture.db");
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            };
            await using (var db = new SqliteConnection(builder.ToString()))
            {
                await db.OpenAsync();
                await using var command = db.CreateCommand();
                command.CommandText = """
                    CREATE TABLE TitleIDs (TitleID TEXT NOT NULL, EnglishName TEXT NOT NULL);
                    INSERT INTO TitleIDs VALUES
                        ('4D530004', 'Halo: Combat Evolved'),
                        ('54540086', 'Halo Combat Evolved'),
                        ('4D53000D', 'Fable');
                    """;
                await command.ExecuteNonQueryAsync();
            }

            byte[] databaseBytes = await File.ReadAllBytesAsync(dbPath);
            using var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(databaseBytes)
                }));
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, Path.Combine(cache, "client-cache"));

            var ambiguous = await client.FindTitleIdsByNameAsync("HALO Combat Evolved");
            Assert.Equal(new[] { "4D530004", "54540086" }, ambiguous.Select(match => match.TitleId).ToArray());

            var fable = await client.FindTitleIdsByNameAsync("Fable");
            Assert.Equal("4D53000D", Assert.Single(fable).TitleId);

            var partial = await client.FindTitleIdsByNameAsync("Halo");
            Assert.Empty(partial);
        }
        finally
        {
            if (Directory.Exists(cache))
                Directory.Delete(cache, recursive: true);
        }
    }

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
    public async Task InvalidMobCatResponse_IncludesHttpAndPayloadDiagnostics()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-invalid-response-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        try
        {
            using var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html>upstream error</html>")
                }));
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                GetCachedFileAsync(client, "MobCatsOGXboxTitleIDs-v2.db", "https://metadata.invalid/titleids.db"));

            Assert.Contains("HTTP 200 OK", error.Message);
            Assert.Contains("metadata.invalid/titleids.db", error.Message);
            Assert.Contains("text/plain", error.Message);
            Assert.Contains("File signature", error.Message);
            Assert.Equal(2, handler.RequestCount);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task MobCatWebsiteInvalidHtml_FallsBackToOfficialGitHubDatabase()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-official-fallback-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        try
        {
            byte[] databaseBytes = await CreateMobCatFixtureDatabaseAsync(cacheDirectory);
            using var handler = new StubHttpMessageHandler((request, _) =>
            {
                if (request.RequestUri!.Host == "mobcat.zip")
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("<!doctype html><html>temporary provider error</html>")
                    });
                }

                Assert.Equal("raw.githubusercontent.com", request.RequestUri.Host);
                Assert.Equal(
                    "/MobCat/MobCats-original-xbox-game-list/main/MobCatsOGXboxTitleIDs.db",
                    request.RequestUri.AbsolutePath);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(databaseBytes)
                });
            });
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            var matches = await client.FindTitleIdsByNameAsync("Fable");

            Assert.Equal("4D53000D", Assert.Single(matches).TitleId);
            Assert.Equal(3, handler.RequestCount);
            Assert.Equal("mobcat.zip", new Uri(handler.Requests[0]).Host);
            Assert.Equal("mobcat.zip", new Uri(handler.Requests[1]).Host);
            Assert.Equal("raw.githubusercontent.com", new Uri(handler.Requests[2]).Host);
            Assert.True(await ValidateSqliteCacheAsync(
                Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db")));
            Assert.False(File.Exists(Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db.download")));
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task MobCatWebsiteFailure_RefreshesExpiredCacheFromOfficialGitHubBeforeUsingStaleCache()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-stale-official-fallback-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        string cachePath = Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db");
        try
        {
            byte[] databaseBytes = await CreateMobCatFixtureDatabaseAsync(cacheDirectory);
            await File.WriteAllBytesAsync(cachePath, databaseBytes);
            File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow.AddDays(-8));

            using var handler = new StubHttpMessageHandler((request, _) =>
            {
                if (request.RequestUri!.Host == "mobcat.zip")
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("<!doctype html><html>temporary provider error</html>")
                    });
                }

                Assert.Equal("raw.githubusercontent.com", request.RequestUri.Host);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(databaseBytes)
                });
            });
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            var matches = await client.FindTitleIdsByNameAsync("Fable");

            Assert.Equal("4D53000D", Assert.Single(matches).TitleId);
            Assert.Equal(3, handler.RequestCount);
            Assert.True(File.GetLastWriteTimeUtc(cachePath) > DateTime.UtcNow.AddMinutes(-1),
                "The expired cache was returned without attempting the official GitHub refresh.");
            Assert.True(await ValidateSqliteCacheAsync(cachePath));
            Assert.False(File.Exists(cachePath + ".download"));
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task MetadataDownload_FollowsSameHostHttpsRedirect()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-safe-redirect-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        try
        {
            byte[] databaseBytes = await CreateMobCatFixtureDatabaseAsync(cacheDirectory);
            using var handler = new StubHttpMessageHandler((request, _) =>
            {
                if (request.RequestUri!.AbsolutePath == "/titleids.db")
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri("/downloads/titleids.db", UriKind.Relative);
                    return Task.FromResult(redirect);
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(databaseBytes)
                });
            });
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            string result = await GetCachedFileAsync(
                client, "MobCatsOGXboxTitleIDs-v2.db", "https://metadata.invalid/titleids.db");

            Assert.Equal(Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db"), result);
            Assert.Equal(2, handler.RequestCount);
            Assert.Equal("https://metadata.invalid/titleids.db", handler.Requests[0]);
            Assert.Equal("https://metadata.invalid/downloads/titleids.db", handler.Requests[1]);
            Assert.True(await ValidateSqliteCacheAsync(result));
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task MetadataDownload_RejectsRedirectWithoutLocationHeader()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-missing-location-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        try
        {
            using var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)));
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                GetCachedFileAsync(client, "MobCatsOGXboxTitleIDs-v2.db", "https://metadata.invalid/titleids.db"));

            Assert.Contains("without a redirect location", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, handler.RequestCount);
            Assert.False(File.Exists(Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db.download")));
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task MetadataDownload_StopsAfterMaximumRedirectCount()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-redirect-limit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        try
        {
            using var handler = new StubHttpMessageHandler((request, _) =>
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri($"/redirect-{handlerRequestNumber(request)}", UriKind.Relative);
                return Task.FromResult(redirect);
            });
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                GetCachedFileAsync(client, "MobCatsOGXboxTitleIDs-v2.db", "https://metadata.invalid/titleids.db"));

            Assert.Contains("exceeded 5 redirects", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(6, handler.RequestCount);
            Assert.False(File.Exists(Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db")));
            Assert.False(File.Exists(Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db.download")));
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }

        static int handlerRequestNumber(HttpRequestMessage request) =>
            request.RequestUri!.AbsolutePath == "/titleids.db"
                ? 1
                : int.Parse(request.RequestUri.AbsolutePath["/redirect-".Length..],
                    System.Globalization.CultureInfo.InvariantCulture) + 2;
    }

    [Theory]
    [InlineData("https://untrusted.invalid/titleids.db")]
    [InlineData("http://metadata.invalid/titleids.db")]
    public async Task MetadataDownload_RejectsCrossHostAndHttpsDowngradeRedirects(string redirectUrl)
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-unsafe-redirect-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        try
        {
            using var handler = new StubHttpMessageHandler((_, _) =>
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(redirectUrl);
                return Task.FromResult(redirect);
            });
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                GetCachedFileAsync(client, "MobCatsOGXboxTitleIDs-v2.db", "https://metadata.invalid/titleids.db"));

            Assert.Contains("untrusted URL", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, handler.RequestCount);
            Assert.False(File.Exists(Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db")));
            Assert.False(File.Exists(Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db.download")));
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task MetadataDownload_RejectsNonHttpsInitialUrlBeforeSendingRequest()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-http-url-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        try
        {
            using var handler = new StubHttpMessageHandler((_, _) =>
                throw new InvalidOperationException("An HTTP metadata URL must not be requested."));
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                GetCachedFileAsync(client, "MobCatsOGXboxTitleIDs-v2.db", "http://metadata.invalid/titleids.db"));

            Assert.Equal(0, handler.RequestCount);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    private static async Task<byte[]> CreateMobCatFixtureDatabaseAsync(string directory)
    {
        string path = Path.Combine(directory, $"mobcat-fixture-{Guid.NewGuid():N}.db");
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
            command.CommandText = """
                CREATE TABLE TitleIDs (TitleID TEXT NOT NULL, EnglishName TEXT NOT NULL);
                INSERT INTO TitleIDs VALUES ('4D53000D', 'Fable');
                """;
            await command.ExecuteNonQueryAsync();
        }

        return await File.ReadAllBytesAsync(path);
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

    [Fact]
    public async Task FreshSqliteCache_IsReusedWithoutAProviderRequest()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-fresh-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        string cachePath = Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db");
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = cachePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            };
            await using (var connection = new SqliteConnection(builder.ToString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE TitleIDs (TitleId TEXT PRIMARY KEY, Full_Name TEXT);";
                await command.ExecuteNonQueryAsync();
            }

            using var handler = new StubHttpMessageHandler((_, _) =>
                throw new InvalidOperationException("A fresh cache must not contact the provider."));
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            string result = await GetCachedFileAsync(
                client, "MobCatsOGXboxTitleIDs-v2.db", "https://metadata.invalid/titleids.db");

            Assert.Equal(cachePath, result);
            Assert.Equal(0, handler.RequestCount);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task ExpiredSqliteCache_IsUsedWhenProviderReturnsServerError()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        string cachePath = Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db");
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = cachePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            };
            await using (var connection = new SqliteConnection(builder.ToString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE TitleIDs (TitleId TEXT PRIMARY KEY, Full_Name TEXT);";
                await command.ExecuteNonQueryAsync();
            }
            File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow.AddDays(-8));

            using var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            string result = await GetCachedFileAsync(client, "MobCatsOGXboxTitleIDs-v2.db", "https://metadata.invalid/titleids.db");

            Assert.Equal(cachePath, result);
            Assert.True(await ValidateSqliteCacheAsync(result));
            Assert.Equal(2, handler.RequestCount);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task ExpiredSqliteCache_IsUsedWhenProviderTimesOut()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-timeout-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        string cachePath = Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db");
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = cachePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            };
            await using (var connection = new SqliteConnection(builder.ToString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE TitleIDs (TitleId TEXT PRIMARY KEY, Full_Name TEXT);";
                await command.ExecuteNonQueryAsync();
            }
            File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow.AddDays(-8));

            using var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromException<HttpResponseMessage>(new TaskCanceledException("Simulated HTTP timeout.")));
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            string result = await GetCachedFileAsync(client, "MobCatsOGXboxTitleIDs-v2.db", "https://metadata.invalid/titleids.db");

            Assert.Equal(cachePath, result);
            Assert.True(await ValidateSqliteCacheAsync(result));
            Assert.Equal(2, handler.RequestCount);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task DownloadBody_IsBoundedByHttpClientTimeout()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-body-timeout-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        try
        {
            using var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new NeverCompletingHttpContent()
                }));
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(100) };
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            await Assert.ThrowsAsync<TimeoutException>(() =>
                GetCachedFileAsync(client, "MobCatsOGXboxTitleIDs-v2.db", "https://metadata.invalid/titleids.db"));

            Assert.Equal(2, handler.RequestCount);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task ExpiredSqliteCache_DoesNotSwallowCallerCancellation()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-cancel-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        string cachePath = Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db");
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = cachePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            };
            await using (var connection = new SqliteConnection(builder.ToString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE TitleIDs (TitleId TEXT PRIMARY KEY, Full_Name TEXT);";
                await command.ExecuteNonQueryAsync();
            }
            File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow.AddDays(-8));

            using var cancellation = new CancellationTokenSource();
            using var handler = new StubHttpMessageHandler((_, _) =>
            {
                cancellation.Cancel();
                return Task.FromException<HttpResponseMessage>(
                    new OperationCanceledException(cancellation.Token));
            });
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                GetCachedFileAsync(client, "MobCatsOGXboxTitleIDs-v2.db",
                    "https://metadata.invalid/titleids.db", cancellation.Token));
            Assert.Equal(1, handler.RequestCount);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task WorkbookDownload_RetriesTransientServerFailure()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"og-xbox-retry-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string sourcePath = Path.Combine(directory, "source.xlsx");
        string cacheDirectory = Path.Combine(directory, "cache");
        Directory.CreateDirectory(cacheDirectory);
        try
        {
            CreateValidWorkbook(sourcePath);
            byte[] workbook = await File.ReadAllBytesAsync(sourcePath);
            int attempts = 0;
            using var handler = new StubHttpMessageHandler((_, _) =>
            {
                attempts++;
                if (attempts == 1)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(workbook)
                });
            });
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            string result = await GetCachedFileAsync(client, "XboxWorldwideGameInfo.xlsx",
                "https://metadata.invalid/workbook.xlsx");

            Assert.True(ValidateSynopsisWorkbook(result));
            Assert.Equal(2, handler.RequestCount);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }


    [Fact]
    public async Task WorkbookDownload_HonorsRetryAfterHeader()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"og-xbox-retry-after-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string sourcePath = Path.Combine(directory, "source.xlsx");
        string cacheDirectory = Path.Combine(directory, "cache");
        Directory.CreateDirectory(cacheDirectory);
        try
        {
            CreateValidWorkbook(sourcePath);
            byte[] workbook = await File.ReadAllBytesAsync(sourcePath);
            int attempts = 0;
            using var handler = new StubHttpMessageHandler((_, _) =>
            {
                attempts++;
                if (attempts == 1)
                {
                    var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                    response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                    return Task.FromResult(response);
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(workbook)
                });
            });
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            string result = await GetCachedFileAsync(client, "XboxWorldwideGameInfo.xlsx",
                "https://metadata.invalid/workbook.xlsx");

            Assert.True(ValidateSynopsisWorkbook(result));
            Assert.Equal(2, handler.RequestCount);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task WorkbookDownload_DoesNotRetryPermanentClientError()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-no-retry-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        try
        {
            using var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
                GetCachedFileAsync(client, "XboxWorldwideGameInfo.xlsx",
                    "https://metadata.invalid/missing.xlsx"));

            Assert.Contains("metadata.invalid", exception.Message, StringComparison.Ordinal);
            Assert.Contains("XboxWorldwideGameInfo.xlsx", exception.Message, StringComparison.Ordinal);
            Assert.Equal(1, handler.RequestCount);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task ExpiredSqliteCache_IsNotReplacedByInvalidDownload()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        string cachePath = Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db");
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = cachePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            };
            await using (var connection = new SqliteConnection(builder.ToString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE TitleIDs (TitleId TEXT PRIMARY KEY, Full_Name TEXT);";
                await command.ExecuteNonQueryAsync();
            }

            byte[] original = await File.ReadAllBytesAsync(cachePath);
            File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow.AddDays(-8));

            using var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html>upstream error</html>")
                }));
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            string result = await GetCachedFileAsync(
                client, "MobCatsOGXboxTitleIDs-v2.db", "https://metadata.invalid/titleids.db");

            Assert.Equal(cachePath, result);
            Assert.Equal(original, await File.ReadAllBytesAsync(cachePath));
            Assert.True(await ValidateSqliteCacheAsync(result));
            Assert.Equal(2, handler.RequestCount);
            Assert.False(File.Exists(cachePath + ".download"));
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task FreshWorkbookCache_IsReusedWithoutAProviderRequest()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-fresh-workbook-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        string cachePath = Path.Combine(cacheDirectory, "XboxWorldwideGameInfo.xlsx");
        try
        {
            CreateValidWorkbook(cachePath);

            using var handler = new StubHttpMessageHandler((_, _) =>
                throw new InvalidOperationException("A fresh cache must not contact the provider."));
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            string result = await GetCachedFileAsync(
                client, "XboxWorldwideGameInfo.xlsx", "https://metadata.invalid/workbook.xlsx");

            Assert.Equal(cachePath, result);
            Assert.Equal(0, handler.RequestCount);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task ExpiredWorkbookCache_IsUsedWhenProviderReturnsServerError()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        string cachePath = Path.Combine(cacheDirectory, "XboxWorldwideGameInfo.xlsx");
        try
        {
            CreateValidWorkbook(cachePath);
            File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow.AddDays(-8));

            using var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            string result = await GetCachedFileAsync(client, "XboxWorldwideGameInfo.xlsx", "https://metadata.invalid/workbook.xlsx");

            Assert.Equal(cachePath, result);
            Assert.True(ValidateSynopsisWorkbook(result));
            Assert.Equal(2, handler.RequestCount);
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task ExpiredWorkbookCache_IsNotReplacedByInvalidDownload()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        string cachePath = Path.Combine(cacheDirectory, "XboxWorldwideGameInfo.xlsx");
        try
        {
            CreateValidWorkbook(cachePath);
            byte[] original = await File.ReadAllBytesAsync(cachePath);
            File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow.AddDays(-8));

            using var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html>upstream error</html>")
                }));
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            string result = await GetCachedFileAsync(client, "XboxWorldwideGameInfo.xlsx", "https://metadata.invalid/workbook.xlsx");

            Assert.Equal(cachePath, result);
            Assert.Equal(original, await File.ReadAllBytesAsync(cachePath));
            Assert.Equal(2, handler.RequestCount);
            Assert.False(File.Exists(cachePath + ".download"));
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task MetadataDownload_RejectsDeclaredResponseLargerThanLimit()
    {
        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"og-xbox-oversized-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDirectory);
        try
        {
            using var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new OversizedHttpContent(HttpContentReader.MaxOriginalXboxMetadataBytes + 1)
                }));
            using var http = new HttpClient(handler);
            using var client = new OriginalXboxMetadataClient(http, cacheDirectory);

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                GetCachedFileAsync(client, "MobCatsOGXboxTitleIDs-v2.db",
                    "https://metadata.invalid/titleids.db"));

            Assert.Equal(1, handler.RequestCount);
            Assert.False(File.Exists(Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db")));
            Assert.False(File.Exists(Path.Combine(cacheDirectory, "MobCatsOGXboxTitleIDs-v2.db.download")));
        }
        finally
        {
            if (Directory.Exists(cacheDirectory)) Directory.Delete(cacheDirectory, true);
        }
    }

    [Fact]
    public async Task MetadataDownload_RejectsOversizedStreamingBodyWithoutContentLength()
    {
        using var source = new GeneratedByteStream(17);
        using var content = new StreamContent(source);
        using var destination = new MemoryStream();
        Assert.Null(content.Headers.ContentLength);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpContentReader.CopyLimitedAsync(content, destination, 16));

        Assert.True(destination.Length <= 16);
    }

    private sealed class OversizedHttpContent(long contentLength) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new InvalidOperationException("The body must not be read when Content-Length exceeds the limit.");

        protected override bool TryComputeLength(out long length)
        {
            length = contentLength;
            return true;
        }
    }

    private sealed class GeneratedByteStream : Stream
    {
        private readonly long _length;
        private long _remaining;

        public GeneratedByteStream(long length)
        {
            _length = length;
            _remaining = length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _length - _remaining; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = (int)Math.Min(count, _remaining);
            Array.Clear(buffer, offset, read);
            _remaining -= read;
            return read;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = (int)Math.Min(buffer.Length, _remaining);
            buffer.Span[..read].Clear();
            _remaining -= read;
            return ValueTask.FromResult(read);
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static Task<string> GetCachedFileAsync(OriginalXboxMetadataClient client, string fileName, string url,
        CancellationToken? cancellationToken = null)
    {
        var method = typeof(OriginalXboxMetadataClient).GetMethod(
            "GetCachedFileAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);
        return (Task<string>)method!.Invoke(client,
            new object[] { fileName, url, cancellationToken ?? CancellationToken.None })!;
    }

    private static void CreateValidWorkbookWithSynopsis(string path, string synopsis)
    {
        using var archive = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
        AddTextEntry(archive, "[Content_Types].xml",
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"xml\" ContentType=\"application/xml\"/></Types>",
            CompressionLevel.NoCompression);
        AddTextEntry(archive, "xl/workbook.xml",
            "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Sheet1\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
            CompressionLevel.NoCompression);
        AddTextEntry(archive, "xl/_rels/workbook.xml.rels",
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>",
            CompressionLevel.NoCompression);
        AddWorksheet(archive, "xl/worksheets/sheet1.xml", new[]
        {
            new[] { "Game Name", "Synopsis" },
            new[] { "Example Game", synopsis }
        }, CompressionLevel.NoCompression);
    }
    private static void CreateValidWorkbook(string path, string worksheetTarget = "worksheets/sheet1.xml")
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        AddTextEntry(archive, "[Content_Types].xml",
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"xml\" ContentType=\"application/xml\"/></Types>");
        AddTextEntry(archive, "xl/workbook.xml",
            "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Sheet1\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
        AddTextEntry(archive, "xl/_rels/workbook.xml.rels",
            $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"{worksheetTarget}\"/></Relationships>");
        AddWorksheet(archive, "xl/worksheets/sheet1.xml", new[]
        {
            new[] { "Game Name", "Synopsis" },
            new[] { "Example Game", "Example synopsis" }
        });
    }

    private sealed class NeverCompletingHttpContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.Delay(Timeout.InfiniteTimeSpan);

        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context,
            CancellationToken cancellationToken) =>
            Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responseFactory) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        public List<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            Requests.Add(request.RequestUri?.ToString() ?? "");
            return responseFactory(request, cancellationToken);
        }
    }

    [Fact]
    public void SynopsisLookup_ReusesParsedIndexWhenContentIsUnchanged()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"og-xbox-index-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "synopsis.xlsx");
        string replacementPath = Path.Combine(directory, "replacement.xlsx");
        try
        {
            CreateValidWorkbook(path);
            using var client = new OriginalXboxMetadataClient(new HttpClient(), directory);

            InvokeCachedSynopsisLookup(client, path, "Example Game");
            var indexField = typeof(OriginalXboxMetadataClient).GetField(
                "_synopsisIndex", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(indexField);
            object firstIndex = indexField!.GetValue(client)!;

            InvokeCachedSynopsisLookup(client, path, "Example Game");
            object reusedIndex = indexField.GetValue(client)!;
            Assert.Same(firstIndex, reusedIndex);

            // Preserve the exact ZIP bytes so the SHA-256 fingerprint stays unchanged.
            // Rebuilding an equivalent workbook changes ZIP entry timestamps and therefore its hash.
            File.Copy(path, replacementPath);
            File.Copy(replacementPath, path, true);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));

            InvokeCachedSynopsisLookup(client, path, "Example Game");
            object unchangedIndex = indexField.GetValue(client)!;
            Assert.Same(firstIndex, unchangedIndex);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static object InvokeCachedSynopsisLookup(OriginalXboxMetadataClient client, string path, string title)
    {
        var method = typeof(OriginalXboxMetadataClient).GetMethod(
            "FindSynopsisCached", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);
        object? result = method!.Invoke(client, new object[] { path, title });
        Assert.NotNull(result);
        return result!;
    }

    private static Task<bool> ValidateSqliteCacheAsync(string path)
    {
        var method = typeof(OriginalXboxMetadataClient).GetMethod(
            "IsValidSqliteDatabaseAsync", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return (Task<bool>)method!.Invoke(null, new object[] { path, CancellationToken.None })!;
    }

    [Fact]
    public void SynopsisCacheValidation_AcceptsValidWorkbookPackage()
    {
        string path = Path.Combine(Path.GetTempPath(), $"og-xbox-valid-{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                AddTextEntry(archive, "[Content_Types].xml",
                    "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/></Types>");
                AddTextEntry(archive, "xl/workbook.xml",
                    "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Sheet1\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
                AddTextEntry(archive, "xl/_rels/workbook.xml.rels",
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
                AddWorksheet(archive, "xl/worksheets/sheet1.xml", new[]
                {
                    new[] { "Game Name", "Synopsis" },
                    new[] { "Example Game", "Example synopsis" }
                });
            }

            Assert.True(ValidateSynopsisWorkbook(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void SynopsisCacheValidation_ReusesValidationUntilWorkbookChanges()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"og-xbox-validation-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "synopsis.xlsx");
        try
        {
            CreateValidWorkbook(path);
            using var client = new OriginalXboxMetadataClient(new HttpClient(), directory);

            Assert.True(ValidateCachedSynopsisWorkbook(client, path));

            // An exclusive file lock proves the second call uses the cached validation result
            // instead of reopening and parsing the workbook package.
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.True(ValidateCachedSynopsisWorkbook(client, path));

            File.WriteAllText(path, "not a workbook");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            Assert.False(ValidateCachedSynopsisWorkbook(client, path));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task SynopsisLookup_ConcurrentLookupsShareTheParsedIndexSafely()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"og-xbox-concurrent-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "synopsis.xlsx");
        try
        {
            CreateValidWorkbook(path);
            using var client = new OriginalXboxMetadataClient(new HttpClient(), directory);
            var lookups = Enumerable.Range(0, 24)
                .Select(_ => Task.Run(() => InvokeCachedSynopsisLookup(client, path, "Example Game")))
                .ToArray();
            object[] results = await Task.WhenAll(lookups);

            Assert.All(results, result =>
                Assert.Equal("Example synopsis", GetSynopsisDescription(result)));
            var indexField = typeof(OriginalXboxMetadataClient).GetField(
                "_synopsisIndex", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(indexField);
            Assert.NotNull(indexField!.GetValue(client));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
    [Fact]
    public async Task SynopsisCacheFingerprint_InvalidatesBothCachesForSameSizeReplacementWithPreservedTimestamp()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"og-xbox-fingerprint-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "synopsis.xlsx");
        string replacementPath = Path.Combine(directory, "replacement.xlsx");
        try
        {
            CreateValidWorkbookWithSynopsis(path, "Example synopsis");
            CreateValidWorkbookWithSynopsis(replacementPath, "Changed synopsis");
            Assert.Equal(new FileInfo(path).Length, new FileInfo(replacementPath).Length);

            using var client = new OriginalXboxMetadataClient(new HttpClient(), directory);
            Assert.True(ValidateCachedSynopsisWorkbook(client, path));
            var originalResult = InvokeCachedSynopsisLookup(client, path, "Example Game");
            Assert.Equal("Example synopsis", GetSynopsisDescription(originalResult));

            DateTime originalTimestamp = File.GetLastWriteTimeUtc(path);
            long watcherVersion = GetWorkbookWatcherVersion(client);
            File.Copy(replacementPath, path, true);
            File.SetLastWriteTimeUtc(path, originalTimestamp);
            await WaitForWorkbookWatcherAsync(client, watcherVersion);

            Assert.True(ValidateCachedSynopsisWorkbook(client, path));
            var replacementResult = InvokeCachedSynopsisLookup(client, path, "Example Game");
            Assert.Equal("Changed synopsis", GetSynopsisDescription(replacementResult));
            Assert.NotSame(originalResult, replacementResult);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static string? GetSynopsisDescription(object result) =>
        (string?)result.GetType().GetProperty("Description")!.GetValue(result);

    private static long GetWorkbookWatcherVersion(OriginalXboxMetadataClient client)
    {
        var field = typeof(OriginalXboxMetadataClient).GetField(
            "_workbookChangeVersion", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        return (long)field!.GetValue(client)!;
    }

    private static async Task WaitForWorkbookWatcherAsync(OriginalXboxMetadataClient client, long previousVersion)
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            if (GetWorkbookWatcherVersion(client) > previousVersion)
                return;
            await Task.Delay(50);
        }
        Assert.True(GetWorkbookWatcherVersion(client) > previousVersion,
            "Workbook file watcher did not invalidate the fingerprint.");
    }

    [Fact]
    public void SynopsisCacheValidation_RejectsMissingWorksheetRelationshipTarget()
    {
        string path = Path.Combine(Path.GetTempPath(), $"og-xbox-missing-sheet-{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateValidWorkbook(path, "worksheets/missing-sheet.xml");
            Assert.False(ValidateSynopsisWorkbook(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task SynopsisCacheValidation_RejectsNonWorkbookResponse()
    {
        string path = Path.Combine(Path.GetTempPath(), $"og-xbox-invalid-{Guid.NewGuid():N}.xlsx");
        try
        {
            await File.WriteAllTextAsync(path, "<html>upstream error</html>");
            Assert.False(ValidateSynopsisWorkbook(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void SynopsisCacheValidation_RejectsIncompleteOrMalformedWorkbook()
    {
        string path = Path.Combine(Path.GetTempPath(), $"og-xbox-bad-package-{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
                AddTextEntry(archive, "xl/worksheets/sheet1.xml", "<worksheet/>");
            Assert.False(ValidateSynopsisWorkbook(path));

            File.Delete(path);
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                AddTextEntry(archive, "[Content_Types].xml",
                    "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
                AddTextEntry(archive, "xl/workbook.xml",
                    "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheets><sheet name=\"Sheet1\" sheetId=\"1\"/></sheets></workbook>");
                AddTextEntry(archive, "xl/_rels/workbook.xml.rels",
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"/>");
                AddTextEntry(archive, "xl/worksheets/sheet1.xml", "<worksheet><sheetData>");
            }

            Assert.False(ValidateSynopsisWorkbook(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void SynopsisCacheValidation_RejectsOversizedDecompressedWorksheetXml()
    {
        string path = Path.Combine(Path.GetTempPath(), $"og-xbox-oversized-xml-{Guid.NewGuid():N}.xlsx");
        try
        {
            CreateValidWorkbook(path);
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                archive.GetEntry("xl/worksheets/sheet1.xml")!.Delete();
                var entry = archive.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Optimal);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
                string padding = new(' ', 1024 * 1024);
                for (int i = 0; i < 33; i++)
                    writer.Write(padding);
                writer.Write("</sheetData></worksheet>");
            }

            Assert.False(ValidateSynopsisWorkbook(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static bool ValidateSynopsisWorkbook(string path)
    {
        var method = typeof(OriginalXboxMetadataClient).GetMethod(
            "IsValidSynopsisWorkbook", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return (bool)method!.Invoke(null, new object[] { path })!;
    }

    private static bool ValidateCachedSynopsisWorkbook(OriginalXboxMetadataClient client, string path)
    {
        var method = typeof(OriginalXboxMetadataClient).GetMethod(
            "IsValidSynopsisWorkbookCached", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);
        return (bool)method!.Invoke(client, new object[] { path })!;
    }

    private static void AddTextEntry(ZipArchive archive, string path, string content,
        CompressionLevel compressionLevel = CompressionLevel.Optimal)
    {
        var entry = archive.CreateEntry(path, compressionLevel);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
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
    public void FallbackPolicy_QueriesXbox360ForRatingEvenWhenTextMetadataIsComplete()
    {
        Assert.True(MetadataFallbackPolicy.ShouldQueryXbox360Fallback(null));
        Assert.True(MetadataFallbackPolicy.ShouldQueryXbox360Fallback(
            new OriginalXboxGameInfo("12345678", "Game", "Description", null, "Developer", "2000-01-01", "Action")));
        Assert.True(MetadataFallbackPolicy.ShouldQueryXbox360Fallback(
            new OriginalXboxGameInfo("12345678", "Game", null, "Publisher", "Developer", "2000-01-01", "Action")));
        var completeInfo = new OriginalXboxGameInfo(
            "12345678", "Game", "Description", "Publisher", "Developer", "2000-01-01", "Action");
        Assert.True(MetadataFallbackPolicy.ShouldQueryXbox360Fallback(completeInfo));
        Assert.False(MetadataFallbackPolicy.ShouldQueryXbox360Fallback(completeInfo, hasRating: true));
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

    [Fact]
    public void SynopsisWorkbookValidation_RejectsArchivesWithExcessiveEntryCount()
    {
        string path = Path.Combine(Path.GetTempPath(), $"og-xbox-entry-count-{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                AddMinimalWorkbookParts(archive);
                for (int i = 0; i < 1022; i++)
                {
                    var entry = archive.CreateEntry($"custom/part-{i:D4}.xml");
                    using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                    writer.Write("<part />");
                }
            }

            Assert.False(ValidateSynopsisWorkbook(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static void AddMinimalWorkbookParts(ZipArchive archive)
    {
        AddZipEntry(archive, "[Content_Types].xml",
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\" />");
        AddZipEntry(archive, "xl/workbook.xml",
            "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Sheet1\" sheetId=\"1\" r:id=\"rId1\" /></sheets></workbook>");
        AddZipEntry(archive, "xl/_rels/workbook.xml.rels",
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\" /></Relationships>");
        AddZipEntry(archive, "xl/worksheets/sheet1.xml",
            "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData /></worksheet>");
    }

    private static void AddZipEntry(ZipArchive archive, string path, string content)
    {
        var entry = archive.CreateEntry(path);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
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

    private static void AddWorksheet(ZipArchive archive, string path, string[][] rows,
        CompressionLevel compressionLevel = CompressionLevel.Optimal)
    {
        var entry = archive.CreateEntry(path, compressionLevel);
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

    [Fact]
    public void MigrateLegacyCache_CopiesKnownOfflineMetadataFilesAndPreservesLegacyFiles()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string legacy = Path.Combine(root, "AuroraAssetTool", "MetadataCache");
        string current = Path.Combine(root, "Aurorix", "MetadataCache");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "MobCatsOGXboxTitleIDs-v2.db"), "legacy sqlite cache");
        File.WriteAllText(Path.Combine(legacy, "XboxWorldwideGameInfo.xlsx"), "legacy workbook cache");
        File.WriteAllText(Path.Combine(legacy, "unrelated.txt"), "not a supported cache file");

        try
        {
            OriginalXboxMetadataClient.MigrateLegacyCache(legacy, current);

            Assert.Equal("legacy sqlite cache", File.ReadAllText(Path.Combine(current, "MobCatsOGXboxTitleIDs-v2.db")));
            Assert.Equal("legacy workbook cache", File.ReadAllText(Path.Combine(current, "XboxWorldwideGameInfo.xlsx")));
            Assert.True(File.Exists(Path.Combine(legacy, "MobCatsOGXboxTitleIDs-v2.db")));
            Assert.True(File.Exists(Path.Combine(legacy, "XboxWorldwideGameInfo.xlsx")));
            Assert.False(File.Exists(Path.Combine(current, "unrelated.txt")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MigrateLegacyCache_DoesNotOverwriteCurrentCacheAndIgnoresMissingLegacyDirectory()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string legacy = Path.Combine(root, "AuroraAssetTool", "MetadataCache");
        string current = Path.Combine(root, "Aurorix", "MetadataCache");
        Directory.CreateDirectory(legacy);
        Directory.CreateDirectory(current);
        File.WriteAllText(Path.Combine(legacy, "MobCatsOGXboxTitleIDs-v2.db"), "legacy cache");
        File.WriteAllText(Path.Combine(current, "MobCatsOGXboxTitleIDs-v2.db"), "current cache");

        try
        {
            OriginalXboxMetadataClient.MigrateLegacyCache(legacy, current);
            OriginalXboxMetadataClient.MigrateLegacyCache(Path.Combine(root, "missing"), current);

            Assert.Equal("current cache", File.ReadAllText(Path.Combine(current, "MobCatsOGXboxTitleIDs-v2.db")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

}
