using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Windows.Forms;
using AuroraAssetTool;
using AuroraAssetTool.AssetFormat;
using AuroraAssetTool.Forms;
using Xunit;

namespace Aurorix.UiTests;

public sealed class DownloadAllArtworkWorkflowTests
{
    [Fact]
    public void DownloadAllArtwork_keeps_successful_slots_and_reports_the_failed_slot()
    {
        Exception? failure = null;
        string completionStatus = string.Empty;
        string root = Path.Combine(Path.GetTempPath(), "AurorixDownloadAllArtworkUiTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string gameData = Path.Combine(root, "GameData");
        string gameFolder = Path.Combine(gameData, "12345678_ABCDEF12");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(gameFolder);

        bool previousUiTestMode = AppSettings.IsUiTestMode;
        string? previousSkipOriginal = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA");
        AppSettings.IsUiTestMode = true;
        Environment.SetEnvironmentVariable("AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA", "1");

        byte[] imageBytes = CreatePng(Color.CadetBlue);
        var handler = new DelegateHandler((request, _) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/info.json", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(JsonResponse("""
                    {"title":{"full":"Fixture Xbox 360 Game","reduced":"Fixture Game"},"artwork":{"gallery":[]}}
                    """));
            }

            if (path.EndsWith("/artwork/icon.png", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith("/artwork/background.jpg", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(ImageResponse(imageBytes));

            if (path.EndsWith("/artwork/banner.png", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var x360Db = new X360DbClient(
            primaryBaseUri: new Uri("https://x360db.fixture/Resources/Lib/"),
            fallbackBaseUri: new Uri("https://x360db.fixture/Resources/Lib/"),
            handler: handler);
        var originalMetadata = new OriginalXboxMetadataClient(
            new HttpClient(new DelegateHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)))),
            Path.Combine(appData, "OriginalXboxCache"));
        var originalArtwork = new OriginalXboxArtworkClient(
            baseUri: new Uri("http://127.0.0.1:43128/mobcat/"),
            handler: new DelegateHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))),
            launchBoxBaseUri: new Uri("http://127.0.0.1:43128/launchbox/"),
            launchBoxHandler: new DelegateHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))));

        var thread = new Thread(() =>
        {
            try
            {
                using var form = new MainForm(
                    new AppSettings(),
                    x360DbClient: x360Db,
                    originalXboxMetadataClient: originalMetadata,
                    originalXboxArtworkClient: originalArtwork);
                var pathInput = GetPrivateField<TextBox>(form, "_gameDataPathBox");
                var titleIdInput = GetPrivateField<TextBox>(form, "_titleIdBox");
                var downloadButton = GetPrivateField<Button>(form, "_downloadAllArtworkButton");
                var scanButton = GetPrivateField<Button>(form, "_scanGamesButton");
                var gameSelector = GetPrivateField<ComboBox>(form, "_gameSelector");
                var status = GetPrivateField<Label>(form, "_onlineStatusLabel");

                form.Shown += async (_, _) =>
                {
                    pathInput.Text = gameData;
                    scanButton.PerformClick();
                    bool scanned = await WaitUntilAsync(
                        () => titleIdInput.Text.Equals("12345678", StringComparison.OrdinalIgnoreCase) &&
                              gameSelector.SelectedItem?.GetType().GetProperty("TitleId")?.GetValue(gameSelector.SelectedItem)?
                                  .ToString()?.Equals("12345678", StringComparison.OrdinalIgnoreCase) == true,
                        TimeSpan.FromSeconds(15));
                    if (!scanned)
                    {
                        string selectedTitleId = gameSelector.SelectedItem?.GetType().GetProperty("TitleId")?
                            .GetValue(gameSelector.SelectedItem)?.ToString() ?? "(none)";
                        failure = new InvalidOperationException(
                            $"GameData scan did not select the fixture title. Games: {gameSelector.Items.Count}; " +
                            $"Selected Title ID: {selectedTitleId}; Title ID field: {titleIdInput.Text}");
                        form.Close();
                        return;
                    }
                    // Download All Artwork lives on the Online Assets tab. PerformClick
                    // does nothing for a control on a non-selected tab, so select it first.
                    var tabs = GetPrivateField<TabControl>(form, "_tabs");
                    var onlineAssetsPage = tabs.TabPages.Cast<TabPage>()
                        .Single(page => page.Text.Equals("Online Assets", StringComparison.Ordinal));
                    tabs.SelectedTab = onlineAssetsPage;
                    bool ready = await WaitUntilAsync(
                        () => downloadButton.Visible && downloadButton.Enabled && downloadButton.IsHandleCreated,
                        TimeSpan.FromSeconds(15));
                    if (!ready)
                    {
                        failure = new TimeoutException(
                            $"Download All Artwork button never became ready. Visible: {downloadButton.Visible}; " +
                            $"Enabled: {downloadButton.Enabled}; Selected tab: {tabs.SelectedTab?.Text}; Status: {status.Text}");
                        form.Close();
                        return;
                    }

                    downloadButton.PerformClick();
                    bool completed = await WaitUntilAsync(
                        () => status.Text.Contains("Download All Artwork finished", StringComparison.Ordinal),
                        TimeSpan.FromSeconds(45));
                    if (!completed)
                    {
                        failure = new TimeoutException(
                            $"Download All Artwork did not finish. Status: '{status.Text}'. " +
                            $"Button enabled: {downloadButton.Enabled}; selected tab: {tabs.SelectedTab?.Text}");
                    }
                    else
                    {
                        // Capture the final UI value before closing/disposal. Accessing
                        // disposed WinForms controls after Application.Run can return an
                        // empty Text value on hosted Windows runners.
                        completionStatus = status.Text;
                    }
                    form.Close();
                };

                Application.Run(form);

                if (failure is not null)
                    ExceptionDispatchInfo.Capture(failure).Throw();

                string sharedAssetPath = Path.Combine(gameFolder, "GL12345678.asset");
                string backgroundAssetPath = Path.Combine(gameFolder, "BK12345678.asset");
                Assert.True(File.Exists(sharedAssetPath), $"The successful icon should create the shared GL asset. Status: {completionStatus}");
                Assert.True(File.Exists(backgroundAssetPath), $"The successful background should create the BK asset. Status: {completionStatus}");

                var sharedAsset = AssetFile.LoadOrCreatePreservingExisting(sharedAssetPath);
                using (var icon = sharedAsset.GetImage(AssetType.Icon))
                    Assert.NotNull(icon);
                using (var banner = sharedAsset.GetImage(AssetType.Banner))
                    Assert.Null(banner);

                var backgroundAsset = AssetFile.LoadOrCreatePreservingExisting(backgroundAssetPath);
                using (var background = backgroundAsset.GetImage(AssetType.Background))
                    Assert.NotNull(background);

                Assert.Contains("2 downloaded", completionStatus, StringComparison.Ordinal);
                Assert.Contains("1 unavailable or failed", completionStatus, StringComparison.Ordinal);
                Assert.Contains("Banner:", completionStatus, StringComparison.Ordinal);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)),
            "Download All Artwork UI workflow did not finish within two minutes.");

        Environment.SetEnvironmentVariable("AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA", previousSkipOriginal);
        AppSettings.IsUiTestMode = previousUiTestMode;
        try { Directory.Delete(root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static T GetPrivateField<T>(object instance, string name) where T : class =>
        (T)(instance.GetType().GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(instance)
            ?? throw new InvalidOperationException($"Field '{name}' was not found."));

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            if (condition())
                return true;
            await Task.Delay(50);
        }

        return condition();
    }

    private static byte[] CreatePng(Color color)
    {
        using var bitmap = new Bitmap(16, 16);
        using (var graphics = Graphics.FromImage(bitmap))
            graphics.Clear(color);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private static HttpResponseMessage ImageResponse(byte[] bytes) =>
        new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes),
        };

    private sealed class DelegateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }
}
