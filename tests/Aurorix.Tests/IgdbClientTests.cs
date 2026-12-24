using System.Net;
using System.Text;
using AuroraAssetTool.AssetFormat;

using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class IgdbClientTests
{
    [Fact]
    public async Task SearchScreenshotsAsync_UsesOnlyOneExactXbox360GameMatch()
    {
        string? query = null;
        using var client = new IgdbClient("client-id", "client-secret", new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "id.twitch.tv")
                return JsonResponse("{\"access_token\":\"test-token\",\"expires_in\":3600}");

            query = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return JsonResponse("""
                [
                  {"name":"Halo 2","screenshots":[{"image_id":"halo2_a"},{"image_id":"halo2_b"}]},
                  {"name":"Halo 2 Multiplayer Map Pack","screenshots":[{"image_id":"map_pack"}]},
                  {"name":"Halo 2","screenshots":[{"image_id":"alternate_edition"}]}
                ]
                """);
        }));

        var results = await client.SearchScreenshotsAsync("halo 2", maxResults: 10);

        Assert.Equal(new[] { "halo2_a", "halo2_b" }, results.Select(result => result.ImageId));
        Assert.NotNull(query);
        Assert.Contains("fields name, screenshots.image_id", query);
        Assert.Contains("where platforms = (12)", query);
    }

    [Fact]
    public async Task SearchScreenshotsAsync_ReturnsNoResultsWithoutAnExactGameName()
    {
        using var client = new IgdbClient("client-id", "client-secret", new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "id.twitch.tv")
                return JsonResponse("{\"access_token\":\"test-token\",\"expires_in\":3600}");

            return JsonResponse("""
                [
                  {"name":"Halo 2 Multiplayer Map Pack","screenshots":[{"image_id":"map_pack"}]},
                  {"name":"Halo 2 Anniversary","screenshots":[{"image_id":"anniversary"}]}
                ]
                """);
        }));

        var results = await client.SearchScreenshotsAsync("Halo 2");

        Assert.Empty(results);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
