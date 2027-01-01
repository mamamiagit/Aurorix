using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using Aurorix.AssetFormat;
using Xunit;

namespace Aurorix.Tests;

public sealed class ArtworkNetworkCacheTests
{
    [Fact]
    public async Task X360DbArtworkDownload_ReusesResolvedMetadataForMarketplaceFallback()
    {
        byte[] png = CreatePng();
        var requests = new List<Uri>();
        string directory = Path.Combine(Path.GetTempPath(), "AurorixNetworkTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string logPath = Path.Combine(directory, "artwork-network.log");
        using var diagnosticScope = ArtworkNetworkDiagnostics.Begin("4D5307E6", logPath, workflow: "DownloadAllArtwork");
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new RequestDelegateHandler(request =>
            {
                Uri uri = request.RequestUri!;
                requests.Add(uri);
                if (uri.Host == "download-ssl.xbox.com")
                    return ImageResponse(png);
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));

        var cachedInfo = new X360DbGameInfo(
            "4D5307E6",
            "Halo 3",
            null,
            null,
            null,
            null,
            null,
            null,
            new X360DbArtwork(
                Background: null,
                Banner: null,
                Boxart: null,
                Icon: "https://download.xbox.com/content/images/halo3-icon.png"));

        byte[]? bytes = await client.DownloadArtworkAsync(
            "4D5307E6",
            "icon",
            cachedInfo,
            CancellationToken.None);

        Assert.NotNull(bytes);
        Assert.Equal(3, requests.Count);
        Assert.All(requests.Take(2), uri => Assert.Contains("artwork/icon.png", uri.AbsolutePath));
        Assert.DoesNotContain(requests, uri => uri.AbsolutePath.Contains("/info.json", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(requests, uri => uri.Host == "download-ssl.xbox.com");

        await diagnosticScope.Operation.CompleteAsync("provider attribution fixture completed");
        string log = await File.ReadAllTextAsync(logPath);
        Assert.Contains("\"provider\":\"x360db\"", log);
        Assert.Contains("\"provider\":\"Xbox Marketplace\"", log);

        try { Directory.Delete(directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task XboxUnityCoverDownload_ReusesBytesForRepeatedImageRequests()
    {
        int requests = 0;
        byte[] png = CreatePng();
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new RequestDelegateHandler(_ =>
            {
                requests++;
                return ImageResponse(png);
            }));

        byte[] first = await client.DownloadCoverAsync("5777", "large");
        byte[] second = await client.DownloadCoverAsync("5777", "large");

        Assert.Equal(png, first);
        Assert.Equal(png, second);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task XboxUnityCoverCache_CallerMutationDoesNotCorruptCachedImageBytes()
    {
        int requests = 0;
        byte[] png = CreatePng();
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new RequestDelegateHandler(_ =>
            {
                requests++;
                return ImageResponse(png);
            }));

        byte[] first = await client.DownloadCoverAsync("5777", "large");
        first[0] ^= 0xFF;

        byte[] second = await client.DownloadCoverAsync("5777", "large");

        Assert.Equal(png, second);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task XboxUnityIconDownload_HonorsCallerCancellation()
    {
        int requests = 0;
        var requestStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new CancellationDelegateHandler(async cancellationToken =>
            {
                Interlocked.Increment(ref requests);
                requestStarted.TrySetResult(true);
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return ImageResponse(CreatePng());
            }));
        using var cancellation = new CancellationTokenSource();

        Task<byte[]> download = client.DownloadIconAsync("4D5307E6", cancellation.Token);
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        Assert.Equal(1, requests);
    }

    private static byte[] CreatePng()
    {
        using var bitmap = new Bitmap(4, 3, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.Clear(Color.CornflowerBlue);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static HttpResponseMessage ImageResponse(byte[] bytes) =>
        new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes)
        };

    private sealed class RequestDelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class CancellationDelegateHandler(Func<CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            responder(cancellationToken);
    }
}