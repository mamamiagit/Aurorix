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
        _http = new HttpClient(handler ?? (primaryBaseUri?.IsLoopback == true
            ? new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }
            : new HttpClientHandler { AllowAutoRedirect = false }))
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(15),
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("AuroraAssetTool/1.0");
    }

    /// <summary>Fetches detailed metadata + artwork URLs for one Title ID, or null if that
    /// title isn't in the database.</summary>
    public async Task<X360DbGameInfo?> GetGameInfoAsync(string titleId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        titleId = NormalizeTitleId(titleId);
        string path = $"titles/{titleId}/info.json";
        using var doc = await GetJsonWithFallbackAsync(path, cancellationToken);
        if (doc is null) return null;

        var root = doc.RootElement;

        string? titleFull = GetNestedString(root, "title", "full");
        string? titleReduced = GetNestedString(root, "title", "reduced");

        List<string>? genre = root.TryGetProperty("genre", out var genreEl) && genreEl.ValueKind == JsonValueKind.Array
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

        return new X360DbGameInfo(titleId, titleFull, genre, developer, publisher, releaseDate, userRating, descriptionFull, artwork, titleReduced);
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
    public async Task<byte[]?> DownloadArtworkAsync(string titleId, string type, CancellationToken cancellationToken = default)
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
        var info = await GetGameInfoAsync(titleId, cancellationToken);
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
            using var response = await _http.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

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

            byte[] bytes = await HttpContentReader.ReadLimitedAsync(
                response.Content, HttpContentReader.MaxArtworkResponseBytes, timeout.Token);
            using var decoded = ImageIO.LoadBitmap(bytes);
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

                byte[] bytes = await HttpContentReader.ReadLimitedAsync(
                    response.Content, HttpContentReader.MaxArtworkResponseBytes, timeout.Token);
                using var decoded = ImageIO.LoadBitmap(bytes);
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

    private async Task<JsonDocument?> GetJsonWithFallbackAsync(string relativePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (string baseUrl in new[] { _primaryBase, _fallbackBase })
        {
            try
            {
                string url = $"{baseUrl}/{relativePath}";
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(_http.Timeout);
                using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (!response.IsSuccessStatusCode)
                    continue;

                byte[] bytes = await HttpContentReader.ReadLimitedAsync(
                    response.Content, HttpContentReader.MaxJsonResponseBytes, timeout.Token);
                var document = JsonDocument.Parse(bytes);
                if (IsValidMetadataDocument(document.RootElement))
                    return document;

                document.Dispose();
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Invalid JSON, oversized content, timeouts, and transport errors all try the fallback host.
            }
        }
        return null;
    }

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
                    return await HttpContentReader.ReadLimitedAsync(
                        response.Content, HttpContentReader.MaxArtworkResponseBytes, timeout.Token);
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
