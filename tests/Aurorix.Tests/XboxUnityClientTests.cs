using System.Net;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class XboxUnityClientTests
{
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

    [Fact]
    public async Task InvalidCoverSizesAreRejectedBeforeNetworkRequests()
    {
        using var client = new XboxUnityClient(handler: new RecordingHandler());

        await Assert.ThrowsAsync<ArgumentException>(() => client.DownloadCoverAsync("cover-id", "large&tid=123"));
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"Covers\":[]}")
            });
        }
    }
}
