using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AuroraAssetTool.AssetFormat;

public sealed record IgdbScreenshot(string ImageId);

/// <summary>
/// Talks to IGDB (api.igdb.com), the video-game database owned/run by Twitch. Unlike XboxUnity
/// and x360db, this one genuinely needs credentials: a free Twitch developer account gets you a
/// Client ID + Client Secret (self-service, instant - no waiting on anyone's approval, unlike
/// some other scraper APIs). Screenshots are searched by game NAME rather than Title ID, since
/// IGDB has no concept of Xbox Title IDs - filtered to platform ID 12 (Xbox 360, verified
/// against IGDB's own platform list) so results don't leak in ports/remasters on other systems.
/// </summary>
public sealed class IgdbClient : IDisposable
{
    private const int Xbox360PlatformId = 12;
    private const string TwitchTokenUrl = "https://id.twitch.tv/oauth2/token";
    private const string IgdbBaseUrl = "https://api.igdb.com/v4";

    private readonly HttpClient _http;
    private readonly string _clientId;
    private readonly string _clientSecret;

    private string? _accessToken;
    private DateTime _tokenExpiresAtUtc = DateTime.MinValue;

    public IgdbClient(string clientId, string clientSecret, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        _clientId = clientId;
        _clientSecret = clientSecret;
        _http = handler is null
            ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = timeout ?? TimeSpan.FromSeconds(15) }
            : new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromSeconds(15) };
    }

    public bool HasCredentials => !string.IsNullOrWhiteSpace(_clientId) && !string.IsNullOrWhiteSpace(_clientSecret);

    private async Task<string> GetAccessTokenAsync()
    {
        // Tokens last ~60 days per IGDB's docs; cache in memory and only re-fetch once actually
        // expired (with a minute of slack) rather than on every call.
        if (_accessToken != null && DateTime.UtcNow < _tokenExpiresAtUtc)
            return _accessToken;

        using var tokenContent = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("client_id", _clientId),
            new KeyValuePair<string, string>("client_secret", _clientSecret),
            new KeyValuePair<string, string>("grant_type", "client_credentials"),
        });
        using var timeout = new CancellationTokenSource(_http.Timeout);
        using var request = new HttpRequestMessage(HttpMethod.Post, TwitchTokenUrl) { Content = tokenContent };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();

        byte[] tokenJson = await HttpContentReader.ReadLimitedAsync(
            response.Content, HttpContentReader.MaxTokenResponseBytes, timeout.Token);
        using var doc = JsonDocument.Parse(tokenJson);
        _accessToken = doc.RootElement.GetProperty("access_token").GetString()
            ?? throw new InvalidOperationException("Twitch token response had no access_token.");
        int expiresInSeconds = doc.RootElement.GetProperty("expires_in").GetInt32();
        _tokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(expiresInSeconds - 60);

        return _accessToken;
    }

    private async Task<JsonDocument> QueryAsync(string endpoint, string apicalypseBody)
    {
        string token = await GetAccessTokenAsync();

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{IgdbBaseUrl}/{endpoint}")
        {
            Content = new StringContent(apicalypseBody, Encoding.UTF8, "text/plain"),
        };
        request.Headers.Add("Client-ID", _clientId);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var timeout = new CancellationTokenSource(_http.Timeout);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        byte[] json = await HttpContentReader.ReadLimitedAsync(
            response.Content, HttpContentReader.MaxJsonResponseBytes, timeout.Token);
        return JsonDocument.Parse(json);
    }

    /// <summary>
    /// Searches for screenshots of the Xbox 360 release of a game by name. Returns up to
    /// maxResults screenshot image IDs (use BuildImageUrl to turn one into a downloadable URL).
    /// </summary>
    public async Task<List<IgdbScreenshot>> SearchScreenshotsAsync(string gameName, int maxResults = 10)
    {
        if (string.IsNullOrWhiteSpace(gameName))
            throw new ArgumentException("A game name is required.", nameof(gameName));
        if (maxResults is <= 0 or > 500)
            throw new ArgumentOutOfRangeException(nameof(maxResults), "Screenshot result limits must be between 1 and 500.");

        string normalizedName = NormalizeSearchName(gameName);
        if (normalizedName.Length == 0)
            throw new ArgumentException("A game name is required.", nameof(gameName));
        string escapedName = EscapeSearchName(normalizedName);
        string body = $"search \"{escapedName}\"; fields name, screenshots.image_id; " +
                       $"where platforms = ({Xbox360PlatformId}); limit {maxResults};";

        using var doc = await QueryAsync("games", body);

        // IGDB search can return similarly named games and editions. Use screenshots
        // from the first exact Xbox 360 title match only, never flatten results across games.
        foreach (var game in doc.RootElement.EnumerateArray())
        {
            if (!game.TryGetProperty("name", out var nameElement) ||
                nameElement.ValueKind != JsonValueKind.String ||
                !string.Equals(nameElement.GetString(), normalizedName, StringComparison.OrdinalIgnoreCase))
                continue;

            var results = new List<IgdbScreenshot>();
            if (!game.TryGetProperty("screenshots", out var screenshotsEl) ||
                screenshotsEl.ValueKind != JsonValueKind.Array)
                return results;

            foreach (var shot in screenshotsEl.EnumerateArray())
            {
                if (shot.TryGetProperty("image_id", out var idEl) && idEl.GetString() is { } imageId)
                    results.Add(new IgdbScreenshot(imageId));
                if (results.Count >= maxResults) break;
            }
            return results;
        }
        return new List<IgdbScreenshot>();
    }

    private static string NormalizeSearchName(string value)
    {
        string withoutControls = string.Concat(value.Select(character =>
            char.IsControl(character) ? ' ' : character));
        return string.Join(' ', withoutControls.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string EscapeSearchName(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);

    /// <summary>Downloads one screenshot image at a given IGDB size (e.g. "screenshot_huge").</summary>
    public async Task<byte[]> DownloadImageAsync(string imageId, string size = "screenshot_huge")
    {
        if (string.IsNullOrWhiteSpace(imageId) ||
            imageId.Any(ch => !char.IsLetterOrDigit(ch) && ch != '_' && ch != '-'))
            throw new ArgumentException("The IGDB image ID contains invalid characters.", nameof(imageId));
        if (string.IsNullOrWhiteSpace(size) ||
            size.Any(ch => !char.IsLetterOrDigit(ch) && ch != '_' && ch != '-'))
            throw new ArgumentException("The IGDB image size contains invalid characters.", nameof(size));

        string url = $"https://images.igdb.com/igdb/image/upload/t_{Uri.EscapeDataString(size)}/{Uri.EscapeDataString(imageId)}.jpg";
        using var timeout = new CancellationTokenSource(_http.Timeout);
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        return await HttpContentReader.ReadLimitedAsync(
            response.Content, HttpContentReader.MaxArtworkResponseBytes, timeout.Token);
    }

    public void Dispose() => _http.Dispose();
}
