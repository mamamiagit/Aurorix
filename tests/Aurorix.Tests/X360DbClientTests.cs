using System.Net;
using System.Text;
using System.Text.Json;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class X360DbClientTests
{
    [Fact]
    public async Task MarketplaceArtworkIsUpgradedToHttpsOnXboxCdn()
    {
        var requestedUris = new List<Uri>();
        using var handler = new StubHandler(request =>
        {
            requestedUris.Add(request.RequestUri!);
            if (request.RequestUri!.AbsolutePath.EndsWith("/artwork/boxart.jpg", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.NotFound);

            if (request.RequestUri.Host == "xenia-manager.github.io")
                return JsonResponse("""{"artwork":{"boxart":"http://download.xbox.com/content/boxart.jpg"}}""");

            if (request.RequestUri.Host == "download.xbox.com")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([1, 2, 3, 4])
                };

            return JsonResponse("""{"artwork":{}}""");
        });
        using var client = new X360DbClient(handler: handler);

        byte[]? artwork = await client.DownloadArtworkAsync("0x4d5307e6", "boxart");

        Assert.Equal(new byte[] { 1, 2, 3, 4 }, artwork);
        Uri xboxRequest = Assert.Single(requestedUris, uri => uri.Host == "download.xbox.com");
        Assert.Equal(Uri.UriSchemeHttps, xboxRequest.Scheme);
        Assert.True(xboxRequest.IsDefaultPort);
    }

    [Fact]
    public async Task MarketplaceArtworkFromUntrustedHostIsNotRequested()
    {
        var requestedUris = new List<Uri>();
        using var handler = new StubHandler(request =>
        {
            requestedUris.Add(request.RequestUri!);
            if (request.RequestUri!.AbsolutePath.EndsWith("/artwork/boxart.jpg", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.NotFound);

            if (request.RequestUri.Host == "xenia-manager.github.io")
                return JsonResponse("""{"artwork":{"boxart":"http://127.0.0.1:8080/admin"}}""");

            return JsonResponse("""{"artwork":{}}""");
        });
        using var client = new X360DbClient(handler: handler);

        byte[]? artwork = await client.DownloadArtworkAsync("4D5307E6", "boxart");

        Assert.Null(artwork);
        Assert.DoesNotContain(requestedUris, uri => uri.Host == "127.0.0.1");
    }

    [Theory]
    [InlineData("http://download.xbox.com:8080/art.jpg")]
    [InlineData("https://download.xbox.com:8443/art.jpg")]
    [InlineData("https://user@download.xbox.com/art.jpg")]
    public async Task MarketplaceArtworkRejectsCustomPortsAndUserInfo(string artworkUrl)
    {
        bool externalRequestMade = false;
        using var handler = new StubHandler(request =>
        {
            Uri uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/artwork/boxart.jpg", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.NotFound);

            if (uri.Host == "xenia-manager.github.io")
                return JsonResponse(JsonSerializer.Serialize(new { artwork = new { boxart = artworkUrl } }));

            if (uri.Host == "download.xbox.com")
            {
                externalRequestMade = true;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([1, 2, 3])
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new X360DbClient(handler: handler);

        byte[]? artwork = await client.DownloadArtworkAsync("4D5307E6", "boxart");

        Assert.Null(artwork);
        Assert.False(externalRequestMade);
    }

    [Theory]
    [InlineData("../4D5307E6")]
    [InlineData("123")]
    [InlineData("GG5307E6")]
    public async Task InvalidTitleIdsAreRejectedBeforeNetworkRequests(string titleId)
    {
        int requestCount = 0;
        using var handler = new StubHandler(_ =>
        {
            requestCount++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new X360DbClient(handler: handler);

        await Assert.ThrowsAsync<ArgumentException>(() => client.GetGameInfoAsync(titleId));

        Assert.Equal(0, requestCount);
    }

    [Fact]
    public async Task InvalidArtworkTypeIsRejectedBeforeNetworkRequests()
    {
        int requestCount = 0;
        using var handler = new StubHandler(_ =>
        {
            requestCount++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new X360DbClient(handler: handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            client.DownloadArtworkAsync("4D5307E6", "../info.json"));

        Assert.Equal(0, requestCount);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
