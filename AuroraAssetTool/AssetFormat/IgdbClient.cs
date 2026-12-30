using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AuroraAssetTool.AssetFormat;

public sealed record IgdbScreenshot(
    string ImageId,
    string? Url = null,
    int? Width = null,
    int? Height = null,
    string? MatchedGameName = null,
    int PlatformId = 12);

/// <summary>
/// Uses the IGDB v4 API as a credentialed fallback for screenshots. IGDB has no Xbox Title ID
/// field, so searches are constrained to the selected console platform and accepted only when
/// the returned canonical or alternative title matches an exact provider-backed name.
/// Original Xbox uses platform ID 11 and Xbox 360 uses platform ID 12.
/// </summary>
public sealed class IgdbClient : IDisposable
{
    public const int OriginalXboxPlatformId = 11;
    public const int Xbox360PlatformId = 12;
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
        _http = ProviderHttpClient.Create(
            "IGDB / Twitch",
            timeout ?? TimeSpan.FromSeconds(15),
            handler);
    }

    public bool HasCredentials => !string.IsNullOrWhiteSpace(_clientId) && !string.IsNullOrWhiteSpace(_clientSecret);

    private async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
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
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_http.Timeout);
        using var request = new HttpRequestMessage(HttpMethod.Post, TwitchTokenUrl) { Content = tokenContent };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();

        byte[] tokenJson = await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
            "Twitch OAuth",
            response.RequestMessage?.RequestUri,
            response.Content,
            HttpContentReader.MaxTokenResponseBytes,
            timeout.Token,
            "OAuth token JSON");
        using var doc = JsonDocument.Parse(tokenJson);
        _accessToken = doc.RootElement.GetProperty("access_token").GetString()
            ?? throw new InvalidOperationException("Twitch token response had no access_token.");
        int expiresInSeconds = doc.RootElement.GetProperty("expires_in").GetInt32();
        _tokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(expiresInSeconds - 60);

        return _accessToken;
    }

    private async Task<JsonDocument> QueryAsync(string endpoint, string apicalypseBody, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string token = await GetAccessTokenAsync(cancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{IgdbBaseUrl}/{endpoint}")
        {
            Content = new StringContent(apicalypseBody, Encoding.UTF8, "text/plain"),
        };
        request.Headers.Add("Client-ID", _clientId);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_http.Timeout);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        byte[] json = await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
            "IGDB / Twitch",
            response.RequestMessage?.RequestUri,
            response.Content,
            HttpContentReader.MaxJsonResponseBytes,
            timeout.Token,
            "IGDB query JSON");
        return JsonDocument.Parse(json);
    }

    /// <summary>
    /// Searches for screenshots of the Xbox 360 release of a game by name. Returns up to
    /// maxResults screenshot image IDs (use BuildImageUrl to turn one into a downloadable URL).
    /// </summary>
    public async Task<List<IgdbScreenshot>> SearchScreenshotsAsync(
        string gameName,
        int maxResults = 10,
        int platformId = Xbox360PlatformId,
        IReadOnlyCollection<string>? candidateNames = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(gameName))
            throw new ArgumentException("A game name is required.", nameof(gameName));
        if (maxResults is <= 0 or > 500)
            throw new ArgumentOutOfRangeException(nameof(maxResults), "Screenshot result limits must be between 1 and 500.");
        if (platformId is not (OriginalXboxPlatformId or Xbox360PlatformId))
            throw new ArgumentOutOfRangeException(nameof(platformId), "Only Original Xbox and Xbox 360 platforms are supported for screenshot retrieval.");

        var searchNames = new List<string>();
        void AddSearchName(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;

            string normalized = NormalizeSearchName(value);
            if (normalized.Length > 0 &&
                !searchNames.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                searchNames.Add(normalized);
        }

        AddSearchName(gameName);
        if (candidateNames is not null)
        {
            foreach (string candidate in candidateNames)
                AddSearchName(candidate);
        }

        var acceptedNames = searchNames
            .Select(NormalizeMatchName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Query each exact, provider-backed title alias independently. A search on the
        // primary title does not necessarily return an IGDB record indexed under an alias.
        foreach (string searchName in searchNames)
        {
            string escapedName = EscapeSearchName(searchName);
            string body = $"search \"{escapedName}\"; " +
                          "fields name, alternative_names.name, platforms.id, screenshots.image_id, screenshots.url, screenshots.width, screenshots.height; " +
                          $"where platforms = ({platformId}); limit {maxResults};";

            using var doc = await QueryAsync("games", body, cancellationToken);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("IGDB screenshot search returned a non-array response.");

            foreach (var game in doc.RootElement.EnumerateArray())
            {
                if (game.ValueKind != JsonValueKind.Object ||
                    !TryGetPlatformMatch(game, platformId) ||
                    !TryGetMatchingGameName(game, acceptedNames, out string? matchedName))
                    continue;

                if (!game.TryGetProperty("screenshots", out var screenshotsElement) ||
                    screenshotsElement.ValueKind != JsonValueKind.Array)
                    continue;

                var results = new List<IgdbScreenshot>();
                foreach (var screenshot in screenshotsElement.EnumerateArray())
                {
                    if (screenshot.ValueKind != JsonValueKind.Object ||
                        !screenshot.TryGetProperty("image_id", out var idElement) ||
                        idElement.ValueKind != JsonValueKind.String ||
                        idElement.GetString() is not { Length: > 0 } imageId ||
                        imageId.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('_' or '-')))
                        continue;

                    string? url = GetOptionalString(screenshot, "url");
                    int? width = GetOptionalPositiveInt(screenshot, "width");
                    int? height = GetOptionalPositiveInt(screenshot, "height");
                    results.Add(new IgdbScreenshot(imageId, url, width, height, matchedName, platformId));
                    if (results.Count >= maxResults)
                        break;
                }

                if (results.Count > 0)
                    return results;
            }
        }

        return new List<IgdbScreenshot>();
    }

    private static bool TryGetPlatformMatch(JsonElement game, int platformId)
    {
        if (!game.TryGetProperty("platforms", out var platforms) ||
            platforms.ValueKind != JsonValueKind.Array)
            return false;

        return platforms.EnumerateArray().Any(platform =>
            platform.ValueKind == JsonValueKind.Object &&
            platform.TryGetProperty("id", out var id) &&
            id.ValueKind == JsonValueKind.Number &&
            id.TryGetInt32(out int value) &&
            value == platformId);
    }

    private static bool TryGetMatchingGameName(JsonElement game, HashSet<string> acceptedNames, out string? matchedName)
    {
        matchedName = null;
        if (game.TryGetProperty("name", out var nameElement) &&
            nameElement.ValueKind == JsonValueKind.String &&
            nameElement.GetString() is { } name &&
            acceptedNames.Contains(NormalizeMatchName(name)))
        {
            matchedName = name;
            return true;
        }

        if (!game.TryGetProperty("alternative_names", out var alternatives) ||
            alternatives.ValueKind != JsonValueKind.Array)
            return false;

        foreach (var alternative in alternatives.EnumerateArray())
        {
            if (alternative.ValueKind == JsonValueKind.Object &&
                alternative.TryGetProperty("name", out var alternativeName) &&
                alternativeName.ValueKind == JsonValueKind.String &&
                alternativeName.GetString() is { } value &&
                acceptedNames.Contains(NormalizeMatchName(value)))
            {
                matchedName = value;
                return true;
            }
        }

        return false;
    }

    private static string NormalizeMatchName(string value) =>
        NormalizeSearchName(value).Normalize(NormalizationForm.FormKC);

    private static string? GetOptionalString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? GetOptionalPositiveInt(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out int result) &&
        result > 0
            ? result
            : null;

    private static string NormalizeSearchName(string value)
    {
        string withoutControls = string.Concat(value.Select(character =>
            char.IsControl(character) ? ' ' : character));
        return string.Join(' ', withoutControls.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string EscapeSearchName(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);

    /// <summary>
    /// Downloads and decodes one IGDB screenshot. Only the IGDB image CDN is accepted,
    /// redirects are followed manually within that host, and HTML/error payloads are rejected.
    /// </summary>
    public async Task<byte[]> DownloadImageAsync(
        string imageId,
        string size = "screenshot_huge",
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(imageId) ||
            imageId.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('_' or '-')))
            throw new ArgumentException("The IGDB image ID contains invalid characters.", nameof(imageId));
        if (string.IsNullOrWhiteSpace(size) ||
            size.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('_' or '-')))
            throw new ArgumentException("The IGDB image size contains invalid characters.", nameof(size));

        string url = $"https://images.igdb.com/igdb/image/upload/t_{Uri.EscapeDataString(size)}/{Uri.EscapeDataString(imageId)}.jpg";
        Uri current = new(url);
        for (int redirect = 0; redirect <= 3; redirect++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_http.Timeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Options.Set(ProviderHttpClient.ProviderNameOption, "IGDB image CDN");
            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

            if ((int)response.StatusCode is >= 300 and < 400)
            {
                if (redirect == 3 || response.Headers.Location is null)
                    throw new HttpRequestException("IGDB image CDN redirected too many times or omitted its Location header.");

                Uri next = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(current, response.Headers.Location);
                if (!string.Equals(next.Host, "images.igdb.com", StringComparison.OrdinalIgnoreCase) ||
                    !next.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                    !next.IsDefaultPort || !string.IsNullOrEmpty(next.UserInfo))
                    throw new InvalidDataException("IGDB image redirected outside its trusted image CDN.");
                current = next;
                continue;
            }

            response.EnsureSuccessStatusCode();
            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrWhiteSpace(mediaType) &&
                !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
                !mediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"IGDB image CDN returned '{mediaType}', not an image.");

            byte[] bytes = await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
                "IGDB image CDN",
                response.RequestMessage?.RequestUri ?? current,
                response.Content,
                HttpContentReader.MaxArtworkResponseBytes,
                timeout.Token,
                "screenshot image");
            await Task.Run(() =>
            {
                using var decoded = ImageIO.LoadBitmap(bytes);
                if (decoded.Width <= 0 || decoded.Height <= 0)
                    throw new InvalidDataException("The IGDB screenshot has empty dimensions.");
            }, timeout.Token);
            return bytes;
        }

        throw new HttpRequestException("IGDB image could not be downloaded.");
    }

    public void Dispose() => _http.Dispose();
}
