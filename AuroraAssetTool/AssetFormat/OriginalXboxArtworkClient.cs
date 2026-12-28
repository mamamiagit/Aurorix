using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace AuroraAssetTool.AssetFormat;

public sealed record OriginalXboxScreenshotBatch(
    IReadOnlyList<byte[]> Images,
    int MissingEntries,
    int InvalidImages,
    int FailedRequests = 0);

/// <summary>
/// Downloads Original Xbox artwork from MobCat's Title ID archive, with LaunchBox Games
/// Database fallback for artwork types not present in that archive. LaunchBox searches are
/// restricted to the Microsoft Xbox platform and exact normalized game-title matches.
/// </summary>
public sealed class OriginalXboxArtworkClient : IDisposable
{
    private const string ProductionBase = "https://raw.githubusercontent.com/MobCat/MobCats-original-xbox-game-list/main";
    private const string LaunchBoxBase = "https://gamesdb.launchbox-app.com/";
    private const string LaunchBoxImageHost = "images.launchbox-app.com";
    private const int MaxLaunchBoxPageBytes = 4 * 1024 * 1024;

    private static readonly Regex AnchorRegex = new(
        @"<a\b(?<attributes>(?:[^""'>]|""[^""]*""|'[^']*')*)>(?<inner>.*?)</a\s*>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex TitleHeadingRegex = new(
        @"<h3\b[^>]*>(?<value>.*?)</h3\s*>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex PlatformParagraphRegex = new(
        @"<p\b[^>]*>(?<value>.*?)</p\s*>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex DetailPathRegex = new(
        @"^/games/details/(?<slug>\d+-[a-z0-9-]+)/?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly Uri _baseUri;
    private readonly HttpClient _http;
    private readonly Uri _launchBoxBaseUri;
    private readonly HttpClient _launchBoxHttp;
    private readonly SemaphoreSlim _launchBoxCacheGate = new(1, 1);
    private readonly Dictionary<string, IReadOnlyDictionary<AssetType, Uri>> _launchBoxImageCache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _launchBoxImageCacheOrder = new();
    private const int MaxLaunchBoxImageCacheEntries = 128;

    public OriginalXboxArtworkClient(
        Uri? baseUri = null,
        HttpMessageHandler? handler = null,
        TimeSpan? timeout = null,
        Uri? launchBoxBaseUri = null,
        HttpMessageHandler? launchBoxHandler = null)
    {
        _baseUri = new Uri((baseUri?.ToString() ?? ProductionBase).TrimEnd('/') + "/");
        _http = ProviderHttpClient.Create(
            "MobCat Original Xbox artwork",
            timeout ?? TimeSpan.FromSeconds(15),
            handler);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Aurorix/0.9");

        _launchBoxBaseUri = new Uri((launchBoxBaseUri?.ToString() ?? LaunchBoxBase).TrimEnd('/') + "/");
        if (!string.IsNullOrEmpty(_launchBoxBaseUri.UserInfo) ||
            (!_launchBoxBaseUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
             !_launchBoxBaseUri.IsLoopback) ||
            (!_launchBoxBaseUri.IsDefaultPort && !_launchBoxBaseUri.IsLoopback))
            throw new ArgumentException("The LaunchBox database endpoint must use HTTPS or a local test endpoint.", nameof(launchBoxBaseUri));

        _launchBoxHttp = ProviderHttpClient.Create(
            "LaunchBox Games Database",
            timeout ?? TimeSpan.FromSeconds(20),
            launchBoxHandler);
        _launchBoxHttp.DefaultRequestHeaders.UserAgent.ParseAdd("Aurorix/0.9");
        _launchBoxHttp.DefaultRequestHeaders.Accept.ParseAdd("text/html");
    }

    public Task<byte[]?> DownloadArtworkAsync(
        string titleId,
        AssetType type,
        CancellationToken cancellationToken = default) =>
        DownloadArtworkAsync(titleId, type, null, null, cancellationToken);

    public async Task<byte[]?> DownloadArtworkAsync(
        string titleId,
        AssetType type,
        string? gameName,
        IEnumerable<string>? titleAliases = null,
        CancellationToken cancellationToken = default)
    {
        string id = NormalizeTitleId(titleId);
        if (type is not (AssetType.Icon or AssetType.Background or AssetType.Banner))
            throw new ArgumentOutOfRangeException(nameof(type), type, "Original Xbox artwork supports Icon, Background and Banner slots only.");

        // MobCat remains the primary Title ID keyed source for icons and backgrounds.
        // LaunchBox supplies native Banners and can fill Icon/Background entries missing from MobCat.
        if (type != AssetType.Banner)
        {
            string relativePath = type switch
            {
                AssetType.Icon => $"icon/{id[..4]}/{id}.png",
                AssetType.Background => $"background/{id[..4]}/{id}.jpg",
                _ => throw new ArgumentOutOfRangeException(nameof(type))
            };

            try
            {
                byte[]? archived = await DownloadMobCatImageAsync(relativePath, cancellationToken);
                if (archived is not null)
                    return archived;
            }
            catch (Exception ex) when (
                ex is HttpRequestException or IOException or InvalidDataException ||
                ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                if (string.IsNullOrWhiteSpace(gameName))
                    throw;
            }
        }

        if (string.IsNullOrWhiteSpace(gameName))
            return null;

        IReadOnlyList<string> aliases = (titleAliases ?? Array.Empty<string>())
            .Prepend(gameName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .DistinctBy(NormalizeGameTitle, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        IReadOnlyDictionary<AssetType, Uri> images = await GetLaunchBoxImagesAsync(aliases, cancellationToken);
        if (!images.TryGetValue(type, out Uri? imageUri))
            return null;

        return await DownloadLaunchBoxImageAsync(imageUri, cancellationToken);
    }

    public async Task<OriginalXboxScreenshotBatch> DownloadScreenshotsAsync(
        string titleId,
        int maxScreenshots = 20,
        CancellationToken cancellationToken = default)
    {
        string id = NormalizeTitleId(titleId);
        if (maxScreenshots is < 1 or > 20)
            throw new ArgumentOutOfRangeException(nameof(maxScreenshots), "Original Xbox screenshot limits must be between 1 and 20.");

        var images = new List<byte[]>();
        int missing = 0;
        int invalid = 0;
        int failed = 0;
        int consecutiveMissing = 0;

        for (int index = 1; index <= maxScreenshots; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = $"screenshot/{id[..4]}/{id}/{index}.jpg";
            try
            {
                byte[]? bytes = await DownloadMobCatImageAsync(path, cancellationToken);
                if (bytes is null)
                {
                    missing++;
                    consecutiveMissing++;
                    if (consecutiveMissing >= 2)
                        break;
                    continue;
                }

                consecutiveMissing = 0;
                images.Add(bytes);
            }
            catch (InvalidDataException)
            {
                invalid++;
                consecutiveMissing = 0;
            }
            catch (HttpRequestException)
            {
                failed++;
                consecutiveMissing = 0;
            }
            catch (ArgumentException)
            {
                invalid++;
                consecutiveMissing = 0;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                failed++;
                consecutiveMissing = 0;
            }
        }

        return new OriginalXboxScreenshotBatch(images, missing, invalid, failed);
    }

    private async Task<byte[]?> DownloadMobCatImageAsync(string relativePath, CancellationToken cancellationToken)
    {
        string[] segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(segment => segment is "." or ".." ||
            segment.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '-' or '_'))))
            throw new ArgumentException("The Original Xbox artwork path contains invalid characters.", nameof(relativePath));

        var uri = new Uri(_baseUri, string.Join('/', segments));
        if (!string.Equals(uri.Host, _baseUri.Host, StringComparison.OrdinalIgnoreCase) ||
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) && !_baseUri.IsLoopback ||
            !uri.IsDefaultPort && !_baseUri.IsLoopback)
            throw new InvalidDataException("The Original Xbox artwork URL is outside the configured trusted archive.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_http.Timeout);
        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            return null;

        if ((int)response.StatusCode is >= 300 and < 400)
            throw new HttpRequestException("The Original Xbox artwork archive returned a redirect. Redirects are not followed for archive image downloads.");

        response.EnsureSuccessStatusCode();
        return await ReadAndValidateImageAsync(
            response.Content,
            timeout.Token,
            "MobCat Original Xbox artwork",
            response.RequestMessage?.RequestUri ?? uri);
    }

    private async Task<IReadOnlyDictionary<AssetType, Uri>> GetLaunchBoxImagesAsync(
        IReadOnlyList<string> titleAliases,
        CancellationToken cancellationToken)
    {
        string cacheKey = string.Join("|", titleAliases.Select(NormalizeGameTitle));
        await _launchBoxCacheGate.WaitAsync(cancellationToken);
        try
        {
            if (_launchBoxImageCache.TryGetValue(cacheKey, out IReadOnlyDictionary<AssetType, Uri>? cached))
            {
                ArtworkNetworkDiagnostics.Current?.CacheHit(
                    "LaunchBox Games Database", cacheKey);
                return cached;
            }

            ArtworkNetworkDiagnostics.Current?.CacheMiss(
                "LaunchBox Games Database", cacheKey);

            // Search independent exact-title aliases concurrently, but cap this provider at
            // three active alias searches. Each alias keeps its own ordered detail-page
            // traversal. Results are merged in the original alias order so the most specific
            // title continues to win when multiple aliases return different artwork.
            const int maxConcurrentAliasSearches = 3;
            using var aliasThrottle = new SemaphoreSlim(maxConcurrentAliasSearches, maxConcurrentAliasSearches);
            var aliasResults = new IReadOnlyDictionary<AssetType, Uri>[titleAliases.Count];
            int successfulAliasRequests = 0;
            Exception? firstAliasFailure = null;

            Task[] aliasTasks = titleAliases.Select(async (title, index) =>
            {
                await aliasThrottle.WaitAsync(cancellationToken);
                try
                {
                    var discoveredForAlias = new Dictionary<AssetType, Uri>();
                    string? searchHtml = await DownloadLaunchBoxPageAsync(
                        BuildLaunchBoxSearchUri(title), cancellationToken);
                    Interlocked.Increment(ref successfulAliasRequests);

                    if (searchHtml is not null)
                    {
                        IReadOnlyList<Uri> detailPages = FindExactOriginalXboxGamePages(searchHtml, title);
                        foreach (Uri detailPage in detailPages)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            string imagesPath = detailPage.AbsolutePath.Replace(
                                "/games/details/", "/games/images/", StringComparison.OrdinalIgnoreCase);
                            string? imagesHtml = await DownloadLaunchBoxPageAsync(
                                new Uri(_launchBoxBaseUri, imagesPath), cancellationToken);
                            Interlocked.Increment(ref successfulAliasRequests);
                            if (imagesHtml is null)
                                continue;

                            foreach ((AssetType type, Uri imageUri) in FindLaunchBoxArtwork(imagesHtml, title))
                                discoveredForAlias.TryAdd(type, imageUri);

                            if (discoveredForAlias.Count == 3)
                                break;
                        }
                    }

                    aliasResults[index] = discoveredForAlias;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (
                    ex is HttpRequestException or TimeoutException or TaskCanceledException or IOException or InvalidDataException)
                {
                    Interlocked.CompareExchange(ref firstAliasFailure, ex, null);
                    ArtworkNetworkDiagnostics.Current?.Record("LaunchBoxAliasSearchFailed", new
                    {
                        titleAlias = title,
                        failureReason = ArtworkNetworkDiagnostics.SafeFailureMessage(ex)
                    });
                    aliasResults[index] = new Dictionary<AssetType, Uri>();
                }
                finally
                {
                    aliasThrottle.Release();
                }
            }).ToArray();

            await Task.WhenAll(aliasTasks);
            if (successfulAliasRequests == 0 && firstAliasFailure is not null)
                throw new HttpRequestException(
                    "LaunchBox artwork lookup failed for every exact Original Xbox title alias.",
                    firstAliasFailure);

            var discovered = new Dictionary<AssetType, Uri>();
            foreach (IReadOnlyDictionary<AssetType, Uri> aliasResult in aliasResults)
            {
                foreach ((AssetType type, Uri imageUri) in aliasResult)
                    discovered.TryAdd(type, imageUri);
                if (discovered.Count == 3)
                    break;
            }

            if (!_launchBoxImageCache.ContainsKey(cacheKey))
            {
                while (_launchBoxImageCache.Count >= MaxLaunchBoxImageCacheEntries)
                {
                    string oldestKey = _launchBoxImageCacheOrder.Dequeue();
                    _launchBoxImageCache.Remove(oldestKey);
                }

                _launchBoxImageCacheOrder.Enqueue(cacheKey);
            }

            _launchBoxImageCache[cacheKey] = discovered;
            return discovered;
        }
        finally
        {
            _launchBoxCacheGate.Release();
        }
    }

    private Uri BuildLaunchBoxSearchUri(string title)
    {
        string pathTitle = Uri.EscapeDataString(title);
        string searchText = Uri.EscapeDataString($"{title} platform: Microsoft Xbox");
        return new Uri(_launchBoxBaseUri,
            $"games/results/{pathTitle}?platform=Microsoft%20Xbox&searchText={searchText}");
    }

    private IReadOnlyList<Uri> FindExactOriginalXboxGamePages(string html, string requestedTitle)
    {
        string target = NormalizeGameTitle(requestedTitle);
        var matches = new List<Uri>();
        foreach (Match anchor in AnchorRegex.Matches(html))
        {
            string attributes = anchor.Groups["attributes"].Value;
            string? cssClass = GetHtmlAttribute(attributes, "class");
            if (cssClass is null ||
                !cssClass.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Contains("list-item", StringComparer.OrdinalIgnoreCase))
                continue;

            string? href = GetHtmlAttribute(attributes, "href");
            if (href is null || !Uri.TryCreate(_launchBoxBaseUri, WebUtility.HtmlDecode(href), out Uri? detailUri) ||
                !IsTrustedLaunchBoxPageUri(detailUri))
                continue;

            Match detailPath = DetailPathRegex.Match(detailUri.AbsolutePath);
            if (!detailPath.Success)
                continue;

            string inner = anchor.Groups["inner"].Value;
            Match titleMatch = TitleHeadingRegex.Match(inner);
            Match platformMatch = PlatformParagraphRegex.Match(inner);
            if (!titleMatch.Success || !platformMatch.Success)
                continue;

            string resultTitle = NormalizeGameTitle(StripHtml(titleMatch.Groups["value"].Value));
            string resultPlatform = StripHtml(platformMatch.Groups["value"].Value).Trim();
            if (!resultTitle.Equals(target, StringComparison.OrdinalIgnoreCase) ||
                !resultPlatform.Equals("Microsoft Xbox", StringComparison.OrdinalIgnoreCase))
                continue;

            matches.Add(new Uri(_launchBoxBaseUri, $"/games/details/{detailPath.Groups["slug"].Value}"));
        }

        return matches;
    }

    private IReadOnlyDictionary<AssetType, Uri> FindLaunchBoxArtwork(string html, string gameTitle)
    {
        var result = new Dictionary<AssetType, Uri>();
        foreach (Match anchor in AnchorRegex.Matches(html))
        {
            string attributes = anchor.Groups["attributes"].Value;
            string? dataTitle = GetHtmlAttribute(attributes, "data-title");
            if (string.IsNullOrWhiteSpace(dataTitle))
                continue;

            string decodedTitle = WebUtility.HtmlDecode(dataTitle).Trim();
            string expectedPrefix = gameTitle.Trim() + " - ";
            if (!decodedTitle.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
                continue;

            string combined = attributes + " " + anchor.Groups["inner"].Value;
            int? imageTypeId = GetImageTypeId(combined);
            AssetType? type = imageTypeId switch
            {
                73 => AssetType.Icon,
                6 => AssetType.Banner,
                4 => AssetType.Background,
                _ => null
            };
            if (type is null || result.ContainsKey(type.Value))
                continue;

            string suffix = type.Value switch
            {
                AssetType.Icon => " - Icon Image",
                AssetType.Banner => " - Banner Image",
                AssetType.Background => " - Fanart - Background Image",
                _ => ""
            };
            if (!decodedTitle.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                continue;

            string imageTitle = decodedTitle[..^suffix.Length];
            if (!NormalizeGameTitle(imageTitle).Equals(
                    NormalizeGameTitle(gameTitle), StringComparison.OrdinalIgnoreCase))
                continue;

            string? href = GetHtmlAttribute(attributes, "href");
            if (href is null || !Uri.TryCreate(LaunchBoxImageBase(), WebUtility.HtmlDecode(href), out Uri? imageUri) ||
                !IsTrustedLaunchBoxImageUri(imageUri))
                continue;

            result[type.Value] = imageUri;
        }

        return result;
    }

    private async Task<string?> DownloadLaunchBoxPageAsync(Uri uri, CancellationToken cancellationToken)
    {
        if (!IsTrustedLaunchBoxPageUri(uri))
            throw new InvalidDataException("LaunchBox returned an unexpected page URL.");

        byte[]? bytes = await SendLaunchBoxRequestAsync(uri, image: false, cancellationToken);
        return bytes is null ? null : Encoding.UTF8.GetString(bytes);
    }

    private async Task<byte[]?> DownloadLaunchBoxImageAsync(Uri uri, CancellationToken cancellationToken)
    {
        if (!IsTrustedLaunchBoxImageUri(uri))
            throw new InvalidDataException("LaunchBox returned an image URL outside its trusted image host.");

        byte[]? bytes = await SendLaunchBoxRequestAsync(uri, image: true, cancellationToken);
        if (bytes is null)
            return null;

        try
        {
            await Task.Run(() =>
            {
                using var decoded = ImageIO.LoadBitmap(bytes);
                if (decoded.Width <= 0 || decoded.Height <= 0)
                    throw new InvalidDataException("The LaunchBox image has empty dimensions.");
            }, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException("The LaunchBox response did not decode to a valid image.", ex);
        }

        return bytes;
    }

    private async Task<byte[]?> SendLaunchBoxRequestAsync(
        Uri initialUri,
        bool image,
        CancellationToken cancellationToken)
    {
        Uri current = initialUri;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_launchBoxHttp.Timeout);

        for (int redirectCount = 0; redirectCount <= 2; redirectCount++)
        {
            if (image ? !IsTrustedLaunchBoxImageUri(current) : !IsTrustedLaunchBoxPageUri(current))
                throw new InvalidDataException("The LaunchBox request attempted to leave its trusted host.");

            using var response = await _launchBoxHttp.GetAsync(
                current, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                return null;

            if ((int)response.StatusCode is >= 300 and < 400)
            {
                if (redirectCount == 2 || response.Headers.Location is null)
                    throw new HttpRequestException("The LaunchBox server returned too many redirects or an empty redirect target.");

                current = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(current, response.Headers.Location);
                continue;
            }

            response.EnsureSuccessStatusCode();
            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (image)
            {
                if (!string.IsNullOrWhiteSpace(mediaType) &&
                    !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
                    !mediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"LaunchBox returned '{mediaType}' instead of an image.");
                return await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
                    "LaunchBox Games Database",
                    response.RequestMessage?.RequestUri ?? current,
                    response.Content,
                    HttpContentReader.MaxArtworkResponseBytes,
                    timeout.Token,
                    "LaunchBox artwork image");
            }

            if (!string.IsNullOrWhiteSpace(mediaType) &&
                !mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) &&
                !mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"LaunchBox returned '{mediaType}' instead of an HTML game page.");

            return await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
                "LaunchBox Games Database",
                response.RequestMessage?.RequestUri ?? current,
                response.Content,
                MaxLaunchBoxPageBytes,
                timeout.Token,
                "LaunchBox search or artwork HTML");
        }

        throw new HttpRequestException("The LaunchBox request did not complete.");
    }

    private static async Task<byte[]> ReadAndValidateImageAsync(
        HttpContent content,
        CancellationToken cancellationToken,
        string providerName,
        Uri? responseUri = null)
    {
        string? mediaType = content.Headers.ContentType?.MediaType;
        if (!string.IsNullOrWhiteSpace(mediaType) &&
            !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
            !mediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{providerName} returned '{mediaType}', not an image.");

        byte[] bytes = await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
            providerName,
            responseUri,
            content,
            HttpContentReader.MaxArtworkResponseBytes,
            cancellationToken,
            "Original Xbox artwork image");
        try
        {
            await Task.Run(() =>
            {
                using var decoded = ImageIO.LoadBitmap(bytes);
                if (decoded.Width <= 0 || decoded.Height <= 0)
                    throw new InvalidDataException($"{providerName} returned an image with empty dimensions.");
            }, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException($"{providerName} returned data that is not a valid image.", ex);
        }

        return bytes;
    }

    private bool IsTrustedLaunchBoxPageUri(Uri uri) =>
        string.Equals(uri.Host, _launchBoxBaseUri.Host, StringComparison.OrdinalIgnoreCase) &&
        uri.Port == _launchBoxBaseUri.Port &&
        string.IsNullOrEmpty(uri.UserInfo) &&
        (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
         _launchBoxBaseUri.IsLoopback && uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase));

    private bool IsTrustedLaunchBoxImageUri(Uri uri) =>
        (string.Equals(uri.Host, LaunchBoxImageHost, StringComparison.OrdinalIgnoreCase) &&
         uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
         uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo)) ||
        (_launchBoxBaseUri.IsLoopback &&
         string.Equals(uri.Host, _launchBoxBaseUri.Host, StringComparison.OrdinalIgnoreCase) &&
         uri.Port == _launchBoxBaseUri.Port &&
         uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
         string.IsNullOrEmpty(uri.UserInfo));

    private Uri LaunchBoxImageBase() =>
        _launchBoxBaseUri.IsLoopback ? _launchBoxBaseUri : new Uri($"https://{LaunchBoxImageHost}/");

    private static string? GetHtmlAttribute(string attributes, string name)
    {
        var regex = new Regex(
            @"\b" + Regex.Escape(name) + @"\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)')",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        Match match = regex.Match(attributes);
        return match.Success ? WebUtility.HtmlDecode(match.Groups["value"].Value) : null;
    }

    private static int? GetImageTypeId(string html)
    {
        Match match = Regex.Match(html,
            @"data-imagetypeid\s*=\s*['""](?<value>\d+)['""]",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return match.Success && int.TryParse(match.Groups["value"].Value, out int value) ? value : null;
    }

    private static string StripHtml(string value) =>
        WebUtility.HtmlDecode(Regex.Replace(value, "<[^>]*>", " ")).Trim();

    private static string NormalizeGameTitle(string value) =>
        Regex.Replace(WebUtility.HtmlDecode(value), @"[^\p{L}\p{Nd}]", "")
            .ToUpperInvariant();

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

    public void Dispose()
    {
        _http.Dispose();
        _launchBoxHttp.Dispose();
        _launchBoxCacheGate.Dispose();
    }
}
