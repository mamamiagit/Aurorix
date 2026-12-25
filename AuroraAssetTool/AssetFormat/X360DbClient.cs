using System.Net.Http;
using System.Text.Json;

namespace AuroraAssetTool.AssetFormat;

public sealed record X360DbArtwork(string? Background, string? Banner, string? Boxart, string? Icon);

public sealed record X360DbGameInfo(
    string TitleId,
    string? TitleFull,
    List<string>? Genre,
    string? Developer,
    string? Publisher,
    string? ReleaseDate,
    string? UserRating,
    string? DescriptionFull,
    X360DbArtwork? Artwork);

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
    public async Task<X360DbGameInfo?> GetGameInfoAsync(string titleId)
    {
        titleId = NormalizeTitleId(titleId);
        string path = $"titles/{titleId}/info.json";
        using var doc = await GetJsonWithFallbackAsync(path);
        if (doc is null) return null;

        var root = doc.RootElement;

        string? titleFull = GetNestedString(root, "title", "full");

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
        if (root.TryGetProperty("artwork", out var artEl))
        {
            artwork = new X360DbArtwork(
                GetString(artEl, "background"),
                GetString(artEl, "banner"),
                GetString(artEl, "boxart"),
                GetString(artEl, "icon"));
        }

        return new X360DbGameInfo(titleId, titleFull, genre, developer, publisher, releaseDate, userRating, descriptionFull, artwork);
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

        if (!string.Equals(parsed.Host, "download.xbox.com", StringComparison.OrdinalIgnoreCase))
            return false;

        if (parsed.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            // Upgrade only the ordinary HTTP endpoint. Do not silently normalize
            // metadata-supplied credentials or custom ports into a trusted request.
            if (parsed.Port != 80 || !string.IsNullOrEmpty(parsed.UserInfo))
                return false;

            var builder = new UriBuilder(parsed)
            {
                Scheme = Uri.UriSchemeHttps,
                Port = -1,
            };
            parsed = builder.Uri;
        }

        if (!parsed.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !parsed.IsDefaultPort ||
            !string.IsNullOrEmpty(parsed.UserInfo))
            return false;

        safeUri = parsed;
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
    public async Task<byte[]?> DownloadArtworkAsync(string titleId, string type)
    {
        titleId = NormalizeTitleId(titleId);
        if (type is not ("background" or "banner" or "boxart" or "icon"))
            throw new ArgumentException("Artwork type must be background, banner, boxart, or icon.", nameof(type));

        string ext = type is "banner" or "icon" ? "png" : "jpg";
        string path = $"titles/{titleId.ToUpperInvariant()}/artwork/{type}.{ext}";

        byte[]? bytes = await GetBytesWithFallbackAsync(path);
        if (bytes is not null) return bytes;

        // Last resort: the original Marketplace URL x360db recorded for this title, if any.
        var info = await GetGameInfoAsync(titleId);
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
            using var timeout = new CancellationTokenSource(_http.Timeout);
            using var response = await _http.GetAsync(artworkUri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode) return null;
            return await HttpContentReader.ReadLimitedAsync(
                response.Content, HttpContentReader.MaxArtworkResponseBytes, timeout.Token);
        }
        catch
        {
            return null;
        }
    }

    private async Task<JsonDocument?> GetJsonWithFallbackAsync(string relativePath)
    {
        foreach (string baseUrl in new[] { _primaryBase, _fallbackBase })
        {
            try
            {
                string url = $"{baseUrl}/{relativePath}";
                using var timeout = new CancellationTokenSource(_http.Timeout);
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
            catch
            {
                // Invalid JSON, oversized content, timeouts, and transport errors all try the fallback host.
            }
        }
        return null;
    }

    private async Task<byte[]?> GetBytesWithFallbackAsync(string relativePath)
    {
        foreach (string baseUrl in new[] { _primaryBase, _fallbackBase })
        {
            try
            {
                string url = $"{baseUrl}/{relativePath}";
                using var timeout = new CancellationTokenSource(_http.Timeout);
                using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.IsSuccessStatusCode)
                    return await HttpContentReader.ReadLimitedAsync(
                        response.Content, HttpContentReader.MaxArtworkResponseBytes, timeout.Token);
            }
            catch
            {
                // try the next base URL
            }
        }
        return null;
    }

    public void Dispose() => _http.Dispose();
}
