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

    public X360DbClient(Uri? primaryBaseUri = null, Uri? fallbackBaseUri = null)
    {
        _primaryBase = (primaryBaseUri?.ToString() ?? ProductionPrimaryBase).TrimEnd('/');
        _fallbackBase = (fallbackBaseUri?.ToString() ?? ProductionFallbackBase).TrimEnd('/');
        _http = new HttpClient(
            primaryBaseUri?.IsLoopback == true ? new HttpClientHandler { UseProxy = false } : new HttpClientHandler())
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("AuroraAssetTool/1.0");
    }

    /// <summary>Fetches detailed metadata + artwork URLs for one Title ID, or null if that
    /// title isn't in the database.</summary>
    public async Task<X360DbGameInfo?> GetGameInfoAsync(string titleId)
    {
        string path = $"titles/{titleId.ToUpperInvariant()}/info.json";
        string? json = await GetTextWithFallbackAsync(path);
        if (json is null) return null;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string? titleFull = root.TryGetProperty("title", out var titleEl) && titleEl.TryGetProperty("full", out var fullEl)
            ? fullEl.GetString() : null;

        List<string>? genre = root.TryGetProperty("genre", out var genreEl) && genreEl.ValueKind == JsonValueKind.Array
            ? genreEl.EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToList()
            : null;

        string? developer = GetString(root, "developer");
        string? publisher = GetString(root, "publisher");
        string? releaseDate = GetString(root, "release_date");
        string? userRating = GetString(root, "user_rating");

        string? descriptionFull = root.TryGetProperty("description", out var descEl) && descEl.TryGetProperty("full", out var descFullEl)
            ? descFullEl.GetString() : null;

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

        try
        {
            return await _http.GetByteArrayAsync(marketplaceUrl);
        }
        catch
        {
            return null;
        }
    }

    private async Task<string?> GetTextWithFallbackAsync(string relativePath)
    {
        foreach (string baseUrl in new[] { _primaryBase, _fallbackBase })
        {
            try
            {
                string url = $"{baseUrl}/{relativePath}";
                LogUiTestDiagnostic($"x360db GET {url}");
                using var response = await _http.GetAsync(url);
                LogUiTestDiagnostic($"x360db response {(int)response.StatusCode} {response.ReasonPhrase} for {url}");
                if (response.IsSuccessStatusCode)
                    return await response.Content.ReadAsStringAsync();
            }
            catch (Exception ex)
            {
                LogUiTestDiagnostic($"x360db request failed: {ex}");
                // try the next base URL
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
                LogUiTestDiagnostic($"x360db GET {url}");
                using var response = await _http.GetAsync(url);
                LogUiTestDiagnostic($"x360db response {(int)response.StatusCode} {response.ReasonPhrase} for {url}");
                if (response.IsSuccessStatusCode)
                    return await response.Content.ReadAsByteArrayAsync();
            }
            catch (Exception ex)
            {
                LogUiTestDiagnostic($"x360db request failed: {ex}");
                // try the next base URL
            }
        }
        return null;
    }

    private static void LogUiTestDiagnostic(string message)
    {
        string? path = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_DIAGNOSTIC_PATH");
        if (string.IsNullOrWhiteSpace(path)) return;
        try { File.AppendAllText(path, message + Environment.NewLine); }
        catch { /* test diagnostics must not affect production requests */ }
    }

    public void Dispose() => _http.Dispose();
}
