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
    public async Task Does_not_invent_an_original_xbox_banner_from_cover_or_icon_art()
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

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
