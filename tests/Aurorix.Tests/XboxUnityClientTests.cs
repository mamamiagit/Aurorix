using System.Net;
using System.Net.Http.Headers;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class XboxUnityClientTests
{
    [Fact]
    public async Task GetCoversAsync_LimitsLargeProviderResponsesToOneHundredResults()
    {
        using var client = new XboxUnityClient(new Uri("https://fixture.test/"), new ManyCoversHandler());

        var covers = await client.GetCoversAsync("4D5307E6");

        Assert.Equal(100, covers.Count);
        Assert.Equal("1", covers[0].CoverId);
        Assert.Equal("100", covers[^1].CoverId);
    }

    [Fact]
    public async Task GetCoversAsync_AcceptsStringAndNumericCoverIdsAndSkipsInvalidIds()
    {
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new StaticResponseHandler("""{"Covers":[{"CoverID":"5777"},{"CoverID":5778},{"CoverID":"bad-id"}]}"""));

        var covers = await client.GetCoversAsync("4D5307E6");

        Assert.Equal(new[] { "5777", "5778" }, covers.Select(cover => cover.CoverId));
    }

    [Fact]
    public async Task DefaultProductionEndpointUsesHttps()
    {
        var handler = new RecordingHandler();
        using var client = new XboxUnityClient(handler: handler);

        var covers = await client.GetCoversAsync("4D5307E6");

        Assert.Empty(covers);
        Assert.NotNull(handler.RequestUri);
        Assert.Equal(Uri.UriSchemeHttps, handler.RequestUri!.Scheme);
        Assert.Equal("xboxunity.net", handler.RequestUri.Host);
    }

    [Theory]
    [InlineData("../")]
    [InlineData("1234")]
    [InlineData("123456789")]
    [InlineData("GGGGGGGG")]
    public async Task InvalidTitleIdsAreRejectedBeforeNetworkRequests(string titleId)
    {
        using var client = new XboxUnityClient(handler: new RecordingHandler());

        await Assert.ThrowsAsync<ArgumentException>(() => client.GetCoversAsync(titleId));
        await Assert.ThrowsAsync<ArgumentException>(() => client.DownloadIconAsync(titleId));
        await Assert.ThrowsAsync<ArgumentException>(() => client.LookupTitleNameAsync(titleId));
    }

    [Theory]
    [InlineData("small")]
    [InlineData("medium")]
    [InlineData("large")]
    public async Task DownloadCoverAsync_UsesXboxUnityQueryParameterOrder(string size)
    {
        var handler = new RecordingHandler();
        using var client = new XboxUnityClient(new Uri("https://fixture.test/"), handler);

        Assert.Equal(new byte[] { 1, 2, 3 }, await client.DownloadCoverAsync("5777", size));
        Assert.NotNull(handler.RequestUri);
        Assert.EndsWith($"/Cover.php?size={size}&cid=5777", handler.RequestUri!.PathAndQuery);
    }

    [Fact]
    public async Task DownloadCoverAsync_FollowsRelativeRedirects()
    {
        var handler = new RelativeRedirectHandler();
        using var client = new XboxUnityClient(new Uri("https://fixture.test/Resources/Lib/"), handler);

        byte[] bytes = await client.DownloadCoverAsync("5777", "large");

        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Equal(2, handler.RequestUris.Count);
        Assert.EndsWith("/Resources/Lib/Cover.php?size=large&cid=5777", handler.RequestUris[0].PathAndQuery);
        Assert.Equal("https://fixture.test/image/cover.png", handler.RequestUris[1].AbsoluteUri);
    }


    [Fact]
    public async Task DownloadCoverAsync_RepairsXboxUnityMalformedHttpRedirectAndUpgradesToHttps()
    {
        var handler = new MalformedHttpRedirectHandler();
        using var client = new XboxUnityClient(new Uri("https://fixture.test/Resources/Lib/"), handler);

        byte[] bytes = await client.DownloadCoverAsync("5777", "large");

        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Equal(2, handler.RequestUris.Count);
        Assert.Equal("https://assets.fixture.test/image/cover.png", handler.RequestUris[1].AbsoluteUri);
    }

    [Fact]
    public async Task DownloadCoverAsync_RejectsRedirectsToUntrustedHosts()
    {
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new ExternalRedirectHandler());

        await Assert.ThrowsAsync<HttpRequestException>(() => client.DownloadCoverAsync("5777", "large"));
    }

    [Fact]
    public async Task DownloadCoverAsync_RejectsHtmlErrorPagesInsteadOfReturningThemAsImages()
    {
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new HtmlResponseHandler());

        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.DownloadCoverAsync("5777", "large"));

        Assert.Contains("text/html", error.Message);
    }

    [Theory]
    [InlineData("../info.json")]
    [InlineData("large&size=small")]
    [InlineData("medium?redirect=https://example.com")]
    [InlineData("")]
    public async Task InvalidCoverSizesAreRejectedBeforeNetworkRequests(string size)
    {
        var handler = new RecordingHandler();
        using var client = new XboxUnityClient(new Uri("https://fixture.test/"), handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.DownloadCoverAsync("5777", size));
        Assert.Equal(0, handler.RequestCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("../cover.png")]
    [InlineData("5777&size=small")]
    public async Task InvalidCoverIdsAreRejectedBeforeNetworkRequests(string coverId)
    {
        var handler = new RecordingHandler();
        using var client = new XboxUnityClient(new Uri("https://fixture.test/"), handler);

        await Assert.ThrowsAsync<ArgumentException>(() => client.DownloadCoverAsync(coverId, "large"));
        Assert.Equal(0, handler.RequestCount);
    }

    private sealed class ManyCoversHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string covers = string.Join(",", Enumerable.Range(1, 150)
                .Select(index => $"{{\"CoverID\":\"{index}\"}}"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{{\"Covers\":[{covers}]}}")
            });
        }
    }

    private sealed class RelativeRedirectHandler : HttpMessageHandler
    {
        public List<Uri> RequestUris { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri!);
            if (RequestUris.Count == 1)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("/image/cover.png", UriKind.Relative);
                return Task.FromResult(redirect);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[] { 1, 2, 3 })
            });
        }
    }


    private sealed class MalformedHttpRedirectHandler : HttpMessageHandler
    {
        public List<Uri> RequestUris { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri!);
            if (RequestUris.Count == 1)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("http:/assets.fixture.test/image/cover.png", UriKind.Relative);
                return Task.FromResult(redirect);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[] { 1, 2, 3 })
            });
        }
    }

    private sealed class ExternalRedirectHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://untrusted.example/cover.png");
            return Task.FromResult(redirect);
        }
    }

    private sealed class HtmlResponseHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var content = new StringContent("<html>not an image</html>");
            content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    [Fact]
    public async Task GetCoversAsync_ReportsProviderTimeout()
    {
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new TimeoutHandler(),
            TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.GetCoversAsync("4D5307E6"));
    }

    private sealed class TimeoutHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The timeout handler should never return a response.");
        }
    }

    [Fact]
    public async Task GetCoversAsync_RejectsMalformedProviderJson()
    {
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new StaticResponseHandler("["));

        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() =>
            client.GetCoversAsync("4D5307E6"));
    }

    private sealed class StaticResponseHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            });
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.AbsolutePath.EndsWith("/CoverInfo.php", StringComparison.Ordinal)
                    ? new StringContent("""{"Covers":[]}""")
                    : new ByteArrayContent(new byte[] { 1, 2, 3 })
            });
        }
    }
}
