using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace AuroraAssetTool.AssetFormat;

public sealed record X360DbArtwork(
    string? Background,
    string? Banner,
    string? Boxart,
    string? Icon,
    IReadOnlyList<string>? Gallery = null);

public sealed record X360DbGameInfo(
    string TitleId,
    string? TitleFull,
    List<string>? Genre,
    string? Developer,
    string? Publisher,
    string? ReleaseDate,
    string? UserRating,
    string? DescriptionFull,
    X360DbArtwork? Artwork,
    string? TitleReduced = null);

public sealed record X360DbLookupAttempt(string Url, HttpStatusCode? StatusCode, string? Error)
{
    public bool IsFailure => Error is not null ||
        (StatusCode is { } status &&
         (int)status >= 400 &&
         status is not (HttpStatusCode.NotFound or HttpStatusCode.Gone));

    public string FailureDescription => Error ??
        (StatusCode is { } status ? "HTTP " + (int)status + " " + status : "Unknown provider error");
}

public sealed record X360DbLookupResult(
    X360DbGameInfo? GameInfo,
    IReadOnlyList<X360DbLookupAttempt> Attempts);

/// <summary>
/// Talks to x360db (github.com/xenia-manager/x360db) - a free, no-signup, community-maintained
/// recreation of the Xbox Live Marketplace metadata/artwork database for ~6,000 Xbox 360 games.
/// Data is served as static files from two locations; this client tries the GitHub Pages copy
/// first (primary, per the project's own docs) and falls back to raw.githubusercontent.com if
/// that fails - both are plain static file hosts, so failures here mean "not found" or a
/// transient network issue, not an API being down.
/// </summary>
public sealed class X360DbClient : IDisposable
{
    private const string ProductionPrimaryBase = "https://xenia-manager.github.io/x360db";
    private const string ProductionFallbackBase = "https://raw.githubusercontent.com/xenia-manager/x360db/main";
    private const string MarketplaceLegacyHost = "download.xbox.com";
    private const string MarketplaceTlsHost = "download-ssl.xbox.com";

    private readonly string _primaryBase;
    private readonly string _fallbackBase;
    private readonly HttpClient _http;

    public X360DbClient(
        Uri? primaryBaseUri = null,
        Uri? fallbackBaseUri = null,
        HttpMessageHandler? handler = null,
        TimeSpan? timeout = null)
    {
        _primaryBase = (primaryBaseUri?.ToString() ?? ProductionPrimaryBase).TrimEnd('/');
        _fallbackBase = (fallbackBaseUri?.ToString() ?? ProductionFallbackBase).TrimEnd('/');
        // Marketplace URLs come from external metadata. Disable automatic redirects so a
        // trusted Xbox CDN URL cannot redirect this desktop client to an arbitrary host.
        _http = ProviderHttpClient.Create(
            "x360db",
            timeout ?? TimeSpan.FromSeconds(15),
            handler,
            useProxy: primaryBaseUri?.IsLoopback != true);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("AuroraAssetTool/1.0");
    }

    /// <summary>Fetches detailed metadata + artwork URLs for one Title ID, or null if that
    /// title isn't in the database.</summary>
    public async Task<X360DbGameInfo?> GetGameInfoAsync(
        string titleId,
        CancellationToken cancellationToken = default)
    {
        X360DbLookupResult result = await GetGameInfoWithDiagnosticsAsync(titleId, cancellationToken);
        return result.GameInfo;
    }

    /// <summary>
    /// Fetches metadata and retains the result from each host. A missing Title ID can
    /// therefore be distinguished from a transport, HTTP, timeout, or parsing failure.
    /// </summary>
    public async Task<X360DbLookupResult> GetGameInfoWithDiagnosticsAsync(
        string titleId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        titleId = NormalizeTitleId(titleId);

        JsonLookupResult lookup = await GetJsonWithFallbackAsync(
            "titles/" + titleId + "/info.json", cancellationToken);

        using JsonDocument? doc = lookup.Document;
        if (doc is null)
            return new X360DbLookupResult(null, lookup.Attempts);

        JsonElement root = doc.RootElement;
        string? titleFull = GetNestedString(root, "title", "full");
        string? titleReduced = GetNestedString(root, "title", "reduced");

        List<string>? genre = root.TryGetProperty("genre", out var genreEl) &&
            genreEl.ValueKind == JsonValueKind.Array
                ? genreEl.EnumerateArray()
                    .Where(element => element.ValueKind == JsonValueKind.String)
                    .Select(element => element.GetString()!)
                    .Where(value => value.Length > 0)
                    .ToList()
                : null;

        string? developer = GetString(root, "developer");
        string? publisher = GetString(root, "publisher");
        string? releaseDate = GetString(root, "release_date");
        string? userRating = GetString(root, "user_rating");
        string? descriptionFull = GetNestedString(root, "description", "full");

        X360DbArtwork? artwork = null;
        if (root.TryGetProperty("artwork", out var artEl) && artEl.ValueKind == JsonValueKind.Object)
        {
            IReadOnlyList<string>? gallery = null;
            if (artEl.TryGetProperty("gallery", out var galleryElement) &&
                galleryElement.ValueKind == JsonValueKind.Array)
            {
                gallery = galleryElement.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString())
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Cast<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(20)
                    .ToArray();
            }

            artwork = new X360DbArtwork(
                GetString(artEl, "background"),
                GetString(artEl, "banner"),
                GetString(artEl, "boxart"),
                GetString(artEl, "icon"),
                gallery);
        }

        var info = new X360DbGameInfo(
            titleId, titleFull, genre, developer, publisher, releaseDate, userRating,
            descriptionFull, artwork, titleReduced);
        return new X360DbLookupResult(info, lookup.Attempts);
    }

    private static string NormalizeTitleId(string titleId)
    {
        ArgumentNullException.ThrowIfNull(titleId);
        string normalized = titleId.Trim();
        if (normalized.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[2..];

        if (normalized.Length != 8 || !normalized.All(Uri.IsHexDigit))
            throw new ArgumentException("Title ID must contain exactly eight hexadecimal characters.", nameof(titleId));

        return normalized.ToUpperInvariant();
    }

    private static bool TryGetSafeMarketplaceUri(string value, out Uri? safeUri)
    {
        safeUri = null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? parsed))
            return false;

        bool trustedHost =
            string.Equals(parsed.Host, MarketplaceLegacyHost, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(parsed.Host, MarketplaceTlsHost, StringComparison.OrdinalIgnoreCase);
        bool trustedScheme =
            parsed.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
            parsed.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        if (!trustedHost || !trustedScheme || !parsed.IsDefaultPort ||
            !string.IsNullOrEmpty(parsed.UserInfo))
            return false;

        // The legacy download.xbox.com endpoint currently fails TLS hostname validation
        // on some clients. Its HTTPS alias serves the same Marketplace image paths.
        // Normalize both provider hostnames to HTTPS on the alias. Certificate validation
        // stays enabled, and arbitrary hosts, credentials, and custom ports remain blocked.
        safeUri = new UriBuilder(parsed)
        {
            Scheme = Uri.UriSchemeHttps,
            Host = MarketplaceTlsHost,
            Port = -1,
        }.Uri;
        return true;
    }

    private static string? GetNestedString(JsonElement root, string parent, string child) =>
        root.TryGetProperty(parent, out var parentElement) &&
        parentElement.ValueKind == JsonValueKind.Object &&
        parentElement.TryGetProperty(child, out var childElement) &&
        childElement.ValueKind == JsonValueKind.String
            ? childElement.GetString()
            : null;

    private static bool IsValidMetadataDocument(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object &&
        IsObjectOrMissing(root, "title") &&
        IsObjectOrMissing(root, "description") &&
        IsObjectOrMissing(root, "artwork") &&
        IsArrayOrMissing(root, "genre");

    private static bool IsObjectOrMissing(JsonElement root, string property) =>
        !root.TryGetProperty(property, out var element) || element.ValueKind is JsonValueKind.Object or JsonValueKind.Null;

    private static bool IsArrayOrMissing(JsonElement root, string property) =>
        !root.TryGetProperty(property, out var element) || element.ValueKind is JsonValueKind.Array or JsonValueKind.Null;

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    /// <summary>
    /// Downloads artwork for a title. type is one of "background", "banner", "boxart", "icon".
    /// Tries x360db's own hosted copy first (GitHub Pages, then raw-GitHub), then falls back to
    /// the original Xbox Marketplace URL recorded in that title's info.json, if present.
    /// Returns null if none of those work (e.g. this title has no art of that type at all).
    /// </summary>
    public Task<byte[]?> DownloadArtworkAsync(
        string titleId,
        string type,
        CancellationToken cancellationToken = default) =>
        DownloadArtworkAsync(titleId, type, null, cancellationToken);

    public async Task<byte[]?> DownloadArtworkAsync(
        string titleId,
        string type,
        X360DbGameInfo? cachedGameInfo,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        titleId = NormalizeTitleId(titleId);
        if (type is not ("background" or "banner" or "boxart" or "icon"))
            throw new ArgumentException("Artwork type must be background, banner, boxart, or icon.", nameof(type));

        string ext = type is "banner" or "icon" ? "png" : "jpg";
        string path = $"titles/{titleId.ToUpperInvariant()}/artwork/{type}.{ext}";

        byte[]? bytes = await GetImageBytesWithFallbackAsync(path, cancellationToken);
        if (bytes is not null) return bytes;

        // Last resort: the original Marketplace URL x360db recorded for this title, if any.
        var info = cachedGameInfo ?? await GetGameInfoAsync(titleId, cancellationToken);
        string? marketplaceUrl = type switch
        {
            "background" => info?.Artwork?.Background,
            "banner" => info?.Artwork?.Banner,
            "boxart" => info?.Artwork?.Boxart,
            "icon" => info?.Artwork?.Icon,
            _ => null,
        };
        if (string.IsNullOrEmpty(marketplaceUrl)) return null;

        if (!TryGetSafeMarketplaceUri(marketplaceUrl, out Uri? artworkUri))
            return null;

        try
        {
            return await DownloadMarketplaceImageAsync(artworkUri!, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    /// <summary>
    /// Downloads one screenshot URL from the legacy Xbox Marketplace gallery. Only the known
    /// Marketplace host is accepted, redirects are followed manually and remain on that host,
    /// and HTTP success is not considered proof that the response is an image.
    /// </summary>
    public async Task<byte[]?> DownloadGalleryImageAsync(string imageUrl, CancellationToken cancellationToken = default)
    {
        if (!TryGetSafeMarketplaceUri(imageUrl, out Uri? safeUri))
            throw new InvalidDataException("The Xbox Marketplace gallery returned an untrusted screenshot URL.");

        return await DownloadMarketplaceImageAsync(safeUri!, cancellationToken);
    }

    private async Task<byte[]?> DownloadMarketplaceImageAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        Uri current = uri;
        for (int redirect = 0; redirect <= 3; redirect++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_http.Timeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Options.Set(ProviderHttpClient.ProviderNameOption, "Xbox Marketplace");
            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

            if ((int)response.StatusCode is >= 300 and < 400)
            {
                if (redirect == 3 || response.Headers.Location is null)
                    throw new HttpRequestException("The Xbox Marketplace image redirected too many times or omitted its Location header.");

                Uri next = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(current, response.Headers.Location);
                bool trustedRedirectHost =
                    string.Equals(next.Host, MarketplaceLegacyHost, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(next.Host, MarketplaceTlsHost, StringComparison.OrdinalIgnoreCase);
                if (!trustedRedirectHost ||
                    !next.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                    !next.IsDefaultPort || !string.IsNullOrEmpty(next.UserInfo))
                    throw new InvalidDataException("The Xbox Marketplace image redirected outside the trusted image host.");

                // Keep redirects on HTTPS and normalize the legacy hostname too.
                current = new UriBuilder(next) { Host = MarketplaceTlsHost, Port = -1 }.Uri;
                continue;
            }

            if (response.StatusCode == HttpStatusCode.NotFound ||
                response.StatusCode == HttpStatusCode.Gone)
                return null;

            response.EnsureSuccessStatusCode();
            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrWhiteSpace(mediaType) &&
                !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
                !mediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The Xbox Marketplace gallery returned '{mediaType}', not an image.");

            byte[] bytes = await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
                "Xbox Marketplace",
                response.RequestMessage?.RequestUri ?? current,
                response.Content,
                HttpContentReader.MaxArtworkResponseBytes,
                timeout.Token,
                "Marketplace artwork image");
            await Task.Run(() =>
            {
                using var decoded = ImageIO.LoadBitmap(bytes);
                if (decoded.Width <= 0 || decoded.Height <= 0)
                    throw new InvalidDataException("The Xbox Marketplace image has empty dimensions.");
            }, timeout.Token);
            return bytes;
        }

        return null;
    }

    private async Task<byte[]?> GetImageBytesWithFallbackAsync(string relativePath, CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        foreach (string baseUrl in new[] { _primaryBase, _fallbackBase })
        {
            try
            {
                string url = $"{baseUrl}/{relativePath}";
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(_http.Timeout);
                using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                    continue;

                response.EnsureSuccessStatusCode();
                string? mediaType = response.Content.Headers.ContentType?.MediaType;
                if (!string.IsNullOrWhiteSpace(mediaType) &&
                    !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
                    !mediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"x360db returned '{mediaType}' for artwork, not an image.");

                byte[] bytes = await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
                    "x360db",
                    response.RequestMessage?.RequestUri ?? new Uri(url),
                    response.Content,
                    HttpContentReader.MaxArtworkResponseBytes,
                    timeout.Token,
                    "x360db artwork image");
                await Task.Run(() =>
                {
                    using var decoded = ImageIO.LoadBitmap(bytes);
                    if (decoded.Width <= 0 || decoded.Height <= 0)
                        throw new InvalidDataException("The x360db artwork image has empty dimensions.");
                }, timeout.Token);
                return bytes;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or ArgumentException))
            {
                lastError = ex;
            }
        }

        if (lastError is not null)
            throw new HttpRequestException($"x360db could not retrieve valid artwork '{relativePath}'.", lastError);

        return null;
    }

    private sealed record JsonLookupResult(
        JsonDocument? Document,
        IReadOnlyList<X360DbLookupAttempt> Attempts);

    private const int MaxMetadataRedirects = 5;

    private async Task<JsonLookupResult> GetJsonWithFallbackAsync(
        string relativePath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var attempts = new List<X360DbLookupAttempt>();

        foreach (string baseUrl in new[] { _primaryBase, _fallbackBase }
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Uri requestUri = new Uri(baseUrl + "/" + relativePath, UriKind.Absolute);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(_http.Timeout);

                using HttpResponseMessage response =
                    await SendGetFollowingMetadataRedirectsAsync(requestUri, timeout.Token);

                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                {
                    attempts.Add(new X360DbLookupAttempt(
                        baseUrl, response.StatusCode, null));
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    string statusError = "HTTP " + (int)response.StatusCode + " " + response.ReasonPhrase;
                    attempts.Add(new X360DbLookupAttempt(
                        baseUrl, response.StatusCode, statusError.Trim()));
                    continue;
                }

                byte[] bytes = await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
                    "x360db",
                    response.RequestMessage?.RequestUri ?? new Uri(baseUrl),
                    response.Content,
                    HttpContentReader.MaxJsonResponseBytes,
                    timeout.Token,
                    "x360db game metadata JSON");

                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(bytes);
                }
                catch (JsonException ex)
                {
                    attempts.Add(new X360DbLookupAttempt(
                        baseUrl, response.StatusCode, "Invalid JSON: " + ex.Message));
                    continue;
                }

                if (IsValidMetadataDocument(document.RootElement))
                {
                    attempts.Add(new X360DbLookupAttempt(
                        baseUrl, response.StatusCode, null));
                    return new JsonLookupResult(document, attempts.ToArray());
                }

                document.Dispose();
                attempts.Add(new X360DbLookupAttempt(
                    baseUrl, response.StatusCode,
                    "The provider returned JSON with an unexpected metadata structure."));
            }
            catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException("The x360db lookup was cancelled.", ex, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
                IOException or InvalidDataException or UriFormatException)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw new OperationCanceledException("The x360db lookup was cancelled.", ex, cancellationToken);

                attempts.Add(new X360DbLookupAttempt(
                    baseUrl, null, ex.GetType().Name + ": " + ex.Message));
            }
        }

        return new JsonLookupResult(null, attempts.ToArray());
    }

    private async Task<HttpResponseMessage> SendGetFollowingMetadataRedirectsAsync(
        Uri initialUri,
        CancellationToken cancellationToken)
    {
        if (!IsAllowedMetadataUri(initialUri))
            throw new InvalidDataException(
                "The x360db request URL is not an approved HTTPS metadata provider: " + initialUri);

        Uri currentUri = initialUri;
        for (int redirectCount = 0; ; redirectCount++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            HttpResponseMessage response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (!IsMetadataRedirect(response.StatusCode))
                return response;

            if (redirectCount >= MaxMetadataRedirects || response.Headers.Location is null)
            {
                HttpStatusCode statusCode = response.StatusCode;
                response.Dispose();
                throw new InvalidDataException(
                    "The x360db provider returned HTTP " + (int)statusCode +
                    " without a usable redirect, or exceeded " + MaxMetadataRedirects + " redirects.");
            }

            Uri nextUri;
            try
            {
                nextUri = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(currentUri, response.Headers.Location);
            }
            catch (UriFormatException ex)
            {
                response.Dispose();
                throw new InvalidDataException(
                    "The x360db provider returned an invalid redirect URL.", ex);
            }

            if (!IsAllowedMetadataUri(nextUri))
            {
                response.Dispose();
                throw new InvalidDataException(
                    "The x360db provider redirected to an untrusted URL '" + nextUri +
                    "'. Metadata redirects must remain on an approved HTTPS host.");
            }

            response.Dispose();
            currentUri = nextUri;
        }
    }

    private bool IsAllowedMetadataUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || !string.IsNullOrEmpty(uri.UserInfo))
            return false;

        bool isHttps = uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        bool isLoopbackHttp = uri.IsLoopback &&
            uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        // Non-default HTTP ports are permitted only for loopback fixtures. External metadata
        // providers must use the default HTTPS port so redirects cannot reach arbitrary services.
        if (!isLoopbackHttp && !uri.IsDefaultPort)
            return false;
        if (!isHttps && !isLoopbackHttp)
            return false;

        // Production metadata is served from GitHub Pages and GitHub Raw. Configured hosts
        // remain available for isolated UI and unit-test fixtures.
        return uri.IdnHost.Equals("xenia-manager.github.io", StringComparison.OrdinalIgnoreCase) ||
            uri.IdnHost.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
            IsConfiguredProviderHost(uri.IdnHost, _primaryBase) ||
            IsConfiguredProviderHost(uri.IdnHost, _fallbackBase);
    }

    private static bool IsConfiguredProviderHost(string host, string configuredBase) =>
        Uri.TryCreate(configuredBase, UriKind.Absolute, out Uri? configuredUri) &&
        host.Equals(configuredUri.IdnHost, StringComparison.OrdinalIgnoreCase);

    private static bool IsMetadataRedirect(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
            HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private async Task<byte[]?> GetBytesWithFallbackAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        foreach (string baseUrl in new[] { _primaryBase, _fallbackBase })
        {
            try
            {
                string url = $"{baseUrl}/{relativePath}";
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(_http.Timeout);
                using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.IsSuccessStatusCode)
                    return await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
                        "Xbox Marketplace",
                        response.RequestMessage?.RequestUri ?? new Uri(url),
                        response.Content,
                        HttpContentReader.MaxArtworkResponseBytes,
                        timeout.Token,
                        "Marketplace screenshot image");
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // try the next base URL
            }
        }
        return null;
    }

    public void Dispose() => _http.Dispose();
}
