using System.Collections.Concurrent;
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
using FlaUI.Core;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Xunit;

namespace Aurorix.UiTests;

public sealed class ScreenshotBatchCancellationWorkflowTests
{
    [Theory]
    [InlineData("primary-lookup")]
    [InlineData("primary-image")]
    [InlineData("igdb-search")]
    public void Multi_game_batch_cancel_button_stops_the_active_provider_stage(
        string cancellationStage)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunWorkflow(cancellationStage); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)),
            $"Multi-game screenshot batch cancellation test '{cancellationStage}' did not finish within three minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunWorkflow(string cancellationStage)
    {
        string root = Path.Combine(Path.GetTempPath(), "AurorixScreenshotBatchCancelUiTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string gameData = Path.Combine(root, "GameData");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(Path.Combine(gameData, "12345678_ABCDEF12"));
        Directory.CreateDirectory(Path.Combine(gameData, "87654321_ABCDEF12"));

        bool previousUiTestMode = AppSettings.IsUiTestMode;
        string? previousSkipOriginal = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA");
        AppSettings.IsUiTestMode = true;
        Environment.SetEnvironmentVariable("AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA", "1");

        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new ConcurrentQueue<string>();
        int batchRequestsEnabled = 0;
        var x360Handler = new DelegateHandler(async (request, requestToken) =>
        {
            string uri = request.RequestUri!.ToString();
            string path = request.RequestUri.AbsolutePath;
            bool batchRequestActive = Volatile.Read(ref batchRequestsEnabled) == 1;
            if (batchRequestActive)
                requests.Enqueue(uri);
            bool targetBatchRequest = batchRequestActive;

            if (targetBatchRequest &&
                cancellationStage == "primary-lookup" &&
                path.EndsWith("/info.json", StringComparison.OrdinalIgnoreCase))
            {
                requestStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, requestToken);
            }

            if (path.EndsWith("/info.json", StringComparison.OrdinalIgnoreCase))
            {
                string gallery = targetBatchRequest && cancellationStage == "primary-image"
                    ? """["https://download.xbox.com/fixture/primary.jpg"]"""
                    : "[]";
                return JsonResponse($$"""
                    {
                      "title":{"full":"Fixture Xbox 360 Game","reduced":"Fixture Game"},
                      "artwork":{"gallery":{{gallery}}}
                    }
                    """);
            }

            if (Volatile.Read(ref batchRequestsEnabled) == 1 &&
                cancellationStage == "primary-image" &&
                (request.RequestUri.Host.Equals("download-ssl.xbox.com", StringComparison.OrdinalIgnoreCase) ||
                 request.RequestUri.Host.Equals("download.xbox.com", StringComparison.OrdinalIgnoreCase)))
            {
                requestStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, requestToken);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var igdbHandler = new DelegateHandler(async (request, requestToken) =>
        {
            string uri = request.RequestUri!.ToString();
            if (Volatile.Read(ref batchRequestsEnabled) == 1)
                requests.Enqueue(uri);
            if (request.RequestUri.Host.Equals("id.twitch.tv", StringComparison.OrdinalIgnoreCase))
                return JsonResponse("""{"access_token":"fixture-token","expires_in":3600}""");

            if (Volatile.Read(ref batchRequestsEnabled) == 1 &&
                cancellationStage == "igdb-search" &&
                request.RequestUri.Host.Equals("api.igdb.com", StringComparison.OrdinalIgnoreCase))
            {
                requestStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, requestToken);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var x360Db = new X360DbClient(
            primaryBaseUri: new Uri("https://x360db.fixture/Resources/Lib/"),
            fallbackBaseUri: new Uri("https://x360db.fixture/Resources/Lib/"),
            handler: x360Handler);
        var igdb = new IgdbClient("fixture-client-id", "fixture-client-secret", handler: igdbHandler);
        var originalMetadata = new OriginalXboxMetadataClient(
            new HttpClient(new DelegateHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)))),
            Path.Combine(appData, "OriginalXboxCache"));
        var originalArtwork = new OriginalXboxArtworkClient(
            baseUri: new Uri("http://127.0.0.1:43129/mobcat/"),
            handler: new DelegateHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))),
            launchBoxBaseUri: new Uri("http://127.0.0.1:43129/launchbox/"),
            launchBoxHandler: new DelegateHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))));

        MainForm? formInstance = null;
        Exception? appFailure = null;
        var appThread = new Thread(() =>
        {
            try
            {
                formInstance = new MainForm(
                    new AppSettings(),
                    x360DbClient: x360Db,
                    originalXboxMetadataClient: originalMetadata,
                    originalXboxArtworkClient: originalArtwork,
                    igdbClient: igdb);
                formInstance.Text = "Aurorix Screenshot Batch Cancellation Fixture";
                formInstance.Shown += (_, _) =>
                {
                    GetPrivateField<TextBox>(formInstance, "_gameDataPathBox").Text = gameData;
                    Type gameEntryType = typeof(MainForm).GetNestedType(
                        "GameEntry", System.Reflection.BindingFlags.NonPublic)
                        ?? throw new InvalidOperationException("The game selector entry type was not found.");
                    var constructor = gameEntryType.GetConstructors(
                        System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.Public |
                        System.Reflection.BindingFlags.NonPublic).Single();
                    object entry = constructor.Invoke(new object[]
                    {
                        "12345678",
                        "Fixture Xbox 360 Game (12345678)"
                    });
                    var selector = GetPrivateField<ComboBox>(formInstance, "_gameSelector");
                    selector.Items.Add(entry);
                    selector.SelectedIndex = 0;
                };
                System.Windows.Forms.Application.Run(formInstance);
            }
            catch (Exception ex)
            {
                appFailure = ex;
            }
        });
        appThread.SetApartmentState(ApartmentState.STA);
        appThread.Start();

        try
        {
            using var automation = new UIA3Automation();
            var desktop = automation.GetDesktop();
            var mainWindow = WaitForElement(
                desktop,
                cf => cf.ByName("Aurorix Screenshot Batch Cancellation Fixture").And(cf.ByControlType(ControlType.Window)),
                TimeSpan.FromSeconds(30));
            Assert.NotNull(mainWindow);

            // Select the tab and invoke the actual WinForms button on its owning
            // UI thread. The hosted Windows UIA tree intermittently omits controls
            // inside the tab's wrapped FlowLayoutPanel, even while they are visible.
            InvokeOnUiThread(formInstance!, () =>
            {
                var tabs = GetPrivateField<TabControl>(formInstance!, "_tabs");
                TabPage onlineAssetsPage = tabs.TabPages.Cast<TabPage>()
                    .Single(page => page.Text.Equals("Online Assets", StringComparison.Ordinal));
                tabs.SelectedTab = onlineAssetsPage;
                GetPrivateField<Button>(formInstance!, "_batchDownloadScreenshotsButton").PerformClick();
                return true;
            });

            var confirmation = WaitForElement(
                desktop,
                cf => cf.ByName("Confirm batch screenshot download").And(cf.ByControlType(ControlType.Window)),
                TimeSpan.FromSeconds(10));
            if (confirmation is null)
            {
                string visibleWindows = string.Join(" | ", desktop.FindAllDescendants(cf =>
                    cf.ByControlType(ControlType.Window)).Select(window => window.Name));
                throw new InvalidOperationException(
                    $"Batch confirmation dialog did not appear. Visible windows: {visibleWindows}");
            }
            var yesButton = confirmation!.FindFirstDescendant(cf =>
                cf.ByName("Yes").And(cf.ByControlType(ControlType.Button)));
            Assert.NotNull(yesButton);
            Volatile.Write(ref batchRequestsEnabled, 1);
            yesButton!.Click();

            try
            {
                requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
            }
            catch (TimeoutException ex)
            {
                string observedRequests = string.Join(Environment.NewLine, requests);
                string uiState = "unavailable";
                try
                {
                    uiState = InvokeOnUiThread(formInstance!, () =>
                    {
                        string status = GetPrivateField<Label>(formInstance!, "_onlineStatusLabel").Text;
                        string titleId = GetPrivateField<TextBox>(formInstance!, "_titleIdBox").Text;
                        string dialog = FindProgressForm()?.Text ?? "progress dialog not found";
                        return $"Title ID: {titleId}; status: '{status}'; dialog: '{dialog}'";
                    });
                }
                catch (Exception stateError)
                {
                    uiState = $"Could not inspect UI: {stateError.Message}";
                }

                throw new TimeoutException(
                    $"No fixture request reached the expected '{cancellationStage}' stage. " +
                    $"Observed requests: [{observedRequests}]. UI state: {uiState}. " +
                    $"Application error: {appFailure?.ToString() ?? "none"}",
                    ex);
            }

            // The modal progress dialog is a real WinForms window, but UIA does not
            // consistently expose its child controls on hosted Windows runner images.
            // Drive the actual Cancel/Close button on the UI thread instead of relying
            // on a runner-specific AutomationId mapping.
            Assert.True(WaitUntil(
                () => InvokeOnUiThread(formInstance!, () => FindProgressForm() is not null),
                TimeSpan.FromSeconds(20)),
                "The screenshot batch progress dialog was not shown after the provider request started.");

            InvokeOnUiThread(formInstance!, () =>
            {
                Form progress = FindProgressForm()
                    ?? throw new InvalidOperationException("The screenshot batch progress dialog disappeared before cancellation.");
                GetPrivateField<Button>(progress, "_cancelButton").PerformClick();
                return true;
            });

            Assert.True(WaitUntil(
                () => InvokeOnUiThread(formInstance!, () =>
                {
                    Form? progress = FindProgressForm();
                    return progress is not null &&
                        GetPrivateField<Label>(progress, "_summaryLabel").Text.Contains(
                            "1 cancelled, 1 not started", StringComparison.OrdinalIgnoreCase);
                }),
                TimeSpan.FromSeconds(20)),
                "Batch did not report the current game as cancelled and the next game as not started.");

            string summaryText = InvokeOnUiThread(formInstance!, () =>
                GetPrivateField<Label>(FindProgressForm()!, "_summaryLabel").Text);
            Assert.Contains("cancelled", summaryText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("1 not started", summaryText, StringComparison.OrdinalIgnoreCase);

            InvokeOnUiThread(formInstance!, () =>
            {
                Form progress = FindProgressForm()
                    ?? throw new InvalidOperationException("The completed screenshot batch dialog was not available to close.");
                GetPrivateField<Button>(progress, "_cancelButton").PerformClick();
                return true;
            });

            if (formInstance is not null && !formInstance.IsDisposed)
                formInstance.BeginInvoke((MethodInvoker)(() => formInstance.Close()));
            Assert.True(appThread.Join(TimeSpan.FromSeconds(15)),
                "Aurorix did not close after the screenshot batch completed.");
            if (appFailure is not null)
                ExceptionDispatchInfo.Capture(appFailure).Throw();

            Assert.Contains(requests, request => request.Contains("12345678", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(requests, request => request.Contains("87654321", StringComparison.OrdinalIgnoreCase));
            Assert.False(File.Exists(Path.Combine(gameData, "12345678_ABCDEF12", "SS12345678.asset")));

            if (cancellationStage == "primary-lookup")
            {
                Assert.DoesNotContain(requests, request => request.Contains("download-ssl.xbox.com", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(requests, request => request.Contains("id.twitch.tv", StringComparison.OrdinalIgnoreCase));
            }
            else if (cancellationStage == "primary-image")
            {
                Assert.Contains(requests, request => request.Contains("download-ssl.xbox.com", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(requests, request => request.Contains("id.twitch.tv", StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                Assert.Contains(requests, request => request.Contains("api.igdb.com", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(requests, request => request.Contains("images.igdb.com", StringComparison.OrdinalIgnoreCase));
            }
        }
        finally
        {
            try
            {
                if (formInstance is not null && !formInstance.IsDisposed)
                    formInstance.BeginInvoke((MethodInvoker)(() => formInstance.Close()));
            }
            catch (InvalidOperationException) { }

            if (appThread.IsAlive)
                appThread.Join(TimeSpan.FromSeconds(10));

            Environment.SetEnvironmentVariable("AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA", previousSkipOriginal);
            AppSettings.IsUiTestMode = previousUiTestMode;
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static T GetPrivateField<T>(object instance, string name) where T : class =>
        (T)(instance.GetType().GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(instance)
            ?? throw new InvalidOperationException($"Field '{name}' was not found."));

    private static Form? FindProgressForm() =>
        System.Windows.Forms.Application.OpenForms.Cast<Form>()
            .FirstOrDefault(form => form.GetType().Name.Equals(
                "ScreenshotBatchProgressForm", StringComparison.Ordinal));

    private static T InvokeOnUiThread<T>(MainForm form, Func<T> action)
    {
        if (form.IsDisposed || !form.IsHandleCreated)
            throw new InvalidOperationException("The Aurorix main window closed during the batch cancellation test.");

        T? result = default;
        form.Invoke((MethodInvoker)(() => result = action()));
        return result!;
    }

    private static FlaUI.Core.AutomationElements.AutomationElement? WaitForElement(
        FlaUI.Core.AutomationElements.AutomationElement parent,
        Func<FlaUI.Core.Conditions.ConditionFactory, FlaUI.Core.Conditions.ConditionBase> condition,
        TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            var element = parent.FindFirstDescendant(condition);
            if (element is not null)
                return element;
            Thread.Sleep(100);
        }

        return null;
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            if (condition())
                return true;
            Thread.Sleep(100);
        }

        return condition();
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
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
