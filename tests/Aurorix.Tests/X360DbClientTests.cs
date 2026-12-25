using System.Net;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class X360DbClientTests
{
    [Fact]
    public async Task MarketplaceArtworkHttpUrlIsUpgradedToHttps()
    {
        Uri? marketplaceRequest = null;
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new RecordingHandler(request =>
            {
                var uri = request.RequestUri!;
                if (uri.Host == "fixture-primary.test" && uri.AbsolutePath.EndsWith("/artwork/boxart.jpg", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                if (uri.Host == "fixture-fallback.test")
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                if (uri.Host == "fixture-primary.test" && uri.AbsolutePath.EndsWith("/info.json", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"artwork\":{\"boxart\":\"http://download.xbox.com/content/images/test/boxartlg.jpg\"}}")
                    };
                if (uri.Host == "download.xbox.com")
                {
                    marketplaceRequest = uri;
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3 }) };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));

        var bytes = await client.DownloadArtworkAsync("4D5307E6", "boxart");

        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.NotNull(marketplaceRequest);
        Assert.Equal(Uri.UriSchemeHttps, marketplaceRequest!.Scheme);
        Assert.Equal("download.xbox.com", marketplaceRequest.Host);
        Assert.True(marketplaceRequest.IsDefaultPort);
    }

    [Theory]
    [InlineData("https://example.com/art.jpg")]
    [InlineData("https://download.xbox.com:8443/art.jpg")]
    [InlineData("https://user@download.xbox.com/art.jpg")]
    [InlineData("http://download.xbox.com:8080/art.jpg")]
    public async Task MarketplaceArtworkFallbackRejectsUntrustedHostsAndPorts(string artworkUrl)
    {
        bool externalRequestMade = false;
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new RecordingHandler(request =>
            {
                var uri = request.RequestUri!;
                if (uri.Host == "fixture-primary.test" && uri.AbsolutePath.EndsWith("/info.json", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{{\"artwork\":{{\"boxart\":\"{artworkUrl}\"}}}}")
                    };
                if (uri.Host == "example.com" || uri.Host == "download.xbox.com")
                    externalRequestMade = true;
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));

        var bytes = await client.DownloadArtworkAsync("4D5307E6", "boxart");

        Assert.Null(bytes);
        Assert.False(externalRequestMade);
    }

    [Theory]
    [InlineData("../")]
    [InlineData("1234")]
    [InlineData("123456789")]
    [InlineData("GGGGGGGG")]
    public async Task InvalidTitleIdsAreRejectedBeforeNetworkRequests(string titleId)
    {
        int requestCount = 0;
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new RecordingHandler(_ =>
            {
                requestCount++;
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));

        await Assert.ThrowsAsync<ArgumentException>(() => client.GetGameInfoAsync(titleId));
        await Assert.ThrowsAsync<ArgumentException>(() => client.DownloadArtworkAsync(titleId, "boxart"));
        Assert.Equal(0, requestCount);
    }

    [Fact]
    public async Task InvalidArtworkTypesAreRejectedBeforeNetworkRequests()
    {
        int requestCount = 0;
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new RecordingHandler(_ =>
            {
                requestCount++;
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.DownloadArtworkAsync("4D5307E6", "../info.json"));
        Assert.Equal(0, requestCount);
    }

    [Fact]
    public async Task MarketplaceArtworkFallbackDoesNotFollowRedirectsToUntrustedHosts()
    {
        int marketplaceRequests = 0;
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new RecordingHandler(request =>
            {
                var uri = request.RequestUri!;
                if (uri.Host == "fixture-primary.test" && uri.AbsolutePath.EndsWith("/artwork/boxart.jpg", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                if (uri.Host == "fixture-fallback.test")
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                if (uri.Host == "fixture-primary.test" && uri.AbsolutePath.EndsWith("/info.json", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"artwork":{"boxart":"https://download.xbox.com/content/images/test/boxartlg.jpg"}}""")
                    };
                if (uri.Host == "download.xbox.com")
                {
                    marketplaceRequests++;
                    var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                    redirect.Headers.Location = new Uri("http://127.0.0.1:8080/internal");
                    return redirect;
                }
                throw new InvalidOperationException($"Unexpected request to {uri}");
            }));

        var bytes = await client.DownloadArtworkAsync("4D5307E6", "boxart");

        Assert.Null(bytes);
        Assert.Equal(1, marketplaceRequests);
    }


    [Fact]
    public async Task GetGameInfoAsync_FallsBackWhenPrimaryReturnsMalformedJson()
    {
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new RecordingHandler(request =>
            {
                if (request.RequestUri!.Host == "fixture-primary.test")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{ not valid json") };
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"title":{"full":"Fallback title"}}""")
                };
            }));

        var result = await client.GetGameInfoAsync("4D5307E6");

        Assert.NotNull(result);
        Assert.Equal("Fallback title", result!.TitleFull);
    }


    [Fact]
    public async Task GetGameInfoAsync_FallsBackWhenPrimaryMetadataHasInvalidShape()
    {
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new RecordingHandler(request =>
            {
                if (request.RequestUri!.Host == "fixture-primary.test")
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"title":"not an object"}""")
                    };

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"title":{"full":"Valid fallback"}}""")
                };
            }));

        var result = await client.GetGameInfoAsync("4D5307E6");

        Assert.NotNull(result);
        Assert.Equal("Valid fallback", result!.TitleFull);
    }

    [Fact]
    public async Task GetGameInfoAsync_FallsBackAfterPrimaryTimeout()
    {
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new PrimaryTimeoutFallbackHandler(),
            TimeSpan.FromMilliseconds(50));

        var result = await client.GetGameInfoAsync("4D5307E6");

        Assert.NotNull(result);
        Assert.Equal("Fallback after timeout", result!.TitleFull);
    }

    private sealed class PrimaryTimeoutFallbackHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Host == "fixture-primary.test")
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"title":{"full":"Fallback after timeout"}}""")
            };
        }
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
