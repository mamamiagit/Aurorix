using System.Net;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class XboxUnityClientTests
{
    [Theory]
    [InlineData("small")]
    [InlineData("medium")]
    [InlineData("large")]
    public async Task DownloadCoverAsync_UsesOnlySupportedSizes(string size)
    {
        Uri? requestedUri = null;
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new RecordingHandler(request =>
            {
                requestedUri = request.RequestUri;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(new byte[] { 1, 2, 3 })
                };
            }));

        Assert.Equal(new byte[] { 1, 2, 3 }, await client.DownloadCoverAsync("12345", size));
        Assert.NotNull(requestedUri);
        Assert.Equal(size, System.Web.HttpUtility.ParseQueryString(requestedUri!.Query)["size"]);
        Assert.Equal("12345", System.Web.HttpUtility.ParseQueryString(requestedUri.Query)["cid"]);
    }

    [Theory]
    [InlineData("../info.json")]
    [InlineData("large&size=small")]
    [InlineData("medium?redirect=https://example.com")]
    [InlineData("")]
    public async Task DownloadCoverAsync_RejectsInvalidSizeBeforeNetworkRequest(string size)
    {
        int requestCount = 0;
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new RecordingHandler(_ =>
            {
                requestCount++;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.DownloadCoverAsync("12345", size));
        Assert.Equal(0, requestCount);
    }

    [Fact]
    public async Task DownloadCoverAsync_RejectsEmptyCoverIdBeforeNetworkRequest()
    {
        int requestCount = 0;
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new RecordingHandler(_ =>
            {
                requestCount++;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }));

        await Assert.ThrowsAsync<ArgumentException>(() => client.DownloadCoverAsync(" ", "large"));
        Assert.Equal(0, requestCount);
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
