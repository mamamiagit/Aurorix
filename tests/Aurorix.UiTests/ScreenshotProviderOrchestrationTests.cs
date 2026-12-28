using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using AuroraAssetTool;
using AuroraAssetTool.AssetFormat;
using AuroraAssetTool.Forms;
using Xunit;

namespace Aurorix.UiTests;

public sealed class ScreenshotProviderOrchestrationTests
{
    private const string TitleId = "4D5307E6";
    private const string PrimaryImageUrl = "https://download.xbox.com/fixture/primary.jpg";
    private const string IgdbImageId = "fixture-igdb-shot";

    [Fact]
    public void PrimaryGalleryFailure_UsesIgdbFallbackAndSavesTheReturnedScreenshot()
    {
        byte[] igdbImage = CreateJpeg(Color.MediumSeaGreen);
        var result = RunScenario(
            (request, _) =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("/info.json", StringComparison.Ordinal))
                    return Task.FromResult(JsonResponse(CreateInfoJson(PrimaryImageUrl)));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            },
            CreateIgdbResponder(igdbImage));

        Assert.True(result.AssetExists);
        Assert.Equal(1, result.ScreenshotCount);
        Assert.Contains("IGDB supplied 1 supplemental image(s)", result.Status);
        Assert.Contains("1 screenshot download or validation failure(s)", result.Status);
        Assert.Equal("Complete", result.Progress.Last().Stage);
        Assert.Contains(result.Requests, request => request.Contains("images.igdb.com", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MalformedIgdbResponse_KeepsAndSavesValidPrimaryScreenshots()
    {
        byte[] primaryImage = CreateJpeg(Color.CornflowerBlue);
        var result = RunScenario(
            (request, _) =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("/info.json", StringComparison.Ordinal))
                    return Task.FromResult(JsonResponse(CreateInfoJson(PrimaryImageUrl)));
                return Task.FromResult(ImageResponse(primaryImage));
            },
            (request, _) =>
            {
                if (request.RequestUri!.Host.Equals("id.twitch.tv", StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(JsonResponse("""{"access_token":"fixture-token","expires_in":3600}"""));
                if (request.RequestUri!.Host.Equals("api.igdb.com", StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(JsonResponse("{ malformed IGDB response"));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

        Assert.True(result.AssetExists);
        Assert.Equal(1, result.ScreenshotCount);
        Color actualPixel = result.FirstPixel!.Value;
        Assert.InRange(Math.Abs(actualPixel.R - Color.CornflowerBlue.R), 0, 16);
        Assert.InRange(Math.Abs(actualPixel.G - Color.CornflowerBlue.G), 0, 16);
        Assert.InRange(Math.Abs(actualPixel.B - Color.CornflowerBlue.B), 0, 16);
        Assert.Contains("IGDB supplemental lookup failed", result.Status);
        Assert.Equal("Complete", result.Progress.Last().Stage);
    }

    [Fact]
    public void DuplicateScreenshotsAcrossProvidersAndExistingAsset_AreStoredOnlyOnce()
    {
        byte[] duplicateImage = CreateJpeg(Color.DarkOrange);
        var result = RunScenario(
            (request, _) =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("/info.json", StringComparison.Ordinal))
                    return Task.FromResult(JsonResponse(CreateInfoJson(PrimaryImageUrl)));
                return Task.FromResult(ImageResponse(duplicateImage));
            },
            CreateIgdbResponder(duplicateImage),
            existingImage: duplicateImage);

        Assert.True(result.AssetExists);
        Assert.Equal(1, result.ScreenshotCount);
        Assert.Contains("skipped 2 duplicate image(s)", result.Status);
        Assert.Equal("Complete", result.Progress.Last().Stage);
    }

    [Fact]
    public void MixedProviderFailures_SaveValidImagesAndReportExactFailureCount()
    {
        byte[] primaryImage = CreateJpeg(Color.SteelBlue);
        byte[] igdbImage = CreateJpeg(Color.MediumVioletRed);
        string invalidUrl = "https://download.xbox.com/fixture/invalid.jpg";
        string failedUrl = "https://download.xbox.com/fixture/unavailable.jpg";
        string[] gallery = { PrimaryImageUrl, invalidUrl, failedUrl };

        var result = RunScenario(
            (request, _) =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("/info.json", StringComparison.Ordinal))
                    return Task.FromResult(JsonResponse(CreateInfoJson(gallery)));
                if (request.RequestUri!.AbsolutePath.EndsWith("/primary.jpg", StringComparison.Ordinal))
                    return Task.FromResult(ImageResponse(primaryImage));
                if (request.RequestUri!.AbsolutePath.EndsWith("/invalid.jpg", StringComparison.Ordinal))
                    return Task.FromResult(ImageResponse(Encoding.UTF8.GetBytes("not an image")));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            },
            CreateIgdbResponder(igdbImage));

        Assert.True(result.AssetExists);
        Assert.Equal(2, result.ScreenshotCount);
        Assert.Contains("2 screenshot download or validation failure(s)", result.Status);
        Assert.Contains("IGDB supplied 1 supplemental image(s)", result.Status);
        Assert.Equal("Complete", result.Progress.Last().Stage);
    }

    [Fact]
    public async Task CancellationDuringPrimaryLookup_StopsBeforeIgdbFallback()
    {
        using var cancellation = new CancellationTokenSource();
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task cancelAfterPrimaryRequest = Task.Run(async () =>
        {
            await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(50);
            cancellation.Cancel();
        });

        var result = RunScenario(
            async (request, requestToken) =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("/info.json", StringComparison.Ordinal))
                {
                    requestStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, requestToken);
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            },
            CreateIgdbResponder(CreateJpeg(Color.Gold)),
            cancellation: cancellation);
        await cancelAfterPrimaryRequest;

        Assert.False(result.AssetExists);
        Assert.Contains("cancelled", result.Status, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(result.Requests, request => request.Contains("id.twitch.tv", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Cancelled", result.Progress.Last().Stage);
    }

    [Fact]
    public void CancellationDuringPrimaryImageDownload_StopsBeforeIgdbFallback()
    {
        using var cancellation = new CancellationTokenSource();
        var result = RunScenario(
            (request, _) =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("/info.json", StringComparison.Ordinal))
                    return Task.FromResult(JsonResponse(CreateInfoJson(PrimaryImageUrl)));
                if (request.RequestUri!.Host.Equals("download.xbox.com", StringComparison.OrdinalIgnoreCase) || request.RequestUri.Host.Equals("download-ssl.xbox.com", StringComparison.OrdinalIgnoreCase))
                {
                    cancellation.Cancel();
                    throw new OperationCanceledException(cancellation.Token);
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            },
            CreateIgdbResponder(CreateJpeg(Color.Gold)),
            cancellation: cancellation);

        Assert.False(result.AssetExists);
        Assert.Contains("cancelled", result.Status, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(result.Requests, request => request.Contains("id.twitch.tv", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Cancelled", result.Progress.Last().Stage);
    }

    [Fact]
    public void CancellationDuringIgdbFallback_StopsBeforeImageDownloadAndDoesNotSave()
    {
        using var cancellation = new CancellationTokenSource();
        var result = RunScenario(
            (request, _) => Task.FromResult(JsonResponse(CreateInfoJson())),
            (request, _) =>
            {
                if (request.RequestUri!.Host.Equals("id.twitch.tv", StringComparison.OrdinalIgnoreCase))
                {
                    cancellation.Cancel();
                    throw new OperationCanceledException(cancellation.Token);
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            },
            cancellation: cancellation);

        Assert.False(result.AssetExists);
        Assert.Contains("cancelled", result.Status, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(result.Requests, request => request.Contains("api.igdb.com", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.Requests, request => request.Contains("images.igdb.com", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Cancelled", result.Progress.Last().Stage);
    }

    [Fact]
    public void CancellationDuringIgdbImageDownload_StopsBeforeSavingTheScreenshot()
    {
        using var cancellation = new CancellationTokenSource();
        byte[] primaryImage = CreateJpeg(Color.CadetBlue);
        var result = RunScenario(
            (request, _) =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("/info.json", StringComparison.Ordinal))
                    return Task.FromResult(JsonResponse(CreateInfoJson(PrimaryImageUrl)));
                return Task.FromResult(ImageResponse(primaryImage));
            },
            CreateIgdbResponder(CreateJpeg(Color.Gold), () =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            }),
            cancellation: cancellation);

        Assert.False(result.AssetExists);
        Assert.Contains(result.Requests, request => request.Contains("api.igdb.com", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Requests, request => request.Contains("images.igdb.com", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("cancelled", result.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Cancelled", result.Progress.Last().Stage);
    }

    private static ScenarioResult RunScenario(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> x360Responder,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> igdbResponder,
        byte[]? existingImage = null,
        CancellationTokenSource? cancellation = null)
    {
        string root = Path.Combine(
            Path.GetTempPath(), "AurorixScreenshotProviderOrchestration", Guid.NewGuid().ToString("N"));
        string folder = Path.Combine(root, "GameData", "fixture-game");
        string assetPath = Path.Combine(folder, $"SS{TitleId}.asset");
        Directory.CreateDirectory(folder);

        if (existingImage is not null)
        {
            var asset = AssetFile.CreateNew();
            using var bitmap = ImageIO.LoadBitmap(existingImage);
            asset.ReplaceImage(AssetType.Screenshot1, bitmap, useCompression: false);
            asset.Save(assetPath);
        }

        var requests = new ConcurrentQueue<string>();
        var progress = new ConcurrentQueue<ScreenshotBatchProgressUpdate>();
        string status = "";
        Exception? failure = null;
        ScenarioResult? result = null;
        bool previousUiTestMode = AppSettings.IsUiTestMode;
        const string skipOriginalXboxVariable = "AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA";
        string? previousSkipOriginalXbox = Environment.GetEnvironmentVariable(skipOriginalXboxVariable);
        AppSettings.IsUiTestMode = true;
        Environment.SetEnvironmentVariable(skipOriginalXboxVariable, "1");

        var thread = new Thread(() =>
        {
            try
            {
                var x360Handler = new RecordingHandler(x360Responder, requests);
                var igdbHandler = new RecordingHandler(igdbResponder, requests);
                var originalHandler = new RecordingHandler(
                    (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
                    requests);

                var x360 = new X360DbClient(
                    primaryBaseUri: new Uri("http://127.0.0.1:43129/"),
                    fallbackBaseUri: new Uri("http://127.0.0.1:43129/"),
                    handler: x360Handler,
                    timeout: TimeSpan.FromSeconds(8));
                var igdb = new IgdbClient(
                    "fixture-client-id",
                    "fixture-client-secret",
                    handler: igdbHandler,
                    timeout: TimeSpan.FromSeconds(8));
                var original = new OriginalXboxMetadataClient(
                    new HttpClient(originalHandler),
                    Path.Combine(root, "metadata-cache"));

                using var form = new MainForm(
                    new AppSettings(),
                    x360DbClient: x360,
                    originalXboxMetadataClient: original,
                    igdbClient: igdb);

                GetPrivateField<TextBox>(form, "_titleIdBox").Text = TitleId;
                GetPrivateField<TextBox>(form, "_gameDataPathBox").Text = Path.Combine(root, "GameData");

                form.Shown += async (_, _) =>
                {
                    try
                    {
                        MethodInfo method = typeof(MainForm).GetMethod(
                            "FetchScreenshotsAsync",
                            BindingFlags.Instance | BindingFlags.NonPublic)
                            ?? throw new InvalidOperationException("Screenshot fetch workflow was not found.");
                        var operation = (Task)(method.Invoke(
                            form,
                            new object?[]
                            {
                                TitleId,
                                new[] { folder },
                                new Action<ScreenshotBatchProgressUpdate>(progress.Enqueue),
                                cancellation?.Token ?? CancellationToken.None,
                                null,
                            }) ?? throw new InvalidOperationException("Screenshot fetch workflow returned no task."));
                        await operation.WaitAsync(TimeSpan.FromSeconds(45));
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }
                    finally
                    {
                        status = GetPrivateField<Label>(form, "_onlineStatusLabel").Text;
                        form.Close();
                    }
                };

                Application.Run(form);

                bool assetExists = File.Exists(assetPath);
                int screenshotCount = 0;
                Color? firstPixel = null;
                if (assetExists)
                {
                    var saved = AssetFile.Load(assetPath);
                    Assert.False(saved.HadDamage);
                    for (int index = 0; index < 20; index++)
                    {
                        AssetType slot = (AssetType)(1u << (5 + index));
                        if (!saved.HasImage(slot))
                            continue;
                        using var image = saved.GetImage(slot);
                        if (image is null)
                            continue;
                        screenshotCount++;
                        firstPixel ??= image.GetPixel(image.Width / 2, image.Height / 2);
                    }
                }

                result = new ScenarioResult(
                    status,
                    assetExists,
                    screenshotCount,
                    firstPixel,
                    requests.ToArray(),
                    progress.ToArray());
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.IsBackground = true;
        thread.Name = "Aurorix screenshot provider UI scenario";
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            Assert.True(thread.Join(TimeSpan.FromMinutes(2)),
                "The screenshot provider workflow did not finish within two minutes.");
            if (failure is not null)
                ExceptionDispatchInfo.Capture(failure).Throw();
            return result ?? throw new InvalidOperationException("The screenshot provider workflow produced no result.");
        }
        finally
        {
            AppSettings.IsUiTestMode = previousUiTestMode;
            Environment.SetEnvironmentVariable(skipOriginalXboxVariable, previousSkipOriginalXbox);
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static T GetPrivateField<T>(object instance, string name) where T : class =>
        (T)(instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(instance)
            ?? throw new InvalidOperationException($"Field '{name}' was not found."));

    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> CreateIgdbResponder(
        byte[] image,
        Action? beforeImageDownload = null) =>
        (request, _) =>
        {
            if (request.RequestUri!.Host.Equals("id.twitch.tv", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(JsonResponse("""{"access_token":"fixture-token","expires_in":3600}"""));
            if (request.RequestUri.Host.Equals("api.igdb.com", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(JsonResponse(JsonSerializer.Serialize(new[]
                {
                    new
                    {
                        name = "Fixture Xbox 360 Game",
                        platforms = new[] { new { id = 12 } },
                        screenshots = new[] { new { image_id = IgdbImageId } },
                    },
                })));
            if (request.RequestUri.Host.Equals("images.igdb.com", StringComparison.OrdinalIgnoreCase))
            {
                beforeImageDownload?.Invoke();
                return Task.FromResult(ImageResponse(image));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        };

    private static string CreateInfoJson(params string[] gallery) =>
        JsonSerializer.Serialize(new
        {
            title = new { full = "Fixture Xbox 360 Game", reduced = "Fixture Game" },
            artwork = new { gallery },
        });

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private static HttpResponseMessage ImageResponse(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static byte[] CreateJpeg(Color color)
    {
        using var bitmap = new Bitmap(16, 16, PixelFormat.Format24bppRgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.Clear(color);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Jpeg);
        return stream.ToArray();
    }

    private sealed class RecordingHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder,
        ConcurrentQueue<string> requests) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            requests.Enqueue($"{request.Method} {request.RequestUri}");
            return responder(request, cancellationToken);
        }
    }

    private sealed record ScenarioResult(
        string Status,
        bool AssetExists,
        int ScreenshotCount,
        Color? FirstPixel,
        IReadOnlyList<string> Requests,
        IReadOnlyList<ScreenshotBatchProgressUpdate> Progress);
}
