using System.Net;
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
        Assert.Equal("cover-0", covers[0].CoverId);
        Assert.Equal("cover-99", covers[^1].CoverId);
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
    public async Task DownloadCoverAsync_UsesOnlySupportedSizes(string size)
    {
        var handler = new RecordingHandler();
        using var client = new XboxUnityClient(new Uri("https://fixture.test/"), handler);

        Assert.Equal(new byte[] { 1, 2, 3 }, await client.DownloadCoverAsync("cover-id", size));
        Assert.NotNull(handler.RequestUri);
        Assert.Contains("cid=cover-id", handler.RequestUri!.Query);
        Assert.Contains($"size={size}", handler.RequestUri.Query);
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

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.DownloadCoverAsync("cover-id", size));
        Assert.Equal(0, handler.RequestCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task EmptyCoverIdsAreRejectedBeforeNetworkRequests(string coverId)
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
            string covers = string.Join(",", Enumerable.Range(0, 150)
                .Select(index => $"{{\"CoverID\":\"cover-{index}\"}}"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{{\"Covers\":[{covers}]}}")
            });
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
