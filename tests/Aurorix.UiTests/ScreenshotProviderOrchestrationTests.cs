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
    private const string FirstImageUrl = "https://download.xbox.com/fixture/first.jpg";
    private const string SecondImageUrl = "https://download.xbox.com/fixture/second.jpg";

    [Fact]
    public void PrimaryGalleryFailure_ReportsUnavailableWithoutCredentialFallbackOrWriting()
    {
        var result = RunScenario((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/info.json", StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(CreateInfoJson(FirstImageUrl)));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        });

        Assert.False(result.AssetExists);
        Assert.Equal(0, result.ScreenshotCount);
        Assert.Contains("No usable screenshots were found", result.Status);
        Assert.Contains("1 image download(s) failed validation", result.Status);
        Assert.Equal("Failed", result.Progress.Last().Stage);
        Assert.DoesNotContain(result.Requests, request =>
            request.Contains("twitch.tv", StringComparison.OrdinalIgnoreCase) ||
            request.Contains("igdb.com", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DuplicateGalleryImagesAndExistingScreenshot_AreStoredOnlyOnce()
    {
        byte[] duplicateImage = CreateJpeg(Color.DarkOrange);
        var result = RunScenario(
            (request, _) =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("/info.json", StringComparison.Ordinal))
                    return Task.FromResult(JsonResponse(CreateInfoJson(FirstImageUrl, SecondImageUrl)));
                return Task.FromResult(ImageResponse(duplicateImage));
            },
            existingImage: duplicateImage);

        Assert.True(result.AssetExists);
        Assert.Equal(1, result.ScreenshotCount);
        Assert.Contains("skipped 2 duplicate image(s)", result.Status);
        Assert.Equal("Complete", result.Progress.Last().Stage);
        Assert.DoesNotContain(result.Requests, request =>
            request.Contains("twitch.tv", StringComparison.OrdinalIgnoreCase) ||
            request.Contains("igdb.com", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MixedGalleryFailures_SaveValidScreenshotsAndReportExactFailureCount()
    {
        byte[] validImage = CreateJpeg(Color.SteelBlue);
        string invalidUrl = "https://download.xbox.com/fixture/invalid.jpg";
        string failedUrl = "https://download.xbox.com/fixture/unavailable.jpg";

        var result = RunScenario((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/info.json", StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(CreateInfoJson(FirstImageUrl, invalidUrl, failedUrl)));
            if (request.RequestUri.AbsolutePath.EndsWith("/first.jpg", StringComparison.Ordinal))
                return Task.FromResult(ImageResponse(validImage));
            if (request.RequestUri.AbsolutePath.EndsWith("/invalid.jpg", StringComparison.Ordinal))
                return Task.FromResult(ImageResponse(Encoding.UTF8.GetBytes("not an image")));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        });

        Assert.True(result.AssetExists);
        Assert.Equal(1, result.ScreenshotCount);
        Assert.Contains("Added and verified 1 new screenshot slot(s)", result.Status);
        Assert.Contains("2 screenshot download or validation failure(s)", result.Status);
        Assert.Equal("Complete", result.Progress.Last().Stage);
        Assert.DoesNotContain(result.Requests, request =>
            request.Contains("twitch.tv", StringComparison.OrdinalIgnoreCase) ||
            request.Contains("igdb.com", StringComparison.OrdinalIgnoreCase));
    }

    private static ScenarioResult RunScenario(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> x360Responder,
        byte[]? existingImage = null,
        CancellationTokenSource? cancellation = null)
    {
        string root = Path.Combine(
            Path.GetTempPath(), "AurorixScreenshotProviderOrchestration", Guid.NewGuid().ToString("N"));
        string gameData = Path.Combine(root, "GameData");
        string folder = Path.Combine(gameData, "fixture-game");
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
                var originalHandler = new RecordingHandler(
                    (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
                    requests);
                var x360 = new X360DbClient(
                    primaryBaseUri: new Uri("http://127.0.0.1:43129/"),
                    fallbackBaseUri: new Uri("http://127.0.0.1:43129/"),
                    handler: x360Handler,
                    timeout: TimeSpan.FromSeconds(8));
                var original = new OriginalXboxMetadataClient(
                    new HttpClient(originalHandler),
                    Path.Combine(root, "metadata-cache"));

                using var form = new MainForm(
                    new AppSettings(),
                    x360DbClient: x360,
                    originalXboxMetadataClient: original);

                GetPrivateField<TextBox>(form, "_titleIdBox").Text = TitleId;
                GetPrivateField<TextBox>(form, "_gameDataPathBox").Text = gameData;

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
        thread.Name = "Aurorix screenshot archive UI scenario";
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            Assert.True(thread.Join(TimeSpan.FromMinutes(2)),
                "The screenshot archive workflow did not finish within two minutes.");
            if (failure is not null)
                ExceptionDispatchInfo.Capture(failure).Throw();
            return result ?? throw new InvalidOperationException("The screenshot archive workflow produced no result.");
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
