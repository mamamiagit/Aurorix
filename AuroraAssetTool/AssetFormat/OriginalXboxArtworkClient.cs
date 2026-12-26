using System.Net;
using System.Net.Http;

namespace AuroraAssetTool.AssetFormat;

public sealed record OriginalXboxScreenshotBatch(
    IReadOnlyList<byte[]> Images,
    int MissingEntries,
    int InvalidImages,
    int FailedRequests = 0);

/// <summary>
/// Downloads artwork published in MobCat's Original Xbox Title ID archive. This provider is
/// intentionally separate from x360db and never searches Xbox 360 IDs by title name.
/// The archive has verified icon, background and screenshot paths for some games. It does not
/// publish a general banner asset, so Banner requests return null instead of substituting a cover.
/// </summary>
public sealed class OriginalXboxArtworkClient : IDisposable
{
    private const string ProductionBase = "https://raw.githubusercontent.com/MobCat/MobCats-original-xbox-game-list/main";
    private readonly Uri _baseUri;
    private readonly HttpClient _http;

    public OriginalXboxArtworkClient(
        Uri? baseUri = null,
        HttpMessageHandler? handler = null,
        TimeSpan? timeout = null)
    {
        _baseUri = new Uri((baseUri?.ToString() ?? ProductionBase).TrimEnd('/') + "/");
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(15),
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Aurorix/0.9");
    }

    public async Task<byte[]?> DownloadArtworkAsync(
        string titleId,
        AssetType type,
        CancellationToken cancellationToken = default)
    {
        string id = NormalizeTitleId(titleId);
        string? relativePath = type switch
        {
            AssetType.Icon => $"icon/{id[..4]}/{id}.png",
            AssetType.Background => $"background/{id[..4]}/{id}.jpg",
            AssetType.Banner => null,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Original Xbox artwork supports Icon, Background and Banner slots only.")
        };

        // MobCat does not publish an Original Xbox banner collection. Do not mislabel cover
        // scans, disc scans or XBE title icons as a banner.
        if (relativePath is null)
            return null;

        return await DownloadImageAsync(relativePath, cancellationToken);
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
                byte[]? bytes = await DownloadImageAsync(path, cancellationToken);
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

    private async Task<byte[]?> DownloadImageAsync(string relativePath, CancellationToken cancellationToken)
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
        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        if (!string.IsNullOrWhiteSpace(mediaType) &&
            !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
            !mediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The Original Xbox archive returned '{mediaType}', not an image.");

        byte[] bytes = await HttpContentReader.ReadLimitedAsync(
            response.Content, HttpContentReader.MaxArtworkResponseBytes, timeout.Token);
        try
        {
            using var decoded = ImageIO.LoadBitmap(bytes);
            if (decoded.Width <= 0 || decoded.Height <= 0)
                throw new InvalidDataException("The Original Xbox archive image has empty dimensions.");
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException("The Original Xbox archive response did not decode to a valid image.", ex);
        }
        return bytes;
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

    public void Dispose() => _http.Dispose();
}
