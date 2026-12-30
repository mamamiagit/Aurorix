using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Http.Headers;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class XboxUnityClientTests
{
    [Fact]
    public async Task GetCoversAsync_LimitsLargeProviderResponsesToOneHundredResults()
    {
        using var client = new XboxUnityClient(new Uri("https://fixture.test/"), new ManyCoversHandler());

        var covers = await client.GetCoversAsync("4D5307E6");

        Assert.Equal(100, covers.Count);
        Assert.Equal("1", covers[0].CoverId);
        Assert.Equal("100", covers[^1].CoverId);
    }

    [Fact]
    public async Task GetCoversAsync_AcceptsStringAndNumericCoverIdsAndSkipsInvalidIds()
    {
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new StaticResponseHandler("""{"Covers":[{"CoverID":"5777"},{"CoverID":5778},{"CoverID":"bad-id"}]}"""));

        var covers = await client.GetCoversAsync("4D5307E6");

        Assert.Equal(new[] { "5777", "5778" }, covers.Select(cover => cover.CoverId));
    }

    [Fact]
    public async Task GetCoversAsync_DeduplicatesRepeatedCoverIds()
    {
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new StaticResponseHandler("""{"Covers":[{"CoverID":"5777","Username":"first"},{"CoverID":"5777","Username":"duplicate"},{"CoverID":"5778"}]}"""));

        var covers = await client.GetCoversAsync("4D5307E6");

        Assert.Equal(new[] { "5777", "5778" }, covers.Select(cover => cover.CoverId));
        Assert.Equal("first", covers[0].Username);
    }

    [Fact]
    public async Task GetCoversWithFallbackAsync_UsesLargeProbeForTheInitialPreviewAndCachesIt()
    {
        byte[] imageBytes = CreatePng();
        var handler = new PrimaryCoverProbeHandler(imageBytes);
        using var client = new XboxUnityClient(new Uri("https://fixture.test/"), handler);

        var result = await client.GetCoversWithFallbackAsync("4D5307E6");

        Assert.False(result.UsedArchive);
        Assert.Single(result.Covers);
        Assert.Contains(handler.RequestUris, uri => uri.Query.Contains("size=large", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.RequestUris, uri => uri.Query.Contains("size=small", StringComparison.Ordinal));

        byte[] previewBytes = await client.DownloadCoverAsync(result.Covers[0], "large");

        Assert.Equal(imageBytes, previewBytes);
        Assert.Single(handler.RequestUris, uri =>
            uri.AbsolutePath.EndsWith("/Cover.php", StringComparison.Ordinal) &&
            uri.Query.Contains("size=large", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DefaultProductionEndpointUsesHttps()
    {
        var handler = new RecordingHandler();
        using var client = new XboxUnityClient(handler: handler);

        var covers = await client.GetCoversAsync("4D5307E6");

        Assert.Empty(covers);
        Assert.NotNull(handler.RequestUri);
        Assert.Equal(Uri.UriSchemeHttps, handler.RequestUri!.Scheme);
        Assert.Equal("xboxunity.net", handler.RequestUri.Host);
    }

    [Theory]
    [InlineData("../")]
    [InlineData("1234")]
    [InlineData("123456789")]
    [InlineData("GGGGGGGG")]
    public async Task InvalidTitleIdsAreRejectedBeforeNetworkRequests(string titleId)
    {
        using var client = new XboxUnityClient(handler: new RecordingHandler());

        await Assert.ThrowsAsync<ArgumentException>(() => client.GetCoversAsync(titleId));
        await Assert.ThrowsAsync<ArgumentException>(() => client.DownloadIconAsync(titleId));
        await Assert.ThrowsAsync<ArgumentException>(() => client.LookupTitleNameAsync(titleId));
    }

    [Theory]
    [InlineData("small")]
    [InlineData("medium")]
    [InlineData("large")]
    public async Task DownloadCoverAsync_UsesXboxUnityQueryParameterOrder(string size)
    {
        var handler = new RecordingHandler();
        using var client = new XboxUnityClient(new Uri("https://fixture.test/"), handler);

        Assert.Equal(new byte[] { 1, 2, 3 }, await client.DownloadCoverAsync("5777", size));
        Assert.NotNull(handler.RequestUri);
        Assert.EndsWith($"/Cover.php?size={size}&cid=5777", handler.RequestUri!.PathAndQuery);
    }

    [Fact]
    public async Task DownloadCoverAsync_FollowsRelativeRedirects()
    {
        var handler = new RelativeRedirectHandler();
        using var client = new XboxUnityClient(new Uri("https://fixture.test/Resources/Lib/"), handler);

        byte[] bytes = await client.DownloadCoverAsync("5777", "large");

        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Equal(2, handler.RequestUris.Count);
        Assert.EndsWith("/Resources/Lib/Cover.php?size=large&cid=5777", handler.RequestUris[0].PathAndQuery);
        Assert.Equal("https://fixture.test/image/cover.png", handler.RequestUris[1].AbsoluteUri);
    }


    [Fact]
    public async Task DownloadCoverAsync_UpgradesMalformedHttpRedirectToHttpsOnTrustedAssetHost()
    {
        var handler = new MalformedHttpRedirectHandler();
        using var client = new XboxUnityClient(new Uri("https://fixture.test/Resources/Lib/"), handler);

        byte[] bytes = await client.DownloadCoverAsync("5777", "large");

        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Equal(2, handler.RequestUris.Count);
        Assert.Equal("https://assets.fixture.test/image/cover.png", handler.RequestUris[1].AbsoluteUri);
    }

    [Fact]
    public async Task DownloadCoverAsync_RejectsRedirectsToUntrustedHosts()
    {
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new ExternalRedirectHandler());

        await Assert.ThrowsAsync<HttpRequestException>(() => client.DownloadCoverAsync("5777", "large"));
    }

    [Fact]
    public async Task DownloadCoverAsync_RejectsHttpRedirectsToUntrustedHosts()
    {
        var handler = new ExternalHttpRedirectHandler();
        using var client = new XboxUnityClient(new Uri("https://fixture.test/"), handler);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.DownloadCoverAsync("5777", "large"));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task DownloadCoverAsync_RejectsHtmlErrorPagesInsteadOfReturningThemAsImages()
    {
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new HtmlResponseHandler());

        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.DownloadCoverAsync("5777", "large"));

        Assert.Contains("text/html", error.Message);
    }

    [Theory]
    [InlineData("../info.json")]
    [InlineData("large&size=small")]
    [InlineData("medium?redirect=https://example.com")]
    [InlineData("")]
    public async Task InvalidCoverSizesAreRejectedBeforeNetworkRequests(string size)
    {
        var handler = new RecordingHandler();
        using var client = new XboxUnityClient(new Uri("https://fixture.test/"), handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.DownloadCoverAsync("5777", size));
        Assert.Equal(0, handler.RequestCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("../cover.png")]
    [InlineData("5777&size=small")]
    public async Task InvalidCoverIdsAreRejectedBeforeNetworkRequests(string coverId)
    {
        var handler = new RecordingHandler();
        using var client = new XboxUnityClient(new Uri("https://fixture.test/"), handler);

        await Assert.ThrowsAsync<ArgumentException>(() => client.DownloadCoverAsync(coverId, "large"));
        Assert.Equal(0, handler.RequestCount);
    }


    [Fact]
    public async Task GetArchiveCoversAsync_ParsesMatchingNumericDirectoryEntries()
    {
        var handler = new ArchiveListingHandler(
            """<html><a href="../">../</a><a href="225/">225/</a><a href="226/">226/</a><a href="bad/">bad/</a><a href="227/">not-227/</a></html>""");
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/Resources/Lib/"),
            handler,
            archiveBaseUri: new Uri("https://archive.fixture.test/covers/"));

        var covers = await client.GetArchiveCoversAsync("5343080B");

        Assert.Equal(new[] { "225", "226" }, covers.Select(cover => cover.CoverId));
        Assert.All(covers, cover => Assert.True(cover.IsArchive));
        Assert.Equal(
            "https://archive.fixture.test/covers/5343080B/225/boxart.png",
            covers[0].ImageUrl);
    }

    [Fact]
    public async Task GetCoversWithFallbackAsync_UsesArchiveWhenXboxUnityImageCdnReturns520()
    {
        var handler = new XboxUnityArchiveFallbackHandler();
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/Resources/Lib/"),
            handler,
            archiveBaseUri: new Uri("https://archive.fixture.test/covers/"));

        var result = await client.GetCoversWithFallbackAsync("5343080B");

        Assert.True(result.UsedArchive);
        Assert.Single(result.Covers);
        Assert.Equal("225", result.Covers[0].CoverId);
        Assert.True(result.Covers[0].IsArchive);
        Assert.Equal(
            "https://archive.fixture.test/covers/5343080B/225/boxart.png",
            result.Covers[0].ImageUrl);
        Assert.Contains(handler.RequestUris, uri => uri.AbsolutePath.EndsWith("/Cover.php", StringComparison.Ordinal));
        Assert.Contains(handler.RequestUris, uri => uri.AbsolutePath.EndsWith("/covers/5343080B/225/boxart.png", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetCoversWithFallbackAsync_UsesArchiveWhenPrimaryImageBodyReadFails()
    {
        var handler = new PrimaryImageBodyFailureArchiveHandler(CreatePng());
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/Resources/Lib/"),
            handler,
            archiveBaseUri: new Uri("https://archive.fixture.test/covers/"));

        var result = await client.GetCoversWithFallbackAsync("5343080B");

        Assert.True(result.UsedArchive);
        Assert.Single(result.Covers);
        Assert.Equal("225", result.Covers[0].CoverId);
        Assert.Contains(handler.RequestUris, uri =>
            uri.Host == "fixture.test" && uri.AbsolutePath.EndsWith("/Cover.php", StringComparison.Ordinal));
        Assert.Contains(handler.RequestUris, uri =>
            uri.Host == "archive.fixture.test" && uri.AbsolutePath.EndsWith("/225/boxart.png", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetArchiveCoversAsync_FollowsArchiveSubdomainRedirects()
    {
        var handler = new ArchiveRedirectHandler();
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/Resources/Lib/"),
            handler,
            archiveBaseUri: new Uri("https://archive.fixture.test/covers/"));

        var covers = await client.GetArchiveCoversAsync("5343080B");

        Assert.Single(covers);
        Assert.Equal(2, handler.RequestUris.Count);
        Assert.Equal("https://cdn.archive.fixture.test/covers/5343080B/", handler.RequestUris[1].AbsoluteUri);
    }

    [Fact]
    public async Task DownloadCoverAsync_RejectsArchiveImageUrlsOutsideConfiguredHost()
    {
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/Resources/Lib/"),
            new RecordingHandler(),
            archiveBaseUri: new Uri("https://archive.fixture.test/covers/"));

        var cover = new CoverInfo("225", 0, false, "Internet Archive", 0, "", IsArchive: true,
            ImageUrl: "https://untrusted.example/cover.png");

        await Assert.ThrowsAsync<ArgumentException>(() => client.DownloadCoverAsync(cover, "large"));
    }


    private sealed class ArchiveProbeConcurrencyHandler(byte[] imageBytes) : HttpMessageHandler
    {
        private int _activeProbes;
        private int _maximumConcurrentProbes;

        public int ActiveProbes => Volatile.Read(ref _activeProbes);
        public int MaximumConcurrentProbes => Volatile.Read(ref _maximumConcurrentProbes);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/CoverInfo.php", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"Covers":[{"CoverID":"5514","Rating":"5","Official":"1"}]}""")
                };
            }

            if (uri.AbsolutePath.EndsWith("/Cover.php", StringComparison.Ordinal))
                return new HttpResponseMessage((HttpStatusCode)520);

            if (uri.AbsolutePath.EndsWith("/covers/5343080B/", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """<html><a href="https://archive.fixture.test/covers/5343080B/225/">225/</a><a href="https://archive.fixture.test/covers/5343080B/226/">226/</a><a href="https://archive.fixture.test/covers/5343080B/227/">227/</a><a href="https://archive.fixture.test/covers/5343080B/228/">228/</a></html>""")
                };
            }

            if (uri.AbsolutePath.EndsWith("/boxart.png", StringComparison.Ordinal))
            {
                int active = Interlocked.Increment(ref _activeProbes);
                int seen;
                do
                {
                    seen = Volatile.Read(ref _maximumConcurrentProbes);
                    if (active <= seen)
                        break;
                }
                while (Interlocked.CompareExchange(ref _maximumConcurrentProbes, active, seen) != seen);

                try
                {
                    if (uri.AbsolutePath.Contains("/226/", StringComparison.Ordinal))
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(75), cancellationToken);
                        return new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new ByteArrayContent(imageBytes)
                        };
                    }

                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    throw new InvalidOperationException("The slow archive probe should be cancelled.");
                }
                finally
                {
                    Interlocked.Decrement(ref _activeProbes);
                }
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class ArchiveListingHandler(string html) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html)
            });
    }

    private static byte[] CreatePng()
    {
        using var bitmap = new Bitmap(2, 2);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private sealed class XboxUnityArchiveFallbackHandler : HttpMessageHandler
    {
        public List<Uri> RequestUris { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri!;
            RequestUris.Add(uri);

            if (uri.AbsolutePath.EndsWith("/CoverInfo.php", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"Covers":[{"CoverID":"5514","Rating":"5","Official":"1"}]}""")
                });
            }

            if (uri.AbsolutePath.EndsWith("/Cover.php", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)520));

            if (uri.AbsolutePath.EndsWith("/covers/5343080B/", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""<html><a href="225/">225/</a></html>""")
                });
            }

            if (uri.AbsolutePath.EndsWith("/covers/5343080B/225/boxart.png", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(CreatePng())
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class PrimaryImageBodyFailureArchiveHandler(byte[] archiveImage) : HttpMessageHandler
    {
        private readonly List<Uri> _requestUris = new();

        public IReadOnlyList<Uri> RequestUris
        {
            get
            {
                lock (_requestUris)
                    return _requestUris.ToArray();
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri!;
            lock (_requestUris)
                _requestUris.Add(uri);

            if (uri.Host == "fixture.test" &&
                uri.AbsolutePath.EndsWith("/CoverInfo.php", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"Covers":[{"CoverID":"225","Rating":"5","Official":"1"}]}""")
                });
            }

            if (uri.Host == "fixture.test" &&
                uri.AbsolutePath.EndsWith("/Cover.php", StringComparison.Ordinal))
            {
                var content = new StreamContent(new FailingImageReadStream());
                content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = content
                });
            }

            if (uri.Host == "archive.fixture.test" &&
                uri.AbsolutePath.EndsWith("/covers/5343080B/", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """<html><a href="225/">225/</a></html>""",
                        System.Text.Encoding.UTF8,
                        "text/html")
                });
            }

            if (uri.Host == "archive.fixture.test" &&
                uri.AbsolutePath.EndsWith("/225/boxart.png", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(archiveImage)
                    {
                        Headers = { ContentType = new MediaTypeHeaderValue("image/png") }
                    }
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class FailingImageReadStream : MemoryStream
    {
        public FailingImageReadStream() : base(new byte[] { 1, 2, 3, 4 }) { }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            Task.FromException<int>(new IOException("Simulated response-body connection reset."));

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("Simulated response-body connection reset."));
    }

    private sealed class ArchiveRedirectHandler : HttpMessageHandler
    {
        public List<Uri> RequestUris { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri!);
            if (RequestUris.Count == 1)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(
                    "https://cdn.archive.fixture.test/covers/5343080B/",
                    UriKind.Absolute);
                return Task.FromResult(redirect);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""<html><a href="225/">225/</a></html>""")
            });
        }
    }

    private sealed class ManyCoversHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string covers = string.Join(",", Enumerable.Range(1, 150)
                .Select(index => $"{{\"CoverID\":\"{index}\"}}"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{{\"Covers\":[{covers}]}}")
            });
        }
    }

    private sealed class RelativeRedirectHandler : HttpMessageHandler
    {
        public List<Uri> RequestUris { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri!);
            if (RequestUris.Count == 1)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("/image/cover.png", UriKind.Relative);
                return Task.FromResult(redirect);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[] { 1, 2, 3 })
            });
        }
    }


    private sealed class MalformedHttpRedirectHandler : HttpMessageHandler
    {
        public List<Uri> RequestUris { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri!);
            if (RequestUris.Count == 1)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("http:/assets.fixture.test/image/cover.png", UriKind.Relative);
                return Task.FromResult(redirect);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[] { 1, 2, 3 })
            });
        }
    }

    private sealed class ExternalRedirectHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://untrusted.example/cover.png");
            return Task.FromResult(redirect);
        }
    }

    private sealed class ExternalHttpRedirectHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("http://untrusted.example/cover.png");
            return Task.FromResult(redirect);
        }
    }

    private sealed class HtmlResponseHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var content = new StringContent("<html>not an image</html>");
            content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    [Fact]
    public async Task GetCoversAsync_CachesRepeatedAndConcurrentTitleLookups()
    {
        var handler = new RecordingHandler();
        using var client = new XboxUnityClient(new Uri("https://fixture.test/"), handler);

        Task<List<CoverInfo>> firstRequest = client.GetCoversAsync("4D5307E6");
        Task<List<CoverInfo>> duplicateRequest = client.GetCoversAsync("4D5307E6");
        List<CoverInfo>[] results = await Task.WhenAll(firstRequest, duplicateRequest);
        List<CoverInfo> cachedResult = await client.GetCoversAsync("4D5307E6");

        Assert.All(results, result => Assert.Empty(result));
        Assert.Empty(cachedResult);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task GetCoversWithFallbackAsync_ReturnsFirstWorkingArchiveImageWithoutWaitingForSlowSiblings()
    {
        var handler = new ArchiveProbeConcurrencyHandler(CreatePng());
        string directory = Path.Combine(Path.GetTempPath(), "AurorixNetworkTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string logPath = Path.Combine(directory, "artwork-network.log");
        using ArtworkNetworkOperationScope diagnosticScope =
            ArtworkNetworkDiagnostics.Begin("5343080B", logPath, workflow: "GetArtCovers");
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/Resources/Lib/"),
            handler,
            archiveBaseUri: new Uri("https://archive.fixture.test/covers/"));

        var result = await client.GetCoversWithFallbackAsync("5343080B")
            .WaitAsync(TimeSpan.FromSeconds(3));

        Assert.True(result.UsedArchive);
        Assert.Equal("226", result.Covers[0].CoverId);
        Assert.Equal(4, handler.MaximumConcurrentProbes);
        Assert.Equal(0, handler.ActiveProbes);

        await diagnosticScope.Operation.CompleteAsync("archive attribution fixture completed");
        string log = await File.ReadAllTextAsync(logPath);
        Assert.Contains("\"provider\":\"Internet Archive\"", log);

        try { Directory.Delete(directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task GetCoversAsync_PropagatesCallerCancellationDuringMetadataRequest()
    {
        var handler = new CallerCancellationHandler();
        using var client = new XboxUnityClient(new Uri("https://fixture.test/"), handler);
        using var cancellation = new CancellationTokenSource();

        Task<List<CoverInfo>> request = client.GetCoversAsync("4D5307E6", cancellation.Token);
        await handler.RequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Equal(1, handler.RequestCount);
    }

    private sealed class CallerCancellationHandler : HttpMessageHandler
    {
        private int _requestCount;

        public TaskCompletionSource RequestStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int RequestCount => Volatile.Read(ref _requestCount);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            RequestStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The cancelled request should never return a response.");
        }
    }

    [Fact]
    public async Task GetCoversAsync_ReportsProviderTimeout()
    {
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new TimeoutHandler(),
            TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.GetCoversAsync("4D5307E6"));
    }

    private sealed class TimeoutHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The timeout handler should never return a response.");
        }
    }

    [Fact]
    public async Task GetCoversAsync_RejectsMalformedProviderJson()
    {
        using var client = new XboxUnityClient(
            new Uri("https://fixture.test/"),
            new StaticResponseHandler("["));

        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() =>
            client.GetCoversAsync("4D5307E6"));
    }

    private sealed class PrimaryCoverProbeHandler(byte[] imageBytes) : HttpMessageHandler
    {
        public List<Uri> RequestUris { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri!;
            RequestUris.Add(uri);

            if (uri.AbsolutePath.EndsWith("/CoverInfo.php", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"Covers":[{"CoverID":"5514","Rating":"5","Official":"1"}]}""")
                });
            }

            if (uri.AbsolutePath.EndsWith("/Cover.php", StringComparison.Ordinal) &&
                uri.Query.Contains("size=large", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(imageBytes)
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class StaticResponseHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            });
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.AbsolutePath.EndsWith("/CoverInfo.php", StringComparison.Ordinal)
                    ? new StringContent("""{"Covers":[]}""")
                    : new ByteArrayContent(new byte[] { 1, 2, 3 })
            });
        }
    }
}
