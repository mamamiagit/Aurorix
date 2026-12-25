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
        string? tokenQuery = null;
        string? tokenBody = null;
        using var client = new IgdbClient("client-id", "client-secret", new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "id.twitch.tv")
            {
                tokenQuery = request.RequestUri.Query;
                tokenBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return JsonResponse("{\"access_token\":\"test-token\",\"expires_in\":3600}");
            }

            query = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return JsonResponse("""
                [
                  {"name":"Halo 2","screenshots":[{"image_id":"halo2_a"},{"image_id":"halo2_b"}]},
                  {"name":"Halo 2 Multiplayer Map Pack","screenshots":[{"image_id":"map_pack"}]},
                  {"name":"Halo 2","screenshots":[{"image_id":"alternate_edition"}]}
                ]
                """);
        }));

        var results = await client.SearchScreenshotsAsync("halo 2", maxResults: 2);

        Assert.Equal(new[] { "halo2_a", "halo2_b" }, results.Select(result => result.ImageId));
        Assert.Equal("", tokenQuery);
        Assert.Contains("client_id=client-id", tokenBody);
        Assert.Contains("client_secret=client-secret", tokenBody);
        Assert.Contains("grant_type=client_credentials", tokenBody);
        Assert.NotNull(query);
        Assert.Contains("fields name, screenshots.image_id", query);
        Assert.Contains("where platforms = (12)", query);
        Assert.Contains("limit 2", query);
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

    [Theory]
    [InlineData(0)]
    [InlineData(501)]
    public async Task SearchScreenshotsAsync_RejectsUnsupportedResultLimits(int maxResults)
    {
        using var client = new IgdbClient("client-id", "client-secret", new StubHandler(_ =>
            throw new InvalidOperationException("No request should be sent for an invalid result limit.")));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            client.SearchScreenshotsAsync("Halo 2", maxResults));
    }

    [Fact]
    public async Task SearchScreenshotsAsync_EscapesQuotesAndRemovesControlCharacters()
    {
        string? query = null;
        using var client = new IgdbClient("client-id", "client-secret", new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "id.twitch.tv")
                return JsonResponse("{\"access_token\":\"test-token\",\"expires_in\":3600}");

            query = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return JsonResponse("[]");
        }));

        string maliciousName = "Halo 2\n\"; drop\\table";
        var results = await client.SearchScreenshotsAsync(maliciousName);

        Assert.Empty(results);
        Assert.NotNull(query);
        Assert.DoesNotContain('\n', query!);
        Assert.DoesNotContain('\r', query!);
        Assert.Contains("\\\"", query);
        Assert.Contains("\\\\", query);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };


    [Fact]
    public async Task SearchScreenshotsAsync_ReusesUnexpiredAccessToken()
    {
        int tokenRequests = 0;
        int gameRequests = 0;
        using var client = new IgdbClient("client-id", "client-secret", new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "id.twitch.tv")
            {
                tokenRequests++;
                return JsonResponse("""{"access_token":"test-token","expires_in":3600}""");
            }

            gameRequests++;
            return JsonResponse("""[{"name":"Halo 2","screenshots":[]}]""");
        }));

        await client.SearchScreenshotsAsync("Halo 2");
        await client.SearchScreenshotsAsync("Halo 2");

        Assert.Equal(1, tokenRequests);
        Assert.Equal(2, gameRequests);
    }

    [Fact]
    public async Task SearchScreenshotsAsync_ReportsTokenEndpointTimeout()
    {
        using var client = new IgdbClient(
            "client-id",
            "client-secret",
            new TimeoutHandler(),
            TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.SearchScreenshotsAsync("Halo 2"));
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
    public async Task SearchScreenshotsAsync_RejectsMalformedProviderJson()
    {
        using var client = new IgdbClient("client-id", "client-secret", new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "id.twitch.tv")
                return JsonResponse("""{"access_token":"test-token","expires_in":3600}""");

            return JsonResponse("[");
        }));

        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() =>
            client.SearchScreenshotsAsync("Halo 2"));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
