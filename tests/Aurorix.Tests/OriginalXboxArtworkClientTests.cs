using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Http.Headers;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class OriginalXboxArtworkClientTests
{
    private static readonly Uri FixtureBase = new("http://127.0.0.1:18081/");

    [Theory]
    [InlineData("0x4D530004", AssetType.Icon, "/icon/4D53/4D530004.png")]
    [InlineData("4d53000d", AssetType.Background, "/background/4D53/4D53000D.jpg")]
    public async Task Downloads_artwork_using_normalized_original_xbox_title_id(
        string titleId, AssetType type, string expectedPath)
    {
        byte[] png = CreatePng();
        string? requestedPath = null;
        using var client = new OriginalXboxArtworkClient(FixtureBase, new StubHandler(request =>
        {
            requestedPath = request.RequestUri!.AbsolutePath;
            return ImageResponse(png, "image/png");
        }));

        byte[]? downloaded = await client.DownloadArtworkAsync(titleId, type);

        Assert.Equal(expectedPath, requestedPath);
        Assert.NotNull(downloaded);
        using var decoded = ImageIO.LoadBitmap(downloaded!);
        Assert.Equal(3, decoded.Width);
        Assert.Equal(2, decoded.Height);
    }

    [Fact]
    public async Task Returns_null_for_missing_original_xbox_artwork()
    {
        int requests = 0;
        using var client = new OriginalXboxArtworkClient(FixtureBase, new StubHandler(_ =>
        {
            requests++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        byte[]? bytes = await client.DownloadArtworkAsync("4D530004", AssetType.Background);

        Assert.Null(bytes);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task Does_not_guess_an_original_xbox_banner_without_a_resolved_game_title()
    {
        int requests = 0;
        using var client = new OriginalXboxArtworkClient(FixtureBase, new StubHandler(_ =>
        {
            requests++;
            return ImageResponse(CreatePng(), "image/png");
        }));

        byte[]? bytes = await client.DownloadArtworkAsync("4D530004", AssetType.Banner);

        Assert.Null(bytes);
        Assert.Equal(0, requests);
    }

    [Fact]
    public async Task Rejects_http_200_html_instead_of_reporting_a_valid_image()
    {
        using var client = new OriginalXboxArtworkClient(FixtureBase, new StubHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html>not found</html>", System.Text.Encoding.UTF8, "text/html")
            }));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.DownloadArtworkAsync("4D530004", AssetType.Icon));
    }

    [Fact]
    public async Task Downloads_only_real_screenshot_entries_and_stops_after_two_missing_files()
    {
        byte[] png = CreatePng();
        var requests = new List<string>();
        using var client = new OriginalXboxArtworkClient(FixtureBase, new StubHandler(request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            requests.Add(path);
            if (path.EndsWith("/1.jpg", StringComparison.Ordinal))
                return ImageResponse(png, "image/jpeg");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        OriginalXboxScreenshotBatch batch = await client.DownloadScreenshotsAsync("4D530004", maxScreenshots: 8);

        Assert.Single(batch.Images);
        Assert.Equal(2, batch.MissingEntries);
        Assert.Equal(0, batch.InvalidImages);
        Assert.Equal(0, batch.FailedRequests);
        Assert.Equal(new[]
        {
            "/screenshot/4D53/4D530004/1.jpg",
            "/screenshot/4D53/4D530004/2.jpg",
            "/screenshot/4D53/4D530004/3.jpg"
        }, requests);
    }

    [Fact]
    public async Task Skips_corrupt_screenshot_image_but_continues_scanning_the_archive()
    {
        using var client = new OriginalXboxArtworkClient(FixtureBase, new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/1.jpg", StringComparison.Ordinal))
                return ImageResponse(new byte[] { 1, 2, 3, 4 }, "image/jpeg");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        OriginalXboxScreenshotBatch batch = await client.DownloadScreenshotsAsync("4D53000D", maxScreenshots: 6);

        Assert.Empty(batch.Images);
        Assert.Equal(2, batch.MissingEntries);
        Assert.Equal(1, batch.InvalidImages);
    }

    [Theory]
    [InlineData("../")]
    [InlineData("1234")]
    [InlineData("GGGGGGGG")]
    public async Task Rejects_invalid_title_ids_before_network_access(string titleId)
    {
        int requests = 0;
        using var client = new OriginalXboxArtworkClient(FixtureBase, new StubHandler(_ =>
        {
            requests++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.DownloadArtworkAsync(titleId, AssetType.Icon));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.DownloadScreenshotsAsync(titleId));

        Assert.Equal(0, requests);
    }


    [Fact]
    public async Task Downloads_native_original_xbox_banner_from_exact_launchbox_platform_match()
    {
        byte[] png = CreatePng();
        var imageRequests = new List<string>();
        const string searchHtml = """
            <a class="list-item link-no-underline" href="/games/details/9999-halo-anniversary">
              <div class="cardTitle"><h3>Halo: Combat Evolved Anniversary</h3><p>Microsoft Xbox 360</p></div>
            </a>
            <a class="list-item link-no-underline" href="/games/details/3778-halo-combat-evolved">
              <div class="cardTitle"><h3>Halo: Combat Evolved</h3><p>Microsoft Xbox</p></div>
            </a>
            """;
        const string imagesHtml = """
            <a href="http://127.0.0.1:18081/media/banner.png" data-title="Halo: Combat Evolved - Banner Image">
              <div class="edit-image" data-imagetypeid="6"></div><p>Banner - 760 x 140</p>
            </a>
            """;

        using var mobCatHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var launchBoxHandler = new StubHandler(request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.StartsWith("/games/results/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(searchHtml, System.Text.Encoding.UTF8, "text/html")
                };
            if (path == "/games/images/3778-halo-combat-evolved")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(imagesHtml, System.Text.Encoding.UTF8, "text/html")
                };
            if (path == "/media/banner.png")
            {
                imageRequests.Add(path);
                return ImageResponse(png, "image/png");
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new OriginalXboxArtworkClient(
            FixtureBase, mobCatHandler, launchBoxBaseUri: FixtureBase, launchBoxHandler: launchBoxHandler);

        byte[]? downloaded = await client.DownloadArtworkAsync(
            "4D530004", AssetType.Banner, "Halo: Combat Evolved",
            new[] { "Halo: Combat Evolved", "Halo" });

        Assert.NotNull(downloaded);
        Assert.Single(imageRequests);
        using var decoded = ImageIO.LoadBitmap(downloaded!);
        Assert.Equal(3, decoded.Width);
        Assert.Equal(2, decoded.Height);
    }

    [Fact]
    public async Task LaunchBox_title_lookup_cache_evicts_old_entries_at_its_capacity()
    {
        int searchRequests = 0;
        using var mobCatHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var launchBoxHandler = new StubHandler(_ =>
        {
            Interlocked.Increment(ref searchRequests);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html></html>", System.Text.Encoding.UTF8, "text/html")
            };
        });
        using var client = new OriginalXboxArtworkClient(
            FixtureBase, mobCatHandler, launchBoxBaseUri: FixtureBase, launchBoxHandler: launchBoxHandler);

        for (int index = 0; index < 129; index++)
        {
            byte[]? result = await client.DownloadArtworkAsync(
                "4D530004", AssetType.Banner, $"Cache eviction fixture {index}");
            Assert.Null(result);
        }

        byte[]? firstResult = await client.DownloadArtworkAsync(
            "4D530004", AssetType.Banner, "Cache eviction fixture 0");

        Assert.Null(firstResult);
        Assert.Equal(130, searchRequests);
    }

    [Fact]
    public async Task Does_not_match_an_original_xbox_game_to_an_xbox_360_result()
    {
        int imageRequests = 0;
        const string searchHtml = """
            <a class="list-item link-no-underline" href="/games/details/9999-halo-anniversary">
              <div class="cardTitle"><h3>Halo: Combat Evolved</h3><p>Microsoft Xbox 360</p></div>
            </a>
            """;
        using var mobCatHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var launchBoxHandler = new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.StartsWith("/games/results/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(searchHtml, System.Text.Encoding.UTF8, "text/html")
                };
            imageRequests++;
            return ImageResponse(CreatePng(), "image/png");
        });
        using var client = new OriginalXboxArtworkClient(
            FixtureBase, mobCatHandler, launchBoxBaseUri: FixtureBase, launchBoxHandler: launchBoxHandler);

        byte[]? result = await client.DownloadArtworkAsync(
            "4D530004", AssetType.Banner, "Halo: Combat Evolved");

        Assert.Null(result);
        Assert.Equal(0, imageRequests);
    }

    [Fact]
    public async Task Rejects_non_image_launchbox_banner_payloads()
    {
        const string searchHtml = """
            <a class="list-item link-no-underline" href="/games/details/3778-halo-combat-evolved">
              <div class="cardTitle"><h3>Halo: Combat Evolved</h3><p>Microsoft Xbox</p></div>
            </a>
            """;
        const string imagesHtml = """
            <a href="http://127.0.0.1:18081/media/banner.png" data-title="Halo: Combat Evolved - Banner Image">
              <div class="edit-image" data-imagetypeid="6"></div>
            </a>
            """;
        using var mobCatHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var launchBoxHandler = new StubHandler(request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.StartsWith("/games/results/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(searchHtml, System.Text.Encoding.UTF8, "text/html")
                };
            if (path == "/games/images/3778-halo-combat-evolved")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(imagesHtml, System.Text.Encoding.UTF8, "text/html")
                };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html>not an image</html>", System.Text.Encoding.UTF8, "text/html")
            };
        });
        using var client = new OriginalXboxArtworkClient(
            FixtureBase, mobCatHandler, launchBoxBaseUri: FixtureBase, launchBoxHandler: launchBoxHandler);

        await Assert.ThrowsAsync<InvalidDataException>(() => client.DownloadArtworkAsync(
            "4D530004", AssetType.Banner, "Halo: Combat Evolved"));
    }

    [Fact]
    public async Task DownloadScreenshotsAsync_HonorsCallerCancellationDuringArchiveRequest()
    {
        using var cancellation = new CancellationTokenSource();
        using var client = new OriginalXboxArtworkClient(
            FixtureBase,
            new BlockingHandler());

        Task<OriginalXboxScreenshotBatch> request = client.DownloadScreenshotsAsync(
            "4D530004", cancellationToken: cancellation.Token);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
    }

    [Fact]
    public async Task Searches_launchbox_title_aliases_concurrently_with_a_limit_of_three()
    {
        int active = 0;
        int maximumActive = 0;
        var allAliasesStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        const string emptyResults = "<html><body>No matching Original Xbox game.</body></html>";

        using var mobCatHandler = new StubHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.NotFound));
        using var launchBoxHandler = new ConcurrentLaunchBoxHandler(async (_, cancellationToken) =>
        {
            int current = Interlocked.Increment(ref active);
            int seen;
            do
            {
                seen = Volatile.Read(ref maximumActive);
                if (current <= seen)
                    break;
            }
            while (Interlocked.CompareExchange(ref maximumActive, current, seen) != seen);

            if (current >= 3)
                allAliasesStarted.TrySetResult(true);

            try
            {
                await allAliasesStarted.Task.WaitAsync(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(emptyResults, System.Text.Encoding.UTF8, "text/html")
                };
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });

        using var client = new OriginalXboxArtworkClient(
            FixtureBase,
            mobCatHandler,
            launchBoxBaseUri: FixtureBase,
            launchBoxHandler: launchBoxHandler);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        byte[]? result = await client.DownloadArtworkAsync(
            "4D530004",
            AssetType.Banner,
            "Halo",
            new[] { "Halo", "Halo: Combat Evolved", "Halo 2" },
            timeout.Token);

        Assert.Null(result);
        Assert.Equal(3, maximumActive);
        Assert.Equal(0, active);
    }

    private static byte[] CreatePng()
    {
        using var bitmap = new Bitmap(3, 2, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.Clear(Color.FromArgb(255, 60, 130, 190));
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static HttpResponseMessage ImageResponse(byte[] bytes, string contentType) =>
        new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes)
            {
                Headers = { ContentType = new MediaTypeHeaderValue(contentType) }
            }
        };

    private sealed class BlockingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The blocking handler should never return a response.");
        }
    }

    private sealed class ConcurrentLaunchBoxHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
