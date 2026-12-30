using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Threading;
using AuroraAssetTool.AssetFormat;

namespace AuroraAssetTool.Forms;

internal enum ArtworkPlatform
{
    Xbox360,
    OriginalXbox,
}

internal sealed record ArtworkGameMatch(
    ArtworkPlatform Platform,
    string DisplayName,
    IReadOnlyList<string>? AlternateNames = null,
    string? ProviderTitleId = null,
    X360DbGameInfo? Xbox360Info = null);

internal sealed record ArtworkGameResolution(
    ArtworkGameMatch? Match,
    ArtworkGameMatch? Xbox360Candidate,
    ArtworkGameMatch? OriginalXboxCandidate,
    string? StatusMessage)
{
    public bool RequiresPlatformChoice =>
        Xbox360Candidate is not null && OriginalXboxCandidate is not null;
}

internal sealed record ArtworkSlotResult(
    string Label,
    int SavedFolders,
    int TargetFolders,
    int SkippedFolders,
    string Source,
    string? Error)
{
    public bool Succeeded =>
        Error is null && TargetFolders > 0 && SavedFolders + SkippedFolders == TargetFolders;
}

internal sealed record ScreenshotProviderDownloadResult(
    IReadOnlyList<byte[]> Images,
    string Source,
    int InvalidImages,
    int? PrimaryGalleryCount,
    string? PrimaryProviderIssue,
    int IgdbImagesDownloaded,
    bool IgdbSupplementAttempted,
    string? IgdbSupplementIssue,
    bool IgdbHasCredentials);

internal interface IOnlineArtworkProviderGateway
{
    Task<X360DbGameInfo?> GetXbox360GameInfoAsync(string titleId, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> GetOriginalXboxTitleNamesAsync(string titleId, CancellationToken cancellationToken);
    Task<IReadOnlyList<OriginalXboxTitleMatch>> FindOriginalXboxTitleIdsByNameAsync(string gameName, CancellationToken cancellationToken);
    Task<byte[]?> DownloadXbox360ArtworkAsync(string titleId, string type, X360DbGameInfo? cachedInfo, CancellationToken cancellationToken);
    Task<byte[]> DownloadXboxUnityIconAsync(string titleId, CancellationToken cancellationToken);
    Task<byte[]?> DownloadOriginalXboxArtworkAsync(string titleId, AssetType type, string? gameName, IReadOnlyList<string>? titleAliases, CancellationToken cancellationToken);
    Task<byte[]?> DownloadXbox360GalleryImageAsync(string imageUrl, CancellationToken cancellationToken);
    Task<OriginalXboxScreenshotBatch> DownloadOriginalXboxScreenshotsAsync(string titleId, int maxResults, CancellationToken cancellationToken);
    bool IgdbHasCredentials { get; }
    Task<List<IgdbScreenshot>> SearchIgdbScreenshotsAsync(string gameName, int maxResults, int platformId, IReadOnlyList<string> candidateNames, CancellationToken cancellationToken);
    Task<byte[]> DownloadIgdbImageAsync(string imageId, CancellationToken cancellationToken);
}

internal sealed class OnlineArtworkProviderGateway : IOnlineArtworkProviderGateway
{
    private readonly X360DbClient _x360Db;
    private readonly OriginalXboxMetadataClient _originalXbox;
    private readonly OriginalXboxArtworkClient _originalXboxArtwork;
    private readonly XboxUnityClient _xboxUnity;
    private readonly Func<IgdbClient> _getIgdbClient;

    public OnlineArtworkProviderGateway(
        X360DbClient x360Db,
        OriginalXboxMetadataClient originalXbox,
        OriginalXboxArtworkClient originalXboxArtwork,
        XboxUnityClient xboxUnity,
        Func<IgdbClient> getIgdbClient)
    {
        _x360Db = x360Db;
        _originalXbox = originalXbox;
        _originalXboxArtwork = originalXboxArtwork;
        _xboxUnity = xboxUnity;
        _getIgdbClient = getIgdbClient;
    }

    public Task<X360DbGameInfo?> GetXbox360GameInfoAsync(string titleId, CancellationToken cancellationToken) =>
        _x360Db.GetGameInfoAsync(titleId, cancellationToken);

    public Task<IReadOnlyList<string>> GetOriginalXboxTitleNamesAsync(string titleId, CancellationToken cancellationToken) =>
        _originalXbox.GetTitleNamesAsync(titleId, cancellationToken);

    public Task<IReadOnlyList<OriginalXboxTitleMatch>> FindOriginalXboxTitleIdsByNameAsync(string gameName, CancellationToken cancellationToken) =>
        _originalXbox.FindTitleIdsByNameAsync(gameName, cancellationToken);

    public Task<byte[]?> DownloadXbox360ArtworkAsync(string titleId, string type, X360DbGameInfo? cachedInfo, CancellationToken cancellationToken) =>
        _x360Db.DownloadArtworkAsync(titleId, type, cachedInfo, cancellationToken);

    public Task<byte[]> DownloadXboxUnityIconAsync(string titleId, CancellationToken cancellationToken) =>
        _xboxUnity.DownloadIconAsync(titleId, cancellationToken);

    public Task<byte[]?> DownloadOriginalXboxArtworkAsync(
        string titleId,
        AssetType type,
        string? gameName,
        IReadOnlyList<string>? titleAliases,
        CancellationToken cancellationToken) =>
        _originalXboxArtwork.DownloadArtworkAsync(titleId, type, gameName, titleAliases, cancellationToken);

    public Task<byte[]?> DownloadXbox360GalleryImageAsync(string imageUrl, CancellationToken cancellationToken) =>
        _x360Db.DownloadGalleryImageAsync(imageUrl, cancellationToken);

    public Task<OriginalXboxScreenshotBatch> DownloadOriginalXboxScreenshotsAsync(
        string titleId,
        int maxResults,
        CancellationToken cancellationToken) =>
        _originalXboxArtwork.DownloadScreenshotsAsync(titleId, maxResults, cancellationToken);

    public bool IgdbHasCredentials => _getIgdbClient().HasCredentials;

    public Task<List<IgdbScreenshot>> SearchIgdbScreenshotsAsync(
        string gameName,
        int maxResults,
        int platformId,
        IReadOnlyList<string> candidateNames,
        CancellationToken cancellationToken) =>
        _getIgdbClient().SearchScreenshotsAsync(
            gameName,
            maxResults,
            platformId,
            candidateNames,
            cancellationToken);

    public Task<byte[]> DownloadIgdbImageAsync(string imageId, CancellationToken cancellationToken) =>
        _getIgdbClient().DownloadImageAsync(imageId, cancellationToken: cancellationToken);
}

internal sealed class ArtworkGameResolver
{
    private readonly IOnlineArtworkProviderGateway _providers;

    public ArtworkGameResolver(IOnlineArtworkProviderGateway providers) => _providers = providers;

    public async Task<ArtworkGameResolution> ResolveAsync(
        string titleId,
        string? fallbackGameName = null,
        bool skipOriginalXboxLookup = false,
        CancellationToken cancellationToken = default)
    {
        X360DbGameInfo? xbox360 = null;
        IReadOnlyList<string> originalNames = Array.Empty<string>();
        string? originalXbox = null;
        Exception? xbox360Error = null;
        Exception? originalError = null;

        async Task LookupXbox360Async()
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                xbox360 = await _providers.GetXbox360GameInfoAsync(titleId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                xbox360Error = ex;
            }
        }

        async Task LookupOriginalXboxAsync()
        {
            if (skipOriginalXboxLookup)
                return;

            try
            {
                originalNames = await _providers.GetOriginalXboxTitleNamesAsync(titleId, cancellationToken);
                originalXbox = originalNames.FirstOrDefault();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                originalError = ex;
            }
        }

        await Task.WhenAll(LookupXbox360Async(), LookupOriginalXboxAsync());

        bool has360 = !string.IsNullOrWhiteSpace(xbox360?.TitleFull);
        bool hasOriginal = !string.IsNullOrWhiteSpace(originalXbox);

        if (has360 && hasOriginal)
        {
            var xbox360Candidate = new ArtworkGameMatch(
                ArtworkPlatform.Xbox360,
                xbox360!.TitleFull!,
                string.IsNullOrWhiteSpace(xbox360.TitleReduced) ? Array.Empty<string>() : new[] { xbox360.TitleReduced! },
                Xbox360Info: xbox360);
            var originalCandidate = new ArtworkGameMatch(
                ArtworkPlatform.OriginalXbox,
                originalXbox!,
                originalNames);
            return new ArtworkGameResolution(null, xbox360Candidate, originalCandidate, null);
        }

        if (has360)
        {
            return new ArtworkGameResolution(
                new ArtworkGameMatch(
                    ArtworkPlatform.Xbox360,
                    xbox360!.TitleFull!,
                    string.IsNullOrWhiteSpace(xbox360.TitleReduced) ? Array.Empty<string>() : new[] { xbox360.TitleReduced! },
                    Xbox360Info: xbox360),
                null,
                null,
                null);
        }

        if (hasOriginal)
        {
            return new ArtworkGameResolution(
                new ArtworkGameMatch(ArtworkPlatform.OriginalXbox, originalXbox!, originalNames),
                null,
                null,
                null);
        }

        string? selectedName = fallbackGameName;
        if (!string.IsNullOrWhiteSpace(selectedName))
        {
            string suffix = " (" + titleId + ")";
            if (selectedName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                selectedName = selectedName[..^suffix.Length];
        }

        if (!string.IsNullOrWhiteSpace(selectedName))
        {
            try
            {
                var nameMatches = await _providers.FindOriginalXboxTitleIdsByNameAsync(selectedName, cancellationToken);
                if (nameMatches.Count == 1)
                {
                    var fallback = nameMatches[0];
                    IReadOnlyList<string> aliases = await _providers.GetOriginalXboxTitleNamesAsync(fallback.TitleId, cancellationToken);
                    var match = new ArtworkGameMatch(
                        ArtworkPlatform.OriginalXbox,
                        aliases.FirstOrDefault() ?? fallback.Name,
                        aliases,
                        fallback.TitleId);
                    return new ArtworkGameResolution(
                        match,
                        null,
                        null,
                        "Title ID " + titleId + " was not indexed. Exact game-name match resolved to Original Xbox Title ID " + fallback.TitleId + ".");
                }

                if (nameMatches.Count > 1)
                {
                    return new ArtworkGameResolution(
                        null,
                        null,
                        null,
                        "Title ID " + titleId + " was not indexed. The exact name '" + selectedName +
                        "' matches multiple Original Xbox IDs: " +
                        string.Join(", ", nameMatches.Select(match => match.TitleId)) +
                        ". Select or verify the correct Title ID before downloading.");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new ArtworkGameResolution(
                    null,
                    null,
                    null,
                    "Title ID " + titleId + " was not indexed, and Original Xbox name lookup failed: " + ex.Message);
            }
        }

        if (xbox360Error is not null || originalError is not null)
        {
            string detail = string.Join(" | ", new[]
            {
                xbox360Error is null ? null : "x360db: " + xbox360Error.Message,
                originalError is null ? null : "MobCat: " + originalError.Message
            }.Where(value => value is not null));
            return new ArtworkGameResolution(null, null, null, "Platform lookup failed for " + titleId + ". " + detail);
        }

        return new ArtworkGameResolution(
            null,
            null,
            null,
            "Title ID " + titleId + " was not found in the Xbox 360 or Original Xbox title indexes. No artwork was requested.");
    }
}

internal sealed class ArtworkSlotDownloader
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ArtworkAssetFileLocks =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly IOnlineArtworkProviderGateway _providers;

    public ArtworkSlotDownloader(IOnlineArtworkProviderGateway providers) => _providers = providers;

    private static string ArtworkFileName(string titleId, AssetType type) => type switch
    {
        AssetType.Background => $"BK{titleId}.asset",
        AssetType.Icon or AssetType.Banner => $"GL{titleId}.asset",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Only Icon, Banner and Background can be downloaded here.")
    };

    private static string ArtworkLabel(AssetType type) => type switch
    {
        AssetType.Icon => "Icon",
        AssetType.Banner => "Banner",
        AssetType.Background => "Background",
        _ => type.ToString()
    };

    private static bool HasValidArtworkSlot(string path, AssetType type)
    {
        if (!File.Exists(path))
            return false;

        var asset = AssetFile.LoadOrCreatePreservingExisting(path);
        using var image = asset.GetImage(type);
        return image is not null;
    }


    public async Task<ArtworkSlotResult> DownloadAsync(
        string titleId,
        string providerTitleId,
        ArtworkPlatform platform,
        IReadOnlyList<string> folders,
        AssetType type,
        bool useCompression,
        string? providerGameName = null,
        IReadOnlyList<string>? alternateNames = null,
        X360DbGameInfo? cachedXbox360Info = null,
        CancellationToken cancellationToken = default)
    {
        string label = ArtworkLabel(type);
        string fileName = ArtworkFileName(titleId, type);
        var missingFolders = new List<string>();
        int skipped = 0;
        ArtworkNetworkOperation? operation = ArtworkNetworkDiagnostics.Current;

        foreach (string folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = Path.Combine(folder, fileName);
            try
            {
                bool hasValidArtwork = await Task.Run(
                    () => HasValidArtworkSlot(path, type),
                    cancellationToken);
                if (hasValidArtwork)
                {
                    skipped++;
                    operation?.LocalArtworkCacheHit(label);
                    continue;
                }

                missingFolders.Add(folder);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new ArtworkSlotResult(label, 0, folders.Count, skipped, "local cache",
                    $"Cannot verify the existing {label.ToLowerInvariant()} in {Path.GetFileName(folder)}: {ex.Message}");
            }
        }

        if (missingFolders.Count == 0)
            return new ArtworkSlotResult(label, 0, folders.Count, skipped, "local cache", null);

        ArtworkNetworkDiagnostics.Current?.Record("ArtworkDownloadStarted", new
        {
            titleId,
            providerTitleId,
            assetType = label,
            platform = platform.ToString(),
            targetFolders = missingFolders.Count
        });

        var downloadTimer = Stopwatch.StartNew();
        byte[]? bytes = null;
        string source = string.Empty;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (platform == ArtworkPlatform.Xbox360)
            {
                string providerType = type switch
                {
                    AssetType.Icon => "icon",
                    AssetType.Banner => "banner",
                    AssetType.Background => "background",
                    _ => throw new ArgumentOutOfRangeException(nameof(type))
                };

                Exception? x360DbFailure = null;
                try
                {
                    bytes = await _providers.DownloadXbox360ArtworkAsync(
                        providerTitleId,
                        providerType,
                        cachedXbox360Info,
                        cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    x360DbFailure = ex;
                }

                source = "x360db / Xbox Marketplace archive";
                if ((bytes is null || x360DbFailure is not null) && type == AssetType.Icon)
                {
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        bytes = await _providers.DownloadXboxUnityIconAsync(providerTitleId, cancellationToken);
                        source = "XboxUnity fallback";
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        string x360Detail = x360DbFailure is null
                            ? "x360db had no icon"
                            : $"x360db failed: {x360DbFailure.Message}";
                        downloadTimer.Stop();
                        operation?.Record("ArtworkDownloadFailed", new
                        {
                            provider = source,
                            assetType = label,
                            durationMilliseconds = downloadTimer.Elapsed.TotalMilliseconds,
                            reason = ArtworkNetworkDiagnostics.SafeFailureMessage(ex)
                        });
                        return new ArtworkSlotResult(label, 0, folders.Count, skipped, source,
                            $"{x360Detail}; XboxUnity fallback failed: {ex.Message}");
                    }
                }
                else if (x360DbFailure is not null)
                {
                    downloadTimer.Stop();
                    operation?.Record("ArtworkDownloadFailed", new
                    {
                        provider = source,
                        assetType = label,
                        durationMilliseconds = downloadTimer.Elapsed.TotalMilliseconds,
                        reason = ArtworkNetworkDiagnostics.SafeFailureMessage(x360DbFailure)
                    });
                    return new ArtworkSlotResult(label, 0, folders.Count, skipped, source,
                        $"x360db could not retrieve {label.ToLowerInvariant()}: {x360DbFailure.Message}");
                }
            }
            else
            {
                source = type == AssetType.Banner
                    ? "LaunchBox Games Database"
                    : "MobCat Original Xbox archive with LaunchBox fallback";
                bytes = await _providers.DownloadOriginalXboxArtworkAsync(
                    providerTitleId,
                    type,
                    providerGameName,
                    alternateNames,
                    cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            downloadTimer.Stop();
            operation?.Record("ArtworkDownloadFailed", new
            {
                provider = source,
                assetType = label,
                durationMilliseconds = downloadTimer.Elapsed.TotalMilliseconds,
                reason = ArtworkNetworkDiagnostics.SafeFailureMessage(ex)
            });
            return new ArtworkSlotResult(label, 0, folders.Count, skipped, source, ex.Message);
        }

        downloadTimer.Stop();
        operation?.Record(bytes is null ? "ArtworkDownloadCompletedEmpty" : "ArtworkDownloadCompleted", new
        {
            provider = source,
            assetType = label,
            durationMilliseconds = downloadTimer.Elapsed.TotalMilliseconds,
            responseBytes = bytes?.LongLength ?? 0
        });

        if (bytes is null)
        {
            string error = platform == ArtworkPlatform.OriginalXbox && type == AssetType.Banner
                ? "No exact-platform Original Xbox banner was found in the LaunchBox Games Database. No cover or disc scan was substituted."
                : $"No {label.ToLowerInvariant()} image is listed by the available {platform} artwork sources.";
            return new ArtworkSlotResult(label, 0, folders.Count, skipped, source, error);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var processingTimer = Stopwatch.StartNew();
        try
        {
            await Task.Run(() =>
            {
                using var decoded = ImageIO.LoadBitmap(bytes);
                if (decoded.Width <= 0 || decoded.Height <= 0)
                    throw new InvalidDataException("The provider response decoded to an empty image.");
            }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            processingTimer.Stop();
            operation?.Record("ArtworkImageProcessingFailed", new
            {
                assetType = label,
                durationMilliseconds = processingTimer.Elapsed.TotalMilliseconds,
                reason = ArtworkNetworkDiagnostics.SafeFailureMessage(ex)
            });
            return new ArtworkSlotResult(label, 0, folders.Count, skipped, source, ex.Message);
        }
        processingTimer.Stop();
        operation?.Record("ArtworkImageProcessingCompleted", new
        {
            assetType = label,
            durationMilliseconds = processingTimer.Elapsed.TotalMilliseconds,
            responseBytes = bytes.LongLength
        });

        int saved = 0;
        var failures = new List<string>();
        foreach (string folder in missingFolders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = Path.Combine(folder, fileName);
            SemaphoreSlim fileLock = ArtworkAssetFileLocks.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
            await fileLock.WaitAsync(cancellationToken);
            try
            {
                // Icon and Banner share GL{TitleId}.asset. The lock and second check prevent
                // parallel downloads from overwriting each other's newly-written image slot.
                bool alreadyWritten = await Task.Run(
                    () => HasValidArtworkSlot(path, type),
                    cancellationToken);
                if (alreadyWritten)
                {
                    skipped++;
                    operation?.LocalArtworkCacheHit(label);
                    operation?.Record("ArtworkLocalCacheHitAfterConcurrentWrite", new { assetType = label });
                    continue;
                }

                var writeTimer = Stopwatch.StartNew();
                await Task.Run(() =>
                {
                    var target = AssetFile.LoadOrCreatePreservingExisting(path);
                    using var image = ImageIO.LoadBitmap(bytes);
                    target.ReplaceImage(type, image, useCompression);
                    target.Save(path);
                }, cancellationToken);
                writeTimer.Stop();

                saved++;
                operation?.Record("ArtworkSavedToCache", new
                {
                    assetType = label,
                    assetFileName = fileName,
                    durationMilliseconds = writeTimer.Elapsed.TotalMilliseconds,
                    responseBytes = bytes.LongLength
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add($"{Path.GetFileName(folder)} ({ex.Message})");
            }
            finally
            {
                fileLock.Release();
            }
        }

        string? detail = failures.Count == 0
            ? null
            : $"Failed: {string.Join("; ", failures.Take(3))}";
        return new ArtworkSlotResult(label, saved, folders.Count, skipped, source, detail);
    }


}

internal sealed class ScreenshotProviderService
{
    private readonly IOnlineArtworkProviderGateway _providers;

    public ScreenshotProviderService(IOnlineArtworkProviderGateway providers) => _providers = providers;

    public async Task<ScreenshotProviderDownloadResult> DownloadAsync(
        string titleId,
        ArtworkGameMatch match,
        Action<string>? statusChanged,
        Action<string, int, int, int, string>? reportProgress,
        CancellationToken cancellationToken)
    {
        var images = new List<byte[]>();
        string source = "Primary screenshot provider";
        int invalidImages = 0;
        int? primaryGalleryCount = null;
        string? primaryProviderIssue = null;
        int igdbImagesDownloaded = 0;
        bool igdbSupplementAttempted = false;
        string? igdbSupplementIssue = null;

        void Report(string stage, int percent, int processed, int total, string detail) =>
            reportProgress?.Invoke(stage, percent, processed, total, detail);

        try
        {
            if (match.Platform == ArtworkPlatform.Xbox360)
            {
                source = "x360db Xbox Marketplace gallery";
                X360DbGameInfo? info = await _providers.GetXbox360GameInfoAsync(titleId, cancellationToken);
                var gallery = info?.Artwork?.Gallery ?? Array.Empty<string>();
                primaryGalleryCount = gallery.Count;
                string[] galleryUrls = gallery.Take(20).ToArray();
                statusChanged?.Invoke("Downloading Xbox 360 screenshots for " + match.DisplayName + " from x360db...");
                Report(
                    "Downloading screenshots",
                    8,
                    0,
                    galleryUrls.Length,
                    galleryUrls.Length == 0 ? "No x360db gallery images were listed." : "Downloading screenshots 0/" + galleryUrls.Length);

                using var downloadThrottle = new SemaphoreSlim(4, 4);
                int galleryDownloadsCompleted = 0;
                var galleryDownloads = galleryUrls.Select(async imageUrl =>
                {
                    bool entered = false;
                    try
                    {
                        await downloadThrottle.WaitAsync(cancellationToken);
                        entered = true;
                        cancellationToken.ThrowIfCancellationRequested();
                        byte[]? bytes = await Task.Run(
                            () => _providers.DownloadXbox360GalleryImageAsync(imageUrl, cancellationToken),
                            cancellationToken);
                        return (Bytes: bytes, Failed: false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        return (Bytes: (byte[]?)null, Failed: true);
                    }
                    finally
                    {
                        if (entered)
                            downloadThrottle.Release();
                        int completed = Interlocked.Increment(ref galleryDownloadsCompleted);
                        int percent = galleryUrls.Length == 0
                            ? 53
                            : 8 + (int)Math.Round(45d * completed / galleryUrls.Length);
                        Report(
                            "Downloading screenshots",
                            percent,
                            completed,
                            galleryUrls.Length,
                            "Downloading screenshots " + completed + "/" + galleryUrls.Length);
                    }
                }).ToArray();

                foreach (var result in await Task.WhenAll(galleryDownloads))
                {
                    if (result.Bytes is not null)
                        images.Add(result.Bytes);
                    if (result.Failed)
                        invalidImages++;
                }
            }
            else
            {
                source = "MobCat Original Xbox screenshot archive";
                statusChanged?.Invoke("Downloading Original Xbox screenshots for " + match.DisplayName + " from MobCat...");
                Report("Downloading screenshots", 8, 0, 0, "Downloading the Original Xbox screenshot archive...");
                var batch = await Task.Run(
                    () => _providers.DownloadOriginalXboxScreenshotsAsync(
                        match.ProviderTitleId ?? titleId,
                        20,
                        cancellationToken),
                    cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                images.AddRange(batch.Images);
                invalidImages += batch.InvalidImages + batch.FailedRequests;
                Report(
                    "Downloading screenshots",
                    53,
                    batch.Images.Count,
                    batch.Images.Count,
                    "Downloaded screenshots " + batch.Images.Count + "/" + batch.Images.Count);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            primaryProviderIssue = match.Platform + " primary screenshot provider failed: " + ex.Message;
        }

        bool igdbHasCredentials = _providers.IgdbHasCredentials;
        if (images.Count < 20 && igdbHasCredentials)
        {
            string gameName = match.DisplayName;
            if (string.IsNullOrWhiteSpace(gameName))
            {
                igdbSupplementIssue =
                    "The " + match.Platform + " title name could not be resolved for IGDB supplemental screenshots.";
            }
            else
            {
                igdbSupplementAttempted = true;
                statusChanged?.Invoke("Searching IGDB for additional " + match.Platform + " screenshots of " + gameName + "...");
                int platformId = match.Platform == ArtworkPlatform.Xbox360
                    ? IgdbClient.Xbox360PlatformId
                    : IgdbClient.OriginalXboxPlatformId;
                var candidateNames = new List<string> { gameName };
                if (match.AlternateNames is not null)
                    candidateNames.AddRange(match.AlternateNames);

                try
                {
                    var igdbResults = await _providers.SearchIgdbScreenshotsAsync(
                        gameName,
                        20,
                        platformId,
                        candidateNames,
                        cancellationToken);

                    using var igdbThrottle = new SemaphoreSlim(4, 4);
                    int igdbDownloadsCompleted = 0;
                    var igdbDownloads = igdbResults.Select(async shot =>
                    {
                        bool entered = false;
                        try
                        {
                            await igdbThrottle.WaitAsync(cancellationToken);
                            entered = true;
                            cancellationToken.ThrowIfCancellationRequested();
                            byte[] bytes = await _providers.DownloadIgdbImageAsync(shot.ImageId, cancellationToken);
                            return (Bytes: (byte[]?)bytes, Failed: false);
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception)
                        {
                            return (Bytes: (byte[]?)null, Failed: true);
                        }
                        finally
                        {
                            if (entered)
                                igdbThrottle.Release();
                            int completed = Interlocked.Increment(ref igdbDownloadsCompleted);
                            int percent = igdbResults.Count == 0
                                ? 68
                                : 53 + (int)Math.Round(15d * completed / igdbResults.Count);
                            Report(
                                "Downloading supplemental screenshots",
                                percent,
                                completed,
                                igdbResults.Count,
                                "Downloading supplemental screenshots " + completed + "/" + igdbResults.Count);
                        }
                    }).ToArray();

                    foreach (var result in await Task.WhenAll(igdbDownloads))
                    {
                        if (result.Bytes is not null)
                        {
                            images.Add(result.Bytes);
                            igdbImagesDownloaded++;
                        }
                        if (result.Failed)
                            invalidImages++;
                    }

                    if (igdbImagesDownloaded > 0)
                        source += " + IGDB supplemental screenshots";
                    else
                        igdbSupplementIssue = "IGDB returned no additional verified screenshots.";
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    igdbSupplementIssue = ex switch
                    {
                        HttpRequestException => "IGDB supplemental lookup failed. Check its credentials and connection.",
                        OperationCanceledException => "IGDB supplemental lookup timed out.",
                        _ => "IGDB supplemental lookup failed: " + ex.Message
                    };
                }
            }
        }

        return new ScreenshotProviderDownloadResult(
            images,
            source,
            invalidImages,
            primaryGalleryCount,
            primaryProviderIssue,
            igdbImagesDownloaded,
            igdbSupplementAttempted,
            igdbSupplementIssue,
            igdbHasCredentials);
    }
}
