using System.Drawing;
using System.Net.Http;
using AuroraAssetTool.AssetFormat;
using AuroraAssetTool.Forms;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class OnlineArtworkWorkflowTests
{
    [Fact]
    public async Task ArtworkGameResolver_ReturnsBothPlatformCandidatesWithoutGuessing()
    {
        var providers = new FakeProviders
        {
            Xbox360Lookup = (_, _) => Task.FromResult<X360DbGameInfo?>(GameInfo("4D5307E6", "Halo 3")),
            OriginalXboxNames = (_, _) => Task.FromResult<IReadOnlyList<string>>(new[] { "Halo 2" })
        };
        var resolver = new ArtworkGameResolver(providers);

        ArtworkGameResolution result = await resolver.ResolveAsync("4D5307E6");

        Assert.True(result.RequiresPlatformChoice);
        Assert.Null(result.Match);
        Assert.Equal(ArtworkPlatform.Xbox360, result.Xbox360Candidate!.Platform);
        Assert.Equal("Halo 3", result.Xbox360Candidate.DisplayName);
        Assert.Equal(ArtworkPlatform.OriginalXbox, result.OriginalXboxCandidate!.Platform);
        Assert.Equal("Halo 2", result.OriginalXboxCandidate.DisplayName);
    }

    [Fact]
    public async Task ArtworkGameResolver_UsesOnlyOneExactOriginalXboxNameMatch()
    {
        int nameLookups = 0;
        var providers = new FakeProviders
        {
            Xbox360Lookup = (_, _) => Task.FromResult<X360DbGameInfo?>(null),
            OriginalXboxNames = (_, _) =>
            {
                nameLookups++;
                return Task.FromResult<IReadOnlyList<string>>(
                    nameLookups == 1 ? Array.Empty<string>() : new[] { "The Game", "The Game (Europe)" });
            },
            OriginalXboxNameMatches = (name, _) =>
            {
                Assert.Equal("The Game", name);
                return Task.FromResult<IReadOnlyList<OriginalXboxTitleMatch>>(
                    new[] { new OriginalXboxTitleMatch("12345678", "The Game") });
            }
        };
        var resolver = new ArtworkGameResolver(providers);

        ArtworkGameResolution result = await resolver.ResolveAsync("4D5307E6", "The Game (4D5307E6)");

        Assert.NotNull(result.Match);
        Assert.Equal(ArtworkPlatform.OriginalXbox, result.Match!.Platform);
        Assert.Equal("12345678", result.Match.ProviderTitleId);
        Assert.Equal("The Game", result.Match.DisplayName);
        Assert.Equal(new[] { "The Game", "The Game (Europe)" }, result.Match.AlternateNames);
        Assert.Contains("Exact game-name match resolved", result.StatusMessage);
    }

    [Fact]
    public async Task ArtworkGameResolver_RejectsMultipleExactNameMatches()
    {
        var providers = new FakeProviders
        {
            Xbox360Lookup = (_, _) => Task.FromResult<X360DbGameInfo?>(null),
            OriginalXboxNames = (_, _) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()),
            OriginalXboxNameMatches = (_, _) => Task.FromResult<IReadOnlyList<OriginalXboxTitleMatch>>(
                new[]
                {
                    new OriginalXboxTitleMatch("12345678", "The Game"),
                    new OriginalXboxTitleMatch("87654321", "The Game")
                })
        };
        var resolver = new ArtworkGameResolver(providers);

        ArtworkGameResolution result = await resolver.ResolveAsync("4D5307E6", "The Game");

        Assert.Null(result.Match);
        Assert.Contains("matches multiple Original Xbox IDs", result.StatusMessage);
    }

    [Fact]
    public async Task ArtworkGameResolver_UsesTheAvailableProviderWhenTheOtherLookupFails()
    {
        var providers = new FakeProviders
        {
            Xbox360Lookup = (_, _) => throw new HttpRequestException("x360db unavailable"),
            OriginalXboxNames = (_, _) => Task.FromResult<IReadOnlyList<string>>(new[] { "Fable" })
        };
        var resolver = new ArtworkGameResolver(providers);

        ArtworkGameResolution result = await resolver.ResolveAsync("4D5307E6");

        Assert.Equal(ArtworkPlatform.OriginalXbox, result.Match!.Platform);
        Assert.Equal("Fable", result.Match.DisplayName);
    }

    [Fact]
    public async Task ArtworkGameResolver_PropagatesCallerCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var providers = new FakeProviders();
        var resolver = new ArtworkGameResolver(providers);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => resolver.ResolveAsync("4D5307E6", cancellationToken: cancellation.Token));
    }

    [Fact]
    public async Task ArtworkSlotDownloader_WritesEveryMissingMatchingInstall()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
            byte[] png = CreatePng(Color.CornflowerBlue);
            var providers = new FakeProviders
            {
                OriginalXboxArtwork = (_, _, _, _, _) => Task.FromResult<byte[]?>(png)
            };
            var downloader = new ArtworkSlotDownloader(providers);

            ArtworkSlotResult result = await downloader.DownloadAsync(
                "4D5307E6",
                "4D5307E6",
                ArtworkPlatform.OriginalXbox,
                new[] { first, second },
                AssetType.Icon,
                useCompression: false,
                providerGameName: "Fable");

            Assert.True(result.Succeeded);
            Assert.Equal(2, result.SavedFolders);
            Assert.Equal(2, result.TargetFolders);
            Assert.Equal(0, result.SkippedFolders);
            Assert.True(HasImage(Path.Combine(first, "GL4D5307E6.asset"), AssetType.Icon));
            Assert.True(HasImage(Path.Combine(second, "GL4D5307E6.asset"), AssetType.Icon));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ArtworkSlotDownloader_SkipsExistingValidArtworkWithoutProviderRequest()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string path = Path.Combine(root, "GL4D5307E6.asset");
            var asset = AssetFile.LoadOrCreatePreservingExisting(path);
            using (var bitmap = new Bitmap(2, 2))
            {
                using Graphics graphics = Graphics.FromImage(bitmap);
                graphics.Clear(Color.DarkOrange);
                asset.ReplaceImage(AssetType.Icon, bitmap, false);
            }
            asset.Save(path);

            int providerCalls = 0;
            var providers = new FakeProviders
            {
                OriginalXboxArtwork = (_, _, _, _, _) =>
                {
                    providerCalls++;
                    throw new InvalidOperationException("The existing slot should have skipped the provider.");
                }
            };
            var downloader = new ArtworkSlotDownloader(providers);

            ArtworkSlotResult result = await downloader.DownloadAsync(
                "4D5307E6",
                "4D5307E6",
                ArtworkPlatform.OriginalXbox,
                new[] { root },
                AssetType.Icon,
                useCompression: false);

            Assert.True(result.Succeeded);
            Assert.Equal(0, result.SavedFolders);
            Assert.Equal(1, result.SkippedFolders);
            Assert.Equal(0, providerCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ArtworkSlotDownloader_ConcurrentIconAndBannerWritesPreserveBothSharedAssetSlots()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            byte[] icon = CreatePng(Color.MediumSeaGreen);
            byte[] banner = CreatePng(Color.MediumVioletRed);
            var providers = new FakeProviders
            {
                OriginalXboxArtwork = (_, type, _, _, _) =>
                    Task.FromResult<byte[]?>(type == AssetType.Icon ? icon : banner)
            };
            var downloader = new ArtworkSlotDownloader(providers);

            ArtworkSlotResult[] results = await Task.WhenAll(
                downloader.DownloadAsync(
                    "4D5307E6", "4D5307E6", ArtworkPlatform.OriginalXbox,
                    new[] { root }, AssetType.Icon, useCompression: false),
                downloader.DownloadAsync(
                    "4D5307E6", "4D5307E6", ArtworkPlatform.OriginalXbox,
                    new[] { root }, AssetType.Banner, useCompression: false));

            Assert.All(results, result => Assert.True(result.Succeeded));
            string path = Path.Combine(root, "GL4D5307E6.asset");
            Assert.True(HasImage(path, AssetType.Icon));
            Assert.True(HasImage(path, AssetType.Banner));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ArtworkSlotDownloader_PropagatesCancellationBeforeProviderOrFileWrites()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var providers = new FakeProviders();
            var downloader = new ArtworkSlotDownloader(providers);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                downloader.DownloadAsync(
                    "4D5307E6", "4D5307E6", ArtworkPlatform.OriginalXbox,
                    new[] { root }, AssetType.Icon, useCompression: false,
                    cancellationToken: cancellation.Token));
            Assert.Empty(Directory.GetFiles(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ArtworkSlotDownloader_UsesXboxUnityFallbackWhenXbox360IconIsMissing()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            byte[] fallbackIcon = CreatePng(Color.SteelBlue);
            var providers = new FakeProviders
            {
                Xbox360Artwork = (_, _, _, _) => Task.FromResult<byte[]?>(null),
                XboxUnityIcon = (_, _) => Task.FromResult(fallbackIcon)
            };
            var downloader = new ArtworkSlotDownloader(providers);

            ArtworkSlotResult result = await downloader.DownloadAsync(
                "4D5307E6",
                "4D5307E6",
                ArtworkPlatform.Xbox360,
                new[] { root },
                AssetType.Icon,
                useCompression: false);

            Assert.True(result.Succeeded);
            Assert.Equal("XboxUnity fallback", result.Source);
            Assert.True(HasImage(Path.Combine(root, "GL4D5307E6.asset"), AssetType.Icon));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScreenshotProviderService_ReportsPrimaryProviderFailureWithoutSupplementalLookup()
    {
        var providers = new FakeProviders
        {
            Xbox360Lookup = (_, _) => throw new HttpRequestException("x360db unavailable")
        };
        var service = new ScreenshotProviderService(providers);

        ScreenshotProviderDownloadResult result = await service.DownloadAsync(
            "4D5307E6",
            new ArtworkGameMatch(ArtworkPlatform.Xbox360, "Halo 3"),
            null,
            null,
            CancellationToken.None);

        Assert.Empty(result.Images);
        Assert.Contains("primary screenshot provider failed", result.PrimaryProviderIssue);
        Assert.Contains("x360db unavailable", result.PrimaryProviderIssue);
    }

    [Fact]
    public async Task ScreenshotProviderService_PreservesGalleryOrderAndReportsIndividualFailures()
    {
        var providers = new FakeProviders
        {
            Xbox360Lookup = (_, _) => Task.FromResult<X360DbGameInfo?>(
                GameInfo("4D5307E6", "Halo 3", new[] { "first", "broken", "third" })),
            Xbox360GalleryImage = (url, _) => url == "broken"
                ? throw new HttpRequestException("image unavailable")
                : Task.FromResult<byte[]?>(new[] { (byte)(url == "first" ? 1 : 3) })
        };
        var service = new ScreenshotProviderService(providers);

        ScreenshotProviderDownloadResult result = await service.DownloadAsync(
            "4D5307E6",
            new ArtworkGameMatch(ArtworkPlatform.Xbox360, "Halo 3"),
            null,
            null,
            CancellationToken.None);

        Assert.Equal(2, result.Images.Count);
        Assert.Equal(new byte[] { 1 }, result.Images[0]);
        Assert.Equal(new byte[] { 3 }, result.Images[1]);
        Assert.Equal(1, result.InvalidImages);
        Assert.Equal(3, result.PrimaryGalleryCount);
    }

    [Fact]
    public async Task ScreenshotProviderService_ContinuesWhenGalleryImageProviderTimesOutIndependently()
    {
        var providers = new FakeProviders
        {
            Xbox360Lookup = (_, _) => Task.FromResult<X360DbGameInfo?>(
                GameInfo("4D5307E6", "Halo 3", new[] { "timed-out", "valid" })),
            Xbox360GalleryImage = (url, _) => url == "timed-out"
                ? Task.FromException<byte[]?>(new OperationCanceledException("provider timeout"))
                : Task.FromResult<byte[]?>(new byte[] { 7 })
        };
        var service = new ScreenshotProviderService(providers);

        ScreenshotProviderDownloadResult result = await service.DownloadAsync(
            "4D5307E6",
            new ArtworkGameMatch(ArtworkPlatform.Xbox360, "Halo 3"),
            null,
            null,
            CancellationToken.None);

        Assert.Single(result.Images);
        Assert.Equal(new byte[] { 7 }, result.Images[0]);
        Assert.Equal(1, result.InvalidImages);
        Assert.Equal(2, result.PrimaryGalleryCount);
    }

    [Fact]
    public async Task ScreenshotProviderService_UsesMobCatTitleIdArchiveAndReportsPartialFailures()
    {
        byte[] image = new byte[] { 9, 8, 7 };
        string? requestedTitleId = null;
        int requestedLimit = 0;
        var providers = new FakeProviders
        {
            OriginalXboxScreenshots = (titleId, limit, _) =>
            {
                requestedTitleId = titleId;
                requestedLimit = limit;
                return Task.FromResult(new OriginalXboxScreenshotBatch(
                    new[] { image }, MissingEntries: 2, InvalidImages: 1, FailedRequests: 1));
            }
        };
        var service = new ScreenshotProviderService(providers);

        ScreenshotProviderDownloadResult result = await service.DownloadAsync(
            "4D5307E6",
            new ArtworkGameMatch(ArtworkPlatform.OriginalXbox, "Fable", ProviderTitleId: "12345678"),
            null,
            null,
            CancellationToken.None);

        Assert.Equal("12345678", requestedTitleId);
        Assert.Equal(20, requestedLimit);
        Assert.Equal("MobCat Original Xbox screenshot archive", result.Source);
        Assert.Single(result.Images);
        Assert.Same(image, result.Images[0]);
        Assert.Equal(2, result.InvalidImages);
        Assert.Null(result.PrimaryProviderIssue);
    }

    [Fact]
    public async Task ScreenshotProviderService_PropagatesCallerCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var providers = new FakeProviders
        {
            Xbox360Lookup = (_, token) => Task.FromCanceled<X360DbGameInfo?>(token)
        };
        var service = new ScreenshotProviderService(providers);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.DownloadAsync(
                "4D5307E6",
                new ArtworkGameMatch(ArtworkPlatform.Xbox360, "Halo 3"),
                null,
                null,
                cancellation.Token));
    }

    [Fact]
    public async Task ScreenshotProviderService_DoesNotCountCallerCancelledGalleryRequestsAsCompleted()
    {
        using var cancellation = new CancellationTokenSource();
        var requestStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var providers = new FakeProviders
        {
            Xbox360Lookup = (_, _) => Task.FromResult<X360DbGameInfo?>(
                GameInfo("4D5307E6", "Halo 3", new[] { "screenshot-1" })),
            Xbox360GalleryImage = async (_, token) =>
            {
                requestStarted.TrySetResult(true);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return null;
            }
        };
        var service = new ScreenshotProviderService(providers);
        var progress = new List<(int Processed, int Total)>();

        Task<ScreenshotProviderDownloadResult> download = service.DownloadAsync(
            "4D5307E6",
            new ArtworkGameMatch(ArtworkPlatform.Xbox360, "Halo 3"),
            null,
            (_, _, processed, total, _) => progress.Add((processed, total)),
            cancellation.Token);

        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        Assert.DoesNotContain(progress, update => update.Processed > 0);
        Assert.Contains(progress, update => update.Total == 1 && update.Processed == 0);
    }

    private static X360DbGameInfo GameInfo(string titleId, string title, IReadOnlyList<string>? gallery = null) =>
        new(titleId, title, null, null, null, null, null, null,
            new X360DbArtwork(null, null, null, null, gallery));

    private static string CreateTemporaryDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "AurorixOnlineArtworkTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static byte[] CreatePng(Color color)
    {
        using var bitmap = new Bitmap(4, 4);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.Clear(color);
        using var stream = new MemoryStream();
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }

    private static bool HasImage(string path, AssetType type)
    {
        var asset = AssetFile.Load(path);
        using var image = asset.GetImage(type);
        return image is not null;
    }

    private sealed class FakeProviders : IOnlineArtworkProviderGateway
    {
        public Func<string, CancellationToken, Task<X360DbGameInfo?>> Xbox360Lookup { get; set; } =
            (_, _) => Task.FromResult<X360DbGameInfo?>(null);
        public Func<string, CancellationToken, Task<IReadOnlyList<string>>> OriginalXboxNames { get; set; } =
            (_, _) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Func<string, CancellationToken, Task<IReadOnlyList<OriginalXboxTitleMatch>>> OriginalXboxNameMatches { get; set; } =
            (_, _) => Task.FromResult<IReadOnlyList<OriginalXboxTitleMatch>>(Array.Empty<OriginalXboxTitleMatch>());
        public Func<string, string, X360DbGameInfo?, CancellationToken, Task<byte[]?>> Xbox360Artwork { get; set; } =
            (_, _, _, _) => Task.FromResult<byte[]?>(null);
        public Func<string, CancellationToken, Task<byte[]>> XboxUnityIcon { get; set; } =
            (_, _) => Task.FromResult(Array.Empty<byte>());
        public Func<string, AssetType, string?, IReadOnlyList<string>?, CancellationToken, Task<byte[]?>> OriginalXboxArtwork { get; set; } =
            (_, _, _, _, _) => Task.FromResult<byte[]?>(null);
        public Func<string, CancellationToken, Task<byte[]?>> Xbox360GalleryImage { get; set; } =
            (_, _) => Task.FromResult<byte[]?>(null);
        public Func<string, int, CancellationToken, Task<OriginalXboxScreenshotBatch>> OriginalXboxScreenshots { get; set; } =
            (_, _, _) => Task.FromResult(new OriginalXboxScreenshotBatch(Array.Empty<byte[]>(), 0, 0));
        public Task<X360DbGameInfo?> GetXbox360GameInfoAsync(string titleId, CancellationToken cancellationToken) =>
            Xbox360Lookup(titleId, cancellationToken);
        public Task<IReadOnlyList<string>> GetOriginalXboxTitleNamesAsync(string titleId, CancellationToken cancellationToken) =>
            OriginalXboxNames(titleId, cancellationToken);
        public Task<IReadOnlyList<OriginalXboxTitleMatch>> FindOriginalXboxTitleIdsByNameAsync(string gameName, CancellationToken cancellationToken) =>
            OriginalXboxNameMatches(gameName, cancellationToken);
        public Task<byte[]?> DownloadXbox360ArtworkAsync(string titleId, string type, X360DbGameInfo? cachedInfo, CancellationToken cancellationToken) =>
            Xbox360Artwork(titleId, type, cachedInfo, cancellationToken);
        public Task<byte[]> DownloadXboxUnityIconAsync(string titleId, CancellationToken cancellationToken) =>
            XboxUnityIcon(titleId, cancellationToken);
        public Task<byte[]?> DownloadOriginalXboxArtworkAsync(string titleId, AssetType type, string? gameName, IReadOnlyList<string>? titleAliases, CancellationToken cancellationToken) =>
            OriginalXboxArtwork(titleId, type, gameName, titleAliases, cancellationToken);
        public Task<byte[]?> DownloadXbox360GalleryImageAsync(string imageUrl, CancellationToken cancellationToken) =>
            Xbox360GalleryImage(imageUrl, cancellationToken);
        public Task<OriginalXboxScreenshotBatch> DownloadOriginalXboxScreenshotsAsync(string titleId, int maxResults, CancellationToken cancellationToken) =>
            OriginalXboxScreenshots(titleId, maxResults, cancellationToken);
    }
}
