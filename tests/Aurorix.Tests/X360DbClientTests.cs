using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Http.Headers;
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
                if (uri.Host == "download-ssl.xbox.com")
                {
                    marketplaceRequest = uri;
                    return ImageResponse(CreatePng(), "image/png");
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));

        var bytes = await client.DownloadArtworkAsync("4D5307E6", "boxart");

        Assert.NotNull(bytes);
        using (var decoded = ImageIO.LoadBitmap(bytes!))
        {
            Assert.Equal(4, decoded.Width);
            Assert.Equal(3, decoded.Height);
        }
        Assert.NotNull(marketplaceRequest);
        Assert.Equal(Uri.UriSchemeHttps, marketplaceRequest!.Scheme);
        Assert.Equal("download-ssl.xbox.com", marketplaceRequest.Host);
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
                if (uri.Host == "download-ssl.xbox.com")
                {
                    marketplaceRequests++;
                    var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                    redirect.Headers.Location = new Uri("http://127.0.0.1:8080/internal");
                    return redirect;
                }
                throw new InvalidOperationException($"Unexpected request to {uri}");
            }));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.DownloadArtworkAsync("4D5307E6", "boxart"));
        Assert.Equal(1, marketplaceRequests);
    }


    [Fact]
    public async Task GetGameInfoAsync_ParsesGalleryAndReducedTitle()
    {
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new RecordingHandler(request =>
            {
                if (request.RequestUri!.Host == "fixture-primary.test")
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""
                            {
                              "title":{"full":"Grand Theft Auto V","reduced":"GTA V"},
                              "artwork":{"gallery":[
                                "http://download.xbox.com/content/images/a/screenlg1.jpg",
                                "",
                                "http://download.xbox.com/content/images/a/screenlg2.jpg"
                              ]}
                            }
                            """)
                    };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));

        X360DbGameInfo? info = await client.GetGameInfoAsync("545408A7");

        Assert.NotNull(info);
        Assert.Equal("Grand Theft Auto V", info!.TitleFull);
        Assert.Equal("GTA V", info.TitleReduced);
        Assert.Equal(new[]
        {
            "http://download.xbox.com/content/images/a/screenlg1.jpg",
            "http://download.xbox.com/content/images/a/screenlg2.jpg"
        }, info.Artwork!.Gallery);
    }

    [Fact]
    public async Task DownloadGalleryImageAsync_UpgradesHttpAndValidatesImage()
    {
        Uri? requestedUri = null;
        byte[] png = CreatePng();
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new RecordingHandler(request =>
            {
                requestedUri = request.RequestUri;
                return ImageResponse(png, "image/png");
            }));

        byte[]? bytes = await client.DownloadGalleryImageAsync(
            "http://download.xbox.com/content/images/66acd000-77fe-1000-9115-d802545408a7/1033/screenlg1.jpg");

        Assert.NotNull(bytes);
        Assert.Equal("download-ssl.xbox.com", requestedUri!.Host);
        Assert.Equal(Uri.UriSchemeHttps, requestedUri.Scheme);
        using var decoded = ImageIO.LoadBitmap(bytes!);
        Assert.Equal(4, decoded.Width);
    }

    [Fact]
    public async Task DownloadGalleryImageAsync_RejectsUntrustedHostsAndHtmlPayloads()
    {
        int requests = 0;
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new RecordingHandler(_ =>
            {
                requests++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html>not found</html>", System.Text.Encoding.UTF8, "text/html")
                };
            }));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.DownloadGalleryImageAsync("https://example.com/screenshot.jpg"));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.DownloadGalleryImageAsync("https://download.xbox.com/screenshot.jpg"));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task GetGameInfoWithDiagnosticsAsync_Reports_HTTP_failures_from_both_hosts()
    {
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new RecordingHandler(request =>
                new HttpResponseMessage(request.RequestUri!.Host == "fixture-primary.test"
                    ? HttpStatusCode.ServiceUnavailable
                    : HttpStatusCode.BadGateway)));

        X360DbLookupResult result = await client.GetGameInfoWithDiagnosticsAsync("5343080B");

        Assert.Null(result.GameInfo);
        Assert.Equal(2, result.Attempts.Count);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.Attempts[0].StatusCode);
        Assert.Equal(HttpStatusCode.BadGateway, result.Attempts[1].StatusCode);
        Assert.All(result.Attempts, attempt => Assert.True(attempt.IsFailure));
    }

    [Fact]
    public async Task GetGameInfoWithDiagnosticsAsync_Follows_safe_same_host_redirects()
    {
        int requests = 0;
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new RecordingHandler(request =>
            {
                requests++;
                if (request.RequestUri!.AbsolutePath.Equals("/titles/5343080B/info.json", StringComparison.Ordinal))
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
                    redirect.Headers.Location = new Uri("/metadata/info.json", UriKind.Relative);
                    return redirect;
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"title":{"full":"Redirected title"}}""")
                };
            }));

        X360DbLookupResult result = await client.GetGameInfoWithDiagnosticsAsync("5343080B");

        Assert.Equal(2, requests);
        Assert.Equal("Redirected title", result.GameInfo?.TitleFull);
        Assert.Single(result.Attempts);
        Assert.False(result.Attempts[0].IsFailure);
    }

    [Fact]
    public async Task GetGameInfoWithDiagnosticsAsync_Allows_configured_loopback_fixture_on_non_default_port()
    {
        int requests = 0;
        var fixtureUri = new Uri("http://127.0.0.1:43129/");
        using var client = new X360DbClient(
            fixtureUri,
            fixtureUri,
            new RecordingHandler(request =>
            {
                requests++;
                Assert.Equal("127.0.0.1", request.RequestUri!.Host);
                Assert.Equal(43129, request.RequestUri.Port);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"title":{"full":"Loopback fixture title"}}""")
                };
            }));

        X360DbLookupResult result = await client.GetGameInfoWithDiagnosticsAsync("5343080B");

        Assert.Equal(1, requests);
        Assert.Equal("Loopback fixture title", result.GameInfo?.TitleFull);
        Assert.Single(result.Attempts);
        Assert.False(result.Attempts[0].IsFailure);
    }

    [Fact]
    public async Task GetGameInfoWithDiagnosticsAsync_Rejects_external_non_default_port()
    {
        int requests = 0;
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test:8443/"),
            new Uri("https://fixture-fallback.test:8443/"),
            new RecordingHandler(_ =>
            {
                requests++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"title":{"full":"Should not be requested"}}""")
                };
            }));

        X360DbLookupResult result = await client.GetGameInfoWithDiagnosticsAsync("5343080B");

        Assert.Equal(0, requests);
        Assert.Null(result.GameInfo);
        Assert.Equal(2, result.Attempts.Count);
        Assert.All(result.Attempts, attempt =>
            Assert.Contains("not an approved HTTPS metadata provider", attempt.Error, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetGameInfoWithDiagnosticsAsync_Rejects_untrusted_redirect_and_uses_fallback()
    {
        int externalRequests = 0;
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new RecordingHandler(request =>
            {
                string host = request.RequestUri!.Host;
                if (host == "fixture-primary.test")
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                    redirect.Headers.Location = new Uri("https://example.com/metadata.json");
                    return redirect;
                }

                if (host == "example.com")
                {
                    externalRequests++;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"title":{"full":"Untrusted title"}}""")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"title":{"full":"Trusted fallback title"}}""")
                };
            }));

        X360DbLookupResult result = await client.GetGameInfoWithDiagnosticsAsync("5343080B");

        Assert.Equal(0, externalRequests);
        Assert.Equal("Trusted fallback title", result.GameInfo?.TitleFull);
        Assert.Contains(result.Attempts, attempt =>
            attempt.Error is not null && attempt.Error.Contains("untrusted", StringComparison.OrdinalIgnoreCase));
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

    [Fact]
    public async Task GetGameInfoAsync_HonorsCallerCancellationWithoutTryingFallback()
    {
        int requests = 0;
        using var cancellation = new CancellationTokenSource();
        using var client = new X360DbClient(
            new Uri("https://fixture-primary.test/"),
            new Uri("https://fixture-fallback.test/"),
            new BlockingHandler(() => Interlocked.Increment(ref requests)),
            TimeSpan.FromSeconds(5));

        Task<X360DbGameInfo?> request = client.GetGameInfoAsync("4D5307E6", cancellation.Token);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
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

    private static HttpResponseMessage ImageResponse(byte[] bytes, string mediaType) =>
        new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes)
            {
                Headers = { ContentType = new MediaTypeHeaderValue(mediaType) }
            }
        };

    private sealed class BlockingHandler(Action onRequest) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            onRequest();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The blocking handler should never return a response.");
        }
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
