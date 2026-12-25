using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace AuroraAssetTool.AssetFormat;

public sealed record CoverInfo(string CoverId, int Rating, bool Official, string Username, int FileSizeKb, string UploadedDate);

/// <summary>
/// Talks to XboxUnity.net's public cover and title endpoints. Cover IDs are decimal IDs,
/// and image requests follow the provider's size-then-cid query format.
/// </summary>
public sealed class XboxUnityClient : IDisposable
{
    private const int MaxCoverResults = 100;
    private const int MaxRedirects = 5;
    private const string ProductionBaseUrl = "https://xboxunity.net/Resources/Lib";
    private readonly Uri _baseUri;
    private readonly string _providerHost;
    private readonly HttpClient _http;

    public XboxUnityClient(Uri? baseUri = null, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        Uri requestedBaseUri = baseUri ?? new Uri(ProductionBaseUrl, UriKind.Absolute);
        if (!requestedBaseUri.IsAbsoluteUri ||
            (requestedBaseUri.Scheme != Uri.UriSchemeHttp && requestedBaseUri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(requestedBaseUri.Host))
        {
            throw new ArgumentException("XboxUnity base URI must be an absolute HTTP or HTTPS URI.", nameof(baseUri));
        }

        var builder = new UriBuilder(requestedBaseUri) { Query = "", Fragment = "" };
        _baseUri = new Uri(builder.Uri.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
        _providerHost = _baseUri.Host;

        _http = new HttpClient(handler ?? (requestedBaseUri.IsLoopback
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
        Uri uri = new(_baseUri, $"CoverInfo.php?titleid={Uri.EscapeDataString(titleId)}");
        using var timeout = new CancellationTokenSource(_http.Timeout);
        using var response = await SendGetFollowingRedirectsAsync(uri, timeout.Token);
        response.EnsureSuccessStatusCode();

        byte[] json = await HttpContentReader.ReadLimitedAsync(
            response.Content, HttpContentReader.MaxJsonResponseBytes, timeout.Token);
        using var doc = JsonDocument.Parse(json);

        var results = new List<CoverInfo>();
        if (!doc.RootElement.TryGetProperty("Covers", out var coversElement) ||
            coversElement.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var item in coversElement.EnumerateArray())
        {
            if (results.Count >= MaxCoverResults)
                break;

            string? coverId = GetScalarString(item, "CoverID");
            if (!IsValidCoverId(coverId))
                continue;

            int rating = TryGetInt(item, "Rating");
            bool official = IsTruthy(item, "Official");
            string username = GetScalarString(item, "Username") ?? "";
            int fileSizeKb = TryGetInt(item, "FileSize");
            string uploaded = GetScalarString(item, "UploadedDate") ?? "";

            results.Add(new CoverInfo(coverId!, rating, official, username, fileSizeKb, uploaded));
        }
        return results;
    }

    private static string? GetScalarString(JsonElement item, string field)
    {
        if (!item.TryGetProperty(field, out var element))
            return null;

        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            _ => null,
        };
    }

    private static int TryGetInt(JsonElement item, string field)
    {
        if (!item.TryGetProperty(field, out var element)) return 0;
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int number)) return number;
        if (element.ValueKind == JsonValueKind.String &&
            int.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            return parsed;
        return 0;
    }

    private static bool IsTruthy(JsonElement item, string field)
    {
        if (!item.TryGetProperty(field, out var element)) return false;
        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.Number => element.TryGetInt32(out int number) && number != 0,
            JsonValueKind.String => element.GetString() is "1" or "true" or "True",
            _ => false,
        };
    }

    /// <summary>Downloads cover image bytes. XboxUnity expects size before cid in the query string.</summary>
    public async Task<byte[]> DownloadCoverAsync(string coverId, string size = "medium")
    {
        if (!IsValidCoverId(coverId))
            throw new ArgumentException("XboxUnity cover ID must be a positive decimal number.", nameof(coverId));
        if (size is not ("small" or "medium" or "large"))
            throw new ArgumentOutOfRangeException(nameof(size), "Cover size must be small, medium, or large.");

        string query = $"Cover.php?size={size}&cid={Uri.EscapeDataString(coverId)}";
        return await DownloadBytesAsync(new Uri(_baseUri, query));
    }

    /// <summary>Downloads the raw PNG icon (64x64) for the given Title ID.</summary>
    public async Task<byte[]> DownloadIconAsync(string titleId)
    {
        titleId = NormalizeTitleId(titleId);
        Uri uri = new(_baseUri, $"Icon.php?tid={Uri.EscapeDataString(titleId)}");
        return await DownloadBytesAsync(uri);
    }

    /// <summary>Looks up the display name for a Title ID.</summary>
    public async Task<string?> LookupTitleNameAsync(string titleId)
    {
        titleId = NormalizeTitleId(titleId);
        string query = $"TitleList.php?page=0&count=5&search={Uri.EscapeDataString(titleId)}" +
                       "&sort=0&direction=0&category=0&filter=0";
        using var timeout = new CancellationTokenSource(_http.Timeout);
        using var response = await SendGetFollowingRedirectsAsync(new Uri(_baseUri, query), timeout.Token);
        response.EnsureSuccessStatusCode();

        byte[] json = await HttpContentReader.ReadLimitedAsync(
            response.Content, HttpContentReader.MaxJsonResponseBytes, timeout.Token);
        using var doc = JsonDocument.Parse(json);

        if (!doc.RootElement.TryGetProperty("Items", out var items) ||
            items.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var item in items.EnumerateArray())
        {
            string? itemTitleId = GetScalarString(item, "TitleID");
            string? name = GetScalarString(item, "Name");
            if (itemTitleId != null && itemTitleId.Equals(titleId, StringComparison.OrdinalIgnoreCase))
                return name;
        }

        return null;
    }

    private async Task<byte[]> DownloadBytesAsync(Uri uri)
    {
        using var timeout = new CancellationTokenSource(_http.Timeout);
        using var response = await SendGetFollowingRedirectsAsync(uri, timeout.Token);
        response.EnsureSuccessStatusCode();

        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is not null &&
            (mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) ||
             mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
             mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase)))
        {
            throw new HttpRequestException(
                $"XboxUnity returned {mediaType} instead of image data for {response.RequestMessage?.RequestUri ?? uri}.");
        }

        byte[] bytes = await HttpContentReader.ReadLimitedAsync(
            response.Content, HttpContentReader.MaxArtworkResponseBytes, timeout.Token);
        if (bytes.Length == 0)
            throw new InvalidDataException($"XboxUnity returned an empty image response for {response.RequestMessage?.RequestUri ?? uri}.");
        return bytes;
    }

    /// <summary>
    /// Follows provider redirects explicitly. This handles relative Location headers, rejects
    /// malformed/external redirect targets, and avoids relying on platform-specific automatic
    /// redirect behavior in HttpClientHandler.
    /// </summary>
    private async Task<HttpResponseMessage> SendGetFollowingRedirectsAsync(Uri initialUri, CancellationToken cancellationToken)
    {
        if (!initialUri.IsAbsoluteUri || string.IsNullOrWhiteSpace(initialUri.Host))
            throw new UriFormatException($"XboxUnity request URI is invalid: '{initialUri}'.");

        Uri currentUri = initialUri;
        for (int redirectCount = 0; ; redirectCount++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (!IsRedirect(response.StatusCode))
                return response;

            string? locationText;
            try
            {
                locationText = response.Headers.Location?.OriginalString;
            }
            catch (FormatException ex)
            {
                response.Dispose();
                throw new HttpRequestException(
                    $"XboxUnity returned an invalid redirect URL for {currentUri}.", ex);
            }

            if (string.IsNullOrWhiteSpace(locationText))
            {
                response.Dispose();
                throw new HttpRequestException(
                    $"XboxUnity returned HTTP {(int)response.StatusCode} without a valid Location header for {currentUri}.");
            }

            if (redirectCount >= MaxRedirects)
            {
                response.Dispose();
                throw new HttpRequestException($"XboxUnity exceeded {MaxRedirects} redirects while loading {initialUri}.");
            }

            string normalizedLocation = NormalizeRedirectLocation(locationText);
            Uri nextUri;
            try
            {
                nextUri = Uri.TryCreate(normalizedLocation, UriKind.Absolute, out Uri? absoluteUri)
                    ? absoluteUri
                    : new Uri(currentUri, normalizedLocation);
            }
            catch (UriFormatException ex)
            {
                response.Dispose();
                throw new HttpRequestException(
                    $"XboxUnity returned an invalid redirect URL '{locationText}' for {currentUri}.", ex);
            }

            // XboxUnity's image host currently emits malformed values such as
            // "http:/assets.xboxunity.net/...". Normalize the missing slash above,
            // then upgrade this same-provider redirect to HTTPS instead of following
            // an insecure downgrade from the HTTPS API.
            if (currentUri.Scheme == Uri.UriSchemeHttps && nextUri.Scheme == Uri.UriSchemeHttp)
                nextUri = new UriBuilder(nextUri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;

            if (!IsAllowedRedirect(nextUri))
            {
                response.Dispose();
                throw new HttpRequestException(
                    $"XboxUnity redirected to an unsupported URL '{nextUri}'. Only HTTP(S) XboxUnity hosts are accepted.");
            }

            response.Dispose();
            currentUri = nextUri;
        }
    }


    private static string NormalizeRedirectLocation(string location)
    {
        string value = location.Trim();

        // Some XboxUnity Cover.php responses send "http:/host/path" instead of
        // "http://host/path". Repair only this exact malformed scheme form.
        if (value.StartsWith("http:/", StringComparison.OrdinalIgnoreCase) &&
            !value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return "http://" + value["http:/".Length..].TrimStart('/');

        if (value.StartsWith("https:/", StringComparison.OrdinalIgnoreCase) &&
            !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return "https://" + value["https:/".Length..].TrimStart('/');

        return value;
    }

    private bool IsAllowedRedirect(Uri uri)
    {
        if (!uri.IsAbsoluteUri || string.IsNullOrWhiteSpace(uri.Host) ||
            uri.UserInfo.Length != 0 || !uri.IsDefaultPort)
            return false;

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return false;

        return uri.Host.Equals(_providerHost, StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith("." + _providerHost, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsRedirect(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
            HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static bool IsValidCoverId(string? coverId) =>
        !string.IsNullOrWhiteSpace(coverId) &&
        coverId.Length <= 20 &&
        coverId.All(char.IsAsciiDigit) &&
        ulong.TryParse(coverId, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value) &&
        value > 0;

    private static string NormalizeTitleId(string titleId)
    {
        if (titleId is null || titleId.Length != 8 || !titleId.All(Uri.IsHexDigit))
            throw new ArgumentException("Title ID must contain exactly eight hexadecimal characters.", nameof(titleId));
        return titleId.ToUpperInvariant();
    }

    public void Dispose() => _http.Dispose();
}
