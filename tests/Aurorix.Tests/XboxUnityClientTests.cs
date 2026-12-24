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
