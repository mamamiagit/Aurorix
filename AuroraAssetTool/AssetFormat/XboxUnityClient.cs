using System.Net.Http;
using System.Text.Json;

namespace AuroraAssetTool.AssetFormat;

public sealed record CoverInfo(string CoverId, int Rating, bool Official, string Username, int FileSizeKb, string UploadedDate);

/// <summary>
/// Talks to XboxUnity.net's (unofficial, reverse-engineered) public endpoints to search for
/// and download cover art / icons by Title ID. No account or API key required for these
/// endpoints. Note: XboxUnity has a history of intermittent downtime - callers should expect
/// and handle failures gracefully.
/// </summary>
public sealed class XboxUnityClient : IDisposable
{
    private const int MaxCoverResults = 100;
    private const string ProductionBaseUrl = "https://xboxunity.net/Resources/Lib";
    private readonly string _baseUrl;
    private readonly HttpClient _http;

    public XboxUnityClient(Uri? baseUri = null, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        _baseUrl = (baseUri?.ToString() ?? ProductionBaseUrl).TrimEnd('/');
        _http = new HttpClient(handler ?? (baseUri?.IsLoopback == true
            ? new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }
            : new HttpClientHandler { AllowAutoRedirect = false }))
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(60),
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("AuroraAssetTool/1.0");
    }

    /// <summary>Looks up all covers available for the given 8-character hex Title ID.</summary>
    public async Task<List<CoverInfo>> GetCoversAsync(string titleId)
    {
        titleId = NormalizeTitleId(titleId);
        string url = $"{_baseUrl}/CoverInfo.php?titleid={Uri.EscapeDataString(titleId)}";
        using var timeout = new CancellationTokenSource(_http.Timeout);
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();

        byte[] json = await HttpContentReader.ReadLimitedAsync(
            response.Content, HttpContentReader.MaxJsonResponseBytes, timeout.Token);
        using var doc = JsonDocument.Parse(json);

        var results = new List<CoverInfo>();
        if (!doc.RootElement.TryGetProperty("Covers", out var coversElement))
            return results;

        foreach (var item in coversElement.EnumerateArray())
        {
            if (results.Count >= MaxCoverResults)
                break;

            string coverId = item.GetProperty("CoverID").GetString() ?? "";
            int rating = TryGetInt(item, "Rating");
            bool official = item.TryGetProperty("Official", out var o) && o.GetString() == "1";
            string username = item.TryGetProperty("Username", out var u) ? u.GetString() ?? "" : "";
            int fileSizeKb = TryGetInt(item, "FileSize");
            string uploaded = item.TryGetProperty("UploadedDate", out var d) ? d.GetString() ?? "" : "";

            results.Add(new CoverInfo(coverId, rating, official, username, fileSizeKb, uploaded));
        }
        return results;
    }

    private static int TryGetInt(JsonElement item, string field)
    {
        if (!item.TryGetProperty(field, out var el)) return 0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int n)) return n;
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out int s)) return s;
        return 0;
    }

    /// <summary>Downloads the raw PNG bytes for a given cover. size: "small", "medium", or "large".</summary>
    public async Task<byte[]> DownloadCoverAsync(string coverId, string size = "medium")
    {
        if (string.IsNullOrWhiteSpace(coverId))
            throw new ArgumentException("A cover ID is required.", nameof(coverId));
        if (size is not ("small" or "medium" or "large"))
            throw new ArgumentOutOfRangeException(nameof(size), "Cover size must be small, medium, or large.");

        string url = $"{_baseUrl}/Cover.php?cid={Uri.EscapeDataString(coverId)}&size={size}";
        return await DownloadBytesAsync(url);
    }

    /// <summary>Downloads the raw PNG icon (64x64) for the given Title ID.</summary>
    public async Task<byte[]> DownloadIconAsync(string titleId)
    {
        titleId = NormalizeTitleId(titleId);
        string url = $"{_baseUrl}/Icon.php?tid={Uri.EscapeDataString(titleId)}";
        return await DownloadBytesAsync(url);
    }

    /// <summary>Looks up the display name for a Title ID (e.g. "SONIC UNLEASHED" for 53450812).
    /// Returns null if not found or the lookup fails.</summary>
    public async Task<string?> LookupTitleNameAsync(string titleId)
    {
        titleId = NormalizeTitleId(titleId);
        string url = $"{_baseUrl}/TitleList.php?page=0&count=5&search={Uri.EscapeDataString(titleId)}" +
                      "&sort=0&direction=0&category=0&filter=0";
        using var timeout = new CancellationTokenSource(_http.Timeout);
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();

        byte[] json = await HttpContentReader.ReadLimitedAsync(
            response.Content, HttpContentReader.MaxJsonResponseBytes, timeout.Token);
        using var doc = JsonDocument.Parse(json);

        if (!doc.RootElement.TryGetProperty("Items", out var items))
            return null;

        // Prefer an exact TitleID match; some searches can return near-matches too.
        // Do not return a near-match as though it belonged to this Title ID.
        foreach (var item in items.EnumerateArray())
        {
            string? itemTitleId = item.TryGetProperty("TitleID", out var t) ? t.GetString() : null;
            string? name = item.TryGetProperty("Name", out var n) ? n.GetString() : null;
            if (itemTitleId != null && itemTitleId.Equals(titleId, StringComparison.OrdinalIgnoreCase))
                return name;
        }

        return null;
    }

    private async Task<byte[]> DownloadBytesAsync(string url)
    {
        using var timeout = new CancellationTokenSource(_http.Timeout);
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        return await HttpContentReader.ReadLimitedAsync(
            response.Content, HttpContentReader.MaxArtworkResponseBytes, timeout.Token);
    }

    private static string NormalizeTitleId(string titleId)
    {
        if (titleId is null || titleId.Length != 8 || !titleId.All(Uri.IsHexDigit))
            throw new ArgumentException("Title ID must contain exactly eight hexadecimal characters.", nameof(titleId));
        return titleId.ToUpperInvariant();
    }

    public void Dispose() => _http.Dispose();
}
