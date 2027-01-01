using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aurorix.AssetFormat;

public sealed record CoverInfo(
    string CoverId,
    int Rating,
    bool Official,
    string Username,
    int FileSizeKb,
    string UploadedDate,
    bool IsArchive = false,
    string? ImageUrl = null);

/// <summary>
/// Searches XboxUnity first, with the Internet Archive's public XboxUnity cover dump as a
/// fallback when XboxUnity's image CDN is unavailable.
/// </summary>
public sealed class XboxUnityClient : IDisposable
{
    private const int MaxCoverResults = 100;
    private const int MaxArchiveVariants = 100;
    private const int MaxRedirects = 5;
    private const string ProductionBaseUrl = "https://xboxunity.net/Resources/Lib";
    private const string ProductionArchiveBaseUrl =
        "https://archive.org/download/xboxunity-covers-fulldump_202311/xboxunity-covers-fulldump/";
    private static readonly Regex ArchiveDirectoryLink = new(
        """<a\s+href="(?<href>[^"]+)">(?<label>[^<]+)/</a>""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly Uri _baseUri;
    private readonly Uri _archiveBaseUri;
    private readonly string _providerHost;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _coverListGate = new(1, 1);
    private readonly object _coverListCacheLock = new();
    private readonly Dictionary<string, CachedCoverList> _coverListCache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _downloadCacheLock = new();
    private readonly Dictionary<string, CachedArtworkResponse> _downloadCache =
        new(StringComparer.Ordinal);
    private long _downloadCacheBytes;
    private const long MaxDownloadCacheBytes = 16 * 1024 * 1024;
    private const int MaxDownloadCacheEntries = 64;

    private sealed record CachedArtworkResponse(byte[] Bytes, long LastAccessTicks);
    private sealed record CachedCoverList(CoverInfo[] Covers, DateTimeOffset ExpiresAtUtc);
    private const int MaxCoverListCacheEntries = 32;
    private static readonly TimeSpan CoverListCacheLifetime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan EmptyCoverListCacheLifetime = TimeSpan.FromSeconds(15);

    public XboxUnityClient(
        Uri? baseUri = null,
        HttpMessageHandler? handler = null,
        TimeSpan? timeout = null,
        Uri? archiveBaseUri = null)
    {
        Uri requestedBaseUri = baseUri ?? new Uri(ProductionBaseUrl, UriKind.Absolute);
        ValidateHttpBaseUri(requestedBaseUri, nameof(baseUri));
        Uri requestedArchiveBaseUri = archiveBaseUri ?? new Uri(ProductionArchiveBaseUrl, UriKind.Absolute);
        ValidateHttpBaseUri(requestedArchiveBaseUri, nameof(archiveBaseUri));

        _baseUri = NormalizeBaseUri(requestedBaseUri);
        _archiveBaseUri = NormalizeBaseUri(requestedArchiveBaseUri);
        _providerHost = _baseUri.Host;

        _http = ProviderHttpClient.Create(
            "XboxUnity",
            timeout ?? TimeSpan.FromSeconds(15),
            handler,
            useProxy: !requestedBaseUri.IsLoopback && !requestedArchiveBaseUri.IsLoopback);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Aurorix/1.0");
    }

    private static void ValidateHttpBaseUri(Uri uri, string parameterName)
    {
        if (!uri.IsAbsoluteUri ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host))
            throw new ArgumentException("Base URI must be an absolute HTTP or HTTPS URI.", parameterName);
    }

    private static Uri NormalizeBaseUri(Uri uri)
    {
        var builder = new UriBuilder(uri) { Query = "", Fragment = "" };
        return new Uri(builder.Uri.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
    }

    public async Task<List<CoverInfo>> GetCoversAsync(
        string titleId,
        CancellationToken cancellationToken = default)
    {
        titleId = NormalizeTitleId(titleId);
        cancellationToken.ThrowIfCancellationRequested();

        if (TryGetCachedCoverList(titleId, out CoverInfo[] cachedCovers))
        {
            ArtworkNetworkDiagnostics.Current?.CacheHit("XboxUnity", $"CoverInfo/{titleId}");
            return cachedCovers.ToList();
        }

        // A single metadata request per client is enough for the UI workflow. Recheck the
        // cache after acquiring the gate so repeated clicks or thumbnail actions do not launch
        // duplicate CoverInfo.php requests for the same Title ID.
        await _coverListGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryGetCachedCoverList(titleId, out cachedCovers))
            {
                ArtworkNetworkDiagnostics.Current?.CacheHit("XboxUnity", $"CoverInfo/{titleId}");
                return cachedCovers.ToList();
            }

            ArtworkNetworkDiagnostics.Current?.CacheMiss("XboxUnity", $"CoverInfo/{titleId}");

            Uri uri = new(_baseUri, $"CoverInfo.php?titleid={Uri.EscapeDataString(titleId)}");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_http.Timeout);
            using var response = await SendGetFollowingRedirectsAsync(uri, timeout.Token);
            response.EnsureSuccessStatusCode();

            byte[] json = await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
                "XboxUnity",
                response.RequestMessage?.RequestUri ?? uri,
                response.Content,
                HttpContentReader.MaxJsonResponseBytes,
                timeout.Token,
                "cover metadata JSON");
            using var doc = JsonDocument.Parse(json);

            var results = new List<CoverInfo>();
            var seenCoverIds = new HashSet<string>(StringComparer.Ordinal);
            if (doc.RootElement.TryGetProperty("Covers", out var coversElement) &&
                coversElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in coversElement.EnumerateArray())
                {
                    if (results.Count >= MaxCoverResults)
                        break;

                    string? coverId = GetScalarString(item, "CoverID");
                    if (!IsValidCoverId(coverId) || !seenCoverIds.Add(coverId!))
                        continue;

                    int rating = TryGetInt(item, "Rating");
                    bool official = IsTruthy(item, "Official");
                    string username = GetScalarString(item, "Username") ?? "";
                    int fileSizeKb = TryGetInt(item, "FileSize");
                    string uploaded = GetScalarString(item, "UploadedDate") ?? "";

                    results.Add(new CoverInfo(coverId!, rating, official, username, fileSizeKb, uploaded));
                }
            }

            AddCachedCoverList(
                titleId,
                results.ToArray(),
                results.Count == 0 ? EmptyCoverListCacheLifetime : CoverListCacheLifetime);
            return results;
        }
        finally
        {
            _coverListGate.Release();
        }
    }

    private bool TryGetCachedCoverList(string titleId, out CoverInfo[] covers)
    {
        lock (_coverListCacheLock)
        {
            if (_coverListCache.TryGetValue(titleId, out CachedCoverList? cached))
            {
                if (cached.ExpiresAtUtc > DateTimeOffset.UtcNow)
                {
                    covers = cached.Covers;
                    return true;
                }

                _coverListCache.Remove(titleId);
            }
        }

        covers = Array.Empty<CoverInfo>();
        return false;
    }

    private void AddCachedCoverList(string titleId, CoverInfo[] covers, TimeSpan lifetime)
    {
        lock (_coverListCacheLock)
        {
            while (_coverListCache.Count >= MaxCoverListCacheEntries &&
                   !_coverListCache.ContainsKey(titleId))
            {
                string? oldestKey = _coverListCache
                    .OrderBy(entry => entry.Value.ExpiresAtUtc)
                    .Select(entry => entry.Key)
                    .FirstOrDefault();
                if (oldestKey is null)
                    break;

                _coverListCache.Remove(oldestKey);
            }

            _coverListCache[titleId] = new CachedCoverList(covers, DateTimeOffset.UtcNow + lifetime);
        }
    }

    /// <summary>
    /// Gets covers that are currently displayable. XboxUnity remains primary. When its cover
    /// CDN is returning errors, the archived XboxUnity dump is checked and its first working
    /// image is moved to the front of the list.
    /// </summary>
    public async Task<(List<CoverInfo> Covers, bool UsedArchive)> GetCoversWithFallbackAsync(
        string titleId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        titleId = NormalizeTitleId(titleId);
        List<CoverInfo> xboxUnityCovers = [];
        Exception? xboxUnityFailure = null;

        try
        {
            xboxUnityCovers = await GetCoversAsync(titleId, cancellationToken);
            if (xboxUnityCovers.Count > 0)
            {
                // Probe one image, not only the metadata endpoint. CoverInfo.php can work
                // while assets.xboxunity.net is unavailable.
                await ProbeCoverImageAsync(xboxUnityCovers[0], "large", cancellationToken);
                return (xboxUnityCovers, false);
            }
        }
        catch (Exception ex) when (IsFallbackEligible(ex) && !cancellationToken.IsCancellationRequested)
        {
            xboxUnityFailure = ex;
        }

        ArtworkNetworkDiagnostics.Current?.Record("XboxUnityFallbackSelected", new
        {
            titleId,
            reason = xboxUnityFailure is null
                ? "NoMatchingTitleArtwork"
                : "ProviderRequestOrImageProbeFailed",
            failureType = xboxUnityFailure?.GetType().Name,
            failureMessage = xboxUnityFailure?.Message,
        });

        List<CoverInfo> archiveCovers;
        try
        {
            archiveCovers = await GetArchiveCoversAsync(titleId, cancellationToken);
        }
        catch (Exception archiveError) when (IsFallbackEligible(archiveError) && !cancellationToken.IsCancellationRequested)
        {
            if (xboxUnityFailure is not null)
                throw new HttpRequestException(
                    $"XboxUnity images failed and the Internet Archive backup could not be searched for Title ID {titleId}.",
                    new AggregateException(xboxUnityFailure, archiveError));
            throw;
        }

        if (archiveCovers.Count == 0)
        {
            if (xboxUnityFailure is not null)
                throw new HttpRequestException(
                    $"XboxUnity images are unavailable and the Internet Archive has no cover backup for Title ID {titleId}.",
                    xboxUnityFailure);
            return (xboxUnityCovers, false);
        }

        Exception? archiveImageFailure = null;
        const int maxConcurrentArchiveProbes = 4;
        using var archiveProbeBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        archiveProbeBudget.CancelAfter(TimeSpan.FromSeconds(20));

        for (int offset = 0; offset < archiveCovers.Count; offset += maxConcurrentArchiveProbes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (archiveProbeBudget.IsCancellationRequested)
                break;

            CoverInfo[] batch = archiveCovers
                .Skip(offset)
                .Take(maxConcurrentArchiveProbes)
                .ToArray();
            using var batchCancellation = CancellationTokenSource.CreateLinkedTokenSource(archiveProbeBudget.Token);

            // Start a bounded group, then accept the first valid image rather than waiting for
            // the slowest request in that group. A successful probe cancels its siblings. If
            // every candidate fails, the next group is tried until the 20-second fallback
            // budget expires or the caller cancels the operation.
            var pending = batch.Select(async (cover, index) =>
            {
                try
                {
                    await ProbeCoverImageAsync(cover, "large", batchCancellation.Token);
                    return (Index: index, Failure: (Exception?)null);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException) when (archiveProbeBudget.IsCancellationRequested)
                {
                    return (Index: index, Failure: (Exception?)new TimeoutException(
                        "The Internet Archive cover-probe time budget expired."));
                }
                catch (Exception ex) when (IsFallbackEligible(ex) && !cancellationToken.IsCancellationRequested)
                {
                    ArtworkNetworkDiagnostics.Current?.Record("ArchiveCoverProbeFailed", new
                    {
                        coverId = cover.CoverId,
                        failureReason = ArtworkNetworkDiagnostics.SafeFailureMessage(ex)
                    });
                    return (Index: index, Failure: ex);
                }
            }).ToList();

            while (pending.Count > 0)
            {
                Task<(int Index, Exception? Failure)> completedTask = await Task.WhenAny(pending);
                pending.Remove(completedTask);
                var completedProbe = await completedTask;

                if (completedProbe.Failure is null)
                {
                    batchCancellation.Cancel();
                    try
                    {
                        await Task.WhenAll(pending);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // The successful probe cancelled outstanding requests in the same batch.
                    }

                    int workingIndex = offset + completedProbe.Index;
                    if (workingIndex > 0)
                    {
                        CoverInfo working = archiveCovers[workingIndex];
                        archiveCovers.RemoveAt(workingIndex);
                        archiveCovers.Insert(0, working);
                    }

                    return (archiveCovers, true);
                }

                archiveImageFailure = completedProbe.Failure ?? archiveImageFailure;
                if (archiveProbeBudget.IsCancellationRequested)
                {
                    batchCancellation.Cancel();
                    try
                    {
                        await Task.WhenAll(pending);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // The fallback budget expired. Finish cancelling and observing the
                        // remaining requests before leaving the provider workflow.
                    }
                    break;
                }
            }

            if (archiveProbeBudget.IsCancellationRequested)
                break;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (archiveProbeBudget.IsCancellationRequested)
            archiveImageFailure = new TimeoutException(
                "The Internet Archive did not provide a working cover within the 20-second fallback budget.");

        throw new HttpRequestException(
            $"XboxUnity images are unavailable and none of the Internet Archive images could be downloaded for Title ID {titleId}.",
            archiveImageFailure ?? xboxUnityFailure);
    }

    private async Task ProbeCoverImageAsync(
        CoverInfo cover,
        string size,
        CancellationToken cancellationToken)
    {
        byte[] bytes = await DownloadCoverAsync(cover, size, cancellationToken);
        var processingTimer = Stopwatch.StartNew();
        using var decoded = await Task.Run(
            () => ImageIO.LoadBitmap(bytes),
            cancellationToken);
        processingTimer.Stop();
        ArtworkNetworkDiagnostics.Current?.Record("ArtworkImageProbeProcessed", new
        {
            coverId = cover.CoverId,
            imageSize = size,
            durationMilliseconds = processingTimer.Elapsed.TotalMilliseconds,
            responseBytes = bytes.LongLength
        });
    }

    /// <summary>Reads the Internet Archive directory for a title and returns available cover variants.</summary>
    public async Task<List<CoverInfo>> GetArchiveCoversAsync(
        string titleId,
        CancellationToken cancellationToken = default)
    {
        titleId = NormalizeTitleId(titleId);
        Uri uri = new(_archiveBaseUri, $"{titleId}/");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_http.Timeout);
        using var response = await SendGetFollowingRedirectsAsync(
            uri, timeout.Token, providerName: "Internet Archive");

        if (response.StatusCode == HttpStatusCode.NotFound)
            return [];

        response.EnsureSuccessStatusCode();
        byte[] html = await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
            "Internet Archive",
            response.RequestMessage?.RequestUri ?? uri,
            response.Content,
            HttpContentReader.MaxJsonResponseBytes,
            timeout.Token,
            "archive cover listing HTML");
        string body = System.Text.Encoding.UTF8.GetString(html);

        var results = new List<CoverInfo>();
        foreach (Match match in ArchiveDirectoryLink.Matches(body))
        {
            if (results.Count >= MaxArchiveVariants)
                break;

            string href = WebUtility.HtmlDecode(match.Groups["href"].Value);
            string label = WebUtility.HtmlDecode(match.Groups["label"].Value);
            if (!IsValidCoverId(label) ||
                !Uri.TryCreate(uri, href, out Uri? variantDirectory) ||
                !variantDirectory.IsAbsoluteUri ||
                !variantDirectory.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                !variantDirectory.Host.Equals(_archiveBaseUri.Host, StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrEmpty(variantDirectory.UserInfo) ||
                !string.IsNullOrEmpty(variantDirectory.Query) ||
                !string.IsNullOrEmpty(variantDirectory.Fragment))
                continue;

            string directoryPath = variantDirectory.AbsolutePath.TrimEnd('/');
            string expectedParent = uri.AbsolutePath.TrimEnd('/');
            int lastSlash = directoryPath.LastIndexOf('/');
            if (lastSlash <= 0 ||
                !directoryPath[..lastSlash].Equals(expectedParent, StringComparison.OrdinalIgnoreCase) ||
                !directoryPath[(lastSlash + 1)..].Equals(label, StringComparison.Ordinal))
                continue;

            string variantId = label;
            string imageUrl = new Uri(_archiveBaseUri, $"{titleId}/{variantId}/boxart.png").AbsoluteUri;
            results.Add(new CoverInfo(
                variantId,
                Rating: 0,
                Official: false,
                Username: "Internet Archive",
                FileSizeKb: 0,
                UploadedDate: "",
                IsArchive: true,
                ImageUrl: imageUrl));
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

    /// <summary>Downloads an XboxUnity cover by its decimal cover ID.</summary>
    public async Task<byte[]> DownloadCoverAsync(
        string coverId,
        string size = "medium",
        CancellationToken cancellationToken = default)
    {
        if (!IsValidCoverId(coverId))
            throw new ArgumentException("XboxUnity cover ID must be a positive decimal number.", nameof(coverId));
        if (size is not ("small" or "medium" or "large"))
            throw new ArgumentOutOfRangeException(nameof(size), "Cover size must be small, medium, or large.");

        string query = $"Cover.php?size={size}&cid={Uri.EscapeDataString(coverId)}";
        return await DownloadBytesAsync(new Uri(_baseUri, query), cancellationToken);
    }

    /// <summary>Downloads either an XboxUnity cover or a direct Internet Archive backup image.</summary>
    public Task<byte[]> DownloadCoverAsync(
        CoverInfo cover,
        string size = "medium",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cover);
        if (cover.ImageUrl is null)
            return DownloadCoverAsync(cover.CoverId, size, cancellationToken);

        if (!Uri.TryCreate(cover.ImageUrl, UriKind.Absolute, out Uri? imageUri) ||
            !IsAllowedRedirect(imageUri, _archiveBaseUri))
            throw new ArgumentException("Archive cover URL must use the configured Internet Archive host.", nameof(cover));

        return DownloadBytesAsync(imageUri, cancellationToken, "Internet Archive");
    }

    /// <summary>Downloads the raw PNG icon (64x64) for the given Title ID.</summary>
    public async Task<byte[]> DownloadIconAsync(
        string titleId,
        CancellationToken cancellationToken = default)
    {
        titleId = NormalizeTitleId(titleId);
        Uri uri = new(_baseUri, $"Icon.php?tid={Uri.EscapeDataString(titleId)}");
        return await DownloadBytesAsync(uri, cancellationToken);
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

        byte[] json = await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
            "XboxUnity",
            response.RequestMessage?.RequestUri ?? new Uri(_baseUri, query),
            response.Content,
            HttpContentReader.MaxJsonResponseBytes,
            timeout.Token,
            "additional cover metadata JSON");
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

    private async Task<byte[]> DownloadBytesAsync(
        Uri uri,
        CancellationToken cancellationToken = default,
        string providerName = "XboxUnity")
    {
        string cacheKey = uri.AbsoluteUri;
        lock (_downloadCacheLock)
        {
            if (_downloadCache.TryGetValue(cacheKey, out CachedArtworkResponse? cached))
            {
                _downloadCache[cacheKey] = cached with { LastAccessTicks = DateTime.UtcNow.Ticks };
                ArtworkNetworkDiagnostics.Current?.CacheHit(
                    providerName,
                    ArtworkNetworkDiagnostics.SanitizeEndpoint(uri));
                // Callers may mutate returned image bytes while decoding or transforming them.
                // Keep the cache's backing array private so one caller cannot corrupt later hits.
                return cached.Bytes.ToArray();
            }
        }

        ArtworkNetworkDiagnostics.Current?.CacheMiss(
            providerName,
            ArtworkNetworkDiagnostics.SanitizeEndpoint(uri));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_http.Timeout);
        using var response = await SendGetFollowingRedirectsAsync(
            uri, timeout.Token, providerName);
        response.EnsureSuccessStatusCode();

        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is not null &&
            (mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) ||
             mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
             mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase)))
        {
            throw new HttpRequestException(
                $"The cover provider returned {mediaType} instead of image data for {response.RequestMessage?.RequestUri ?? uri}.");
        }

        byte[] bytes = await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
            providerName,
            response.RequestMessage?.RequestUri ?? uri,
            response.Content,
            HttpContentReader.MaxArtworkResponseBytes,
            timeout.Token,
            "cover image");
        if (bytes.Length == 0)
            throw new InvalidDataException($"The cover provider returned an empty image response for {response.RequestMessage?.RequestUri ?? uri}.");

        CacheDownloadedArtwork(cacheKey, bytes);
        return bytes;
    }

    private void CacheDownloadedArtwork(string cacheKey, byte[] bytes)
    {
        if (bytes.Length > MaxDownloadCacheBytes)
            return;

        lock (_downloadCacheLock)
        {
            if (_downloadCache.ContainsKey(cacheKey))
                return;

            while (_downloadCache.Count >= MaxDownloadCacheEntries ||
                   _downloadCacheBytes + bytes.Length > MaxDownloadCacheBytes)
            {
                string? oldestKey = _downloadCache
                    .OrderBy(entry => entry.Value.LastAccessTicks)
                    .Select(entry => entry.Key)
                    .FirstOrDefault();
                if (oldestKey is null)
                    break;
                _downloadCacheBytes -= _downloadCache[oldestKey].Bytes.Length;
                _downloadCache.Remove(oldestKey);
            }

            // Never retain the caller-owned array. Cache entries must remain immutable from
            // the perspective of consumers that receive downloaded image bytes.
            byte[] cachedBytes = bytes.ToArray();
            _downloadCache[cacheKey] = new CachedArtworkResponse(cachedBytes, DateTime.UtcNow.Ticks);
            _downloadCacheBytes += cachedBytes.Length;
        }
    }

    /// <summary>
    /// Follows redirects explicitly, repairs XboxUnity's malformed one-slash scheme, and limits
    /// redirect targets to the originating provider (XboxUnity or Internet Archive).
    /// </summary>
    private async Task<HttpResponseMessage> SendGetFollowingRedirectsAsync(
        Uri initialUri,
        CancellationToken cancellationToken,
        string? providerName = null)
    {
        if (!initialUri.IsAbsoluteUri || string.IsNullOrWhiteSpace(initialUri.Host))
            throw new UriFormatException($"Cover provider request URI is invalid: '{initialUri}'.");

        Uri currentUri = initialUri;
        for (int redirectCount = 0; ; redirectCount++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            if (!string.IsNullOrWhiteSpace(providerName))
                request.Options.Set(ProviderHttpClient.ProviderNameOption, providerName);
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
                    $"The cover provider returned an invalid redirect URL for {currentUri}.", ex);
            }

            if (string.IsNullOrWhiteSpace(locationText))
            {
                response.Dispose();
                throw new HttpRequestException(
                    $"The cover provider returned HTTP {(int)response.StatusCode} without a valid Location header for {currentUri}.");
            }

            if (redirectCount >= MaxRedirects)
            {
                response.Dispose();
                throw new HttpRequestException($"The cover provider exceeded {MaxRedirects} redirects while loading {initialUri}.");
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
                    $"The cover provider returned an invalid redirect URL '{locationText}' for {currentUri}.", ex);
            }

            if (!TryNormalizeRedirect(nextUri, initialUri, out Uri safeUri))
            {
                response.Dispose();
                throw new HttpRequestException(
                    $"The cover provider redirected to an unsupported or insecure URL '{nextUri}'. Redirects must remain on the originating provider's host or subdomain and use HTTPS.");
            }

            response.Dispose();
            currentUri = safeUri;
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

    private bool TryNormalizeRedirect(Uri uri, Uri initialUri, out Uri normalizedUri)
    {
        normalizedUri = uri;
        if (!uri.IsAbsoluteUri || string.IsNullOrWhiteSpace(uri.Host) ||
            uri.UserInfo.Length != 0 || !uri.IsDefaultPort)
            return false;

        // Some legacy XboxUnity CDN responses still point at HTTP URLs. Upgrade only
        // known provider/archive hosts to HTTPS. Never follow an HTTP redirect to another host.
        if (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            if (!IsAllowedRedirectHost(uri, initialUri))
                return false;

            normalizedUri = new UriBuilder(uri)
            {
                Scheme = Uri.UriSchemeHttps,
                Port = -1
            }.Uri;
        }

        return IsAllowedRedirect(normalizedUri, initialUri);
    }

    private bool IsAllowedRedirect(Uri uri, Uri initialUri)
    {
        if (!uri.IsAbsoluteUri || string.IsNullOrWhiteSpace(uri.Host) ||
            uri.UserInfo.Length != 0 || !uri.IsDefaultPort ||
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        return IsAllowedRedirectHost(uri, initialUri);
    }

    private bool IsAllowedRedirectHost(Uri uri, Uri initialUri)
    {
        string trustedRoot = IsArchiveHost(initialUri.Host) ? GetArchiveTrustedRoot(initialUri.Host) : _providerHost;
        return uri.Host.Equals(trustedRoot, StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith("." + trustedRoot, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsArchiveHost(string host) =>
        host.Equals(_archiveBaseUri.Host, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + _archiveBaseUri.Host, StringComparison.OrdinalIgnoreCase);

    private static string GetArchiveTrustedRoot(string initialHost)
    {
        // Production uses archive.org and redirects to its own ia*.us.archive.org hosts.
        // Tests and custom endpoints are restricted to the configured archive host itself.
        return initialHost.Equals("archive.org", StringComparison.OrdinalIgnoreCase) ||
               initialHost.EndsWith(".archive.org", StringComparison.OrdinalIgnoreCase)
            ? "archive.org"
            : initialHost;
    }

    private static bool IsRedirect(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
            HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static bool IsFallbackEligible(Exception exception) =>
        exception is HttpRequestException ||
        exception is IOException ||
        exception is OperationCanceledException ||
        exception is UriFormatException ||
        exception is InvalidDataException;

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
