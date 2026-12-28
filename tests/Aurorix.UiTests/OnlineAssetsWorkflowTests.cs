using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using AuroraAssetTool.AssetFormat;
using FlaUI.Core;
using Application = FlaUI.Core.Application;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.UIA3;
using Xunit;

namespace Aurorix.UiTests;

public sealed class OnlineAssetsWorkflowTests
{
    [Fact]
    public void XboxUnity_search_browse_and_apply_cover_uses_fixture_server_and_saves_to_all_matching_folders()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunOnlineAssetsWorkflow(); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "Online Assets UI workflow did not finish within three minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void Use_this_cover_with_damaged_asset_reports_error_without_writing_or_disabling_button()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunOnlineAssetsWorkflow(damagedExistingCover: true); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "Damaged-cover UI workflow did not finish within three minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void XboxUnity_sidebar_thumbnails_are_loaded_only_when_visible()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunOnlineAssetsWorkflow(8); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "Lazy thumbnail UI workflow did not finish within three minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void XboxUnity_sidebar_thumbnail_retries_after_a_transient_failure()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunOnlineAssetsWorkflow(8, failThumbnailOnce: true); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "Thumbnail retry UI workflow did not finish within three minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void X360Db_download_saves_background_icon_and_banner_to_every_matching_folder()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunX360DbArtworkWorkflow(); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "x360db artwork UI workflow did not finish within three minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunX360DbArtworkWorkflow()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Aurorix executable was not found: {executable}");

        string root = Path.Combine(Path.GetTempPath(), "AurorixX360DbUiTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string gameData = Path.Combine(root, "GameData");
        string firstFolder = Path.Combine(gameData, "12345678_ABCDEF12");
        string secondFolder = Path.Combine(gameData, "12345678_ABCDEF13");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(firstFolder);
        Directory.CreateDirectory(secondFolder);

        using var fixtureServer = new XboxUnityFixtureServer();
        fixtureServer.Start();
        AssertFixtureServerReady(fixtureServer);

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add("--ui-test");
        startInfo.Environment["APPDATA"] = appData;
        startInfo.Environment["AURORIX_UI_TEST_SETTINGS_DIRECTORY"] = appData;
        startInfo.Environment["AURORIX_UI_TEST_XBOXUNITY_BASE_URL"] = fixtureServer.BaseUri.ToString();
        startInfo.Environment["AURORIX_UI_TEST_ARCHIVE_BASE_URL"] = fixtureServer.ArchiveBaseUri.ToString();
        startInfo.Environment["AURORIX_UI_TEST_X360DB_BASE_URL"] = fixtureServer.BaseUri.ToString();
        startInfo.Environment["AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA"] = "1";

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Aurorix.");

        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
            var desktop = automation.GetDesktop();
            // Scope the main window to the process started by this test. Searching the
            // global desktop can accidentally attach to a leftover window from another test.
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);

            var gameDataInput = window!.FindFirstDescendant(cf => cf.ByAutomationId("GameDataPath"));
            var titleIdInput = window.FindFirstDescendant(cf => cf.ByAutomationId("TitleId"));
            Assert.NotNull(gameDataInput);
            Assert.NotNull(titleIdInput);
            gameDataInput!.Patterns.Value.Pattern.SetValue(gameData);
            titleIdInput!.Patterns.Value.Pattern.SetValue("12345678");

            var onlineTab = WaitForElement(window,
                cf => cf.ByName("Online Assets").And(cf.ByControlType(ControlType.TabItem)),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(onlineTab);
            onlineTab!.Click();

            var status = WaitForElement(window, cf => cf.ByAutomationId("OnlineAssetsStatus"), TimeSpan.FromSeconds(10));
            Assert.NotNull(status);

            var downloadAllButton = WaitForElement(window,
                cf => cf.ByAutomationId("DownloadAllArtwork"), TimeSpan.FromSeconds(10));
            Assert.NotNull(downloadAllButton);

            // Fail one of the three independent requests. The other two must be saved,
            // and the UI must report partial failure rather than success.
            fixtureServer.FailBackground = true;
            downloadAllButton!.Click();
            Assert.True(WaitUntil(
                () => SafeName(status!).Contains("2 downloaded, 0 already valid, 1 unavailable or failed.", StringComparison.Ordinal),
                TimeSpan.FromSeconds(30)),
                $"The partial artwork download did not report its failure accurately. Status: {SafeName(status!)}. Requests: {string.Join(" | ", fixtureServer.Requests)}. Server errors: {string.Join(" | ", fixtureServer.ServerErrors)}");

            Assert.False(File.Exists(Path.Combine(firstFolder, "BK12345678.asset")),
                "A failed Background response must not create an empty asset file.");
            VerifySavedArtwork(Path.Combine(firstFolder, "GL12345678.asset"), AssetType.Icon,
                Color.FromArgb(255, 220, 80, 40));
            VerifySavedArtwork(Path.Combine(firstFolder, "GL12345678.asset"), AssetType.Banner,
                Color.FromArgb(255, 40, 190, 90));
            VerifySavedArtwork(Path.Combine(secondFolder, "GL12345678.asset"), AssetType.Icon,
                Color.FromArgb(255, 220, 80, 40));
            VerifySavedArtwork(Path.Combine(secondFolder, "GL12345678.asset"), AssetType.Banner,
                Color.FromArgb(255, 40, 190, 90));

            Assert.Contains(fixtureServer.Requests, request => request.Contains("/titles/12345678/artwork/background.jpg", StringComparison.Ordinal));
            Assert.Contains(fixtureServer.Requests, request => request.Contains("/titles/12345678/artwork/icon.png", StringComparison.Ordinal));
            Assert.Contains(fixtureServer.Requests, request => request.Contains("/titles/12345678/artwork/banner.png", StringComparison.Ordinal));

            // Retry with Background restored. The valid Icon and Banner slots are cached and
            // must not be downloaded again.
            fixtureServer.FailBackground = false;
            fixtureServer.ClearRequests();
            downloadAllButton.Click();
            Assert.True(WaitUntil(
                () => SafeName(status!).Contains("1 downloaded, 2 already valid, 0 unavailable or failed.", StringComparison.Ordinal),
                TimeSpan.FromSeconds(30)),
                $"The retry did not skip the two valid slots. Status: {SafeName(status!)}. Requests: {string.Join(" | ", fixtureServer.Requests)}.");

            VerifySavedArtwork(Path.Combine(firstFolder, "BK12345678.asset"), AssetType.Background,
                Color.FromArgb(255, 32, 160, 224));
            VerifySavedArtwork(Path.Combine(secondFolder, "BK12345678.asset"), AssetType.Background,
                Color.FromArgb(255, 32, 160, 224));
            Assert.Contains(fixtureServer.Requests, request => request.Contains("/titles/12345678/artwork/background.jpg", StringComparison.Ordinal));
            Assert.DoesNotContain(fixtureServer.Requests, request => request.Contains("/titles/12345678/artwork/icon.png", StringComparison.Ordinal));
            Assert.DoesNotContain(fixtureServer.Requests, request => request.Contains("/titles/12345678/artwork/banner.png", StringComparison.Ordinal));

            // Once all three images are valid, a new click should perform metadata matching
            // but no artwork downloads.
            fixtureServer.ClearRequests();
            downloadAllButton.Click();
            Assert.True(WaitUntil(
                () => SafeName(status!).Contains("0 downloaded, 3 already valid, 0 unavailable or failed.", StringComparison.Ordinal),
                TimeSpan.FromSeconds(30)),
                $"The complete artwork cache was not reused. Status: {SafeName(status!)}.");
            Assert.DoesNotContain(fixtureServer.Requests, request => request.Contains("/artwork/", StringComparison.Ordinal));

        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    if (!process.WaitForExit(5000))
                        process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException) { }

            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Screenshot_fetch_without_title_id_reports_validation_instead_of_false_success()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunScreenshotTitleIdValidationWorkflow(); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "Screenshot validation UI workflow did not finish within two minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunScreenshotTitleIdValidationWorkflow()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Aurorix executable was not found: {executable}");

        string appData = Path.Combine(Path.GetTempPath(), "AurorixScreenshotValidationUiTest", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(appData);
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add("--ui-test");
        startInfo.Environment["APPDATA"] = appData;
        startInfo.Environment["AURORIX_UI_TEST_SETTINGS_DIRECTORY"] = appData;
        startInfo.Environment["AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA"] = "1";

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Aurorix.");

        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);

            var onlineTab = WaitForElement(window!,
                cf => cf.ByName("Online Assets").And(cf.ByControlType(ControlType.TabItem)),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(onlineTab);
            onlineTab!.Click();

            var button = WaitForElement(window, cf => cf.ByAutomationId("GetScreenshots"), TimeSpan.FromSeconds(10));
            var status = WaitForElement(window, cf => cf.ByAutomationId("OnlineAssetsStatus"), TimeSpan.FromSeconds(10));
            Assert.NotNull(button);
            Assert.NotNull(status);

            button!.Click();
            Assert.True(WaitUntil(
                () => SafeName(status!).Contains("8-character hexadecimal Title ID", StringComparison.Ordinal),
                TimeSpan.FromSeconds(5)),
                $"Screenshot lookup did not report the missing Title ID. Status: {SafeName(status!)}.");
            Assert.DoesNotContain("loaded successfully", SafeName(status!), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Saved", SafeName(status!), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    if (!process.WaitForExit(5000))
                        process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException) { }

            try { Directory.Delete(appData, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void VerifySavedArtwork(string path, AssetType type, Color expectedColor)
    {
        Assert.True(File.Exists(path), $"The artwork asset was not created: {path}");
        var asset = AssetFile.LoadOrCreate(path, out bool damaged);
        Assert.False(damaged, $"The saved asset was reported as damaged: {path}");
        Assert.True(asset.HasImage(type), $"The saved asset has no {type} image: {path}");

        using Bitmap? decoded = asset.GetImage(type);
        Assert.NotNull(decoded);
        Color pixel = decoded!.GetPixel(decoded.Width / 2, decoded.Height / 2);
        Assert.InRange(Math.Abs(pixel.R - expectedColor.R), 0, 24);
        Assert.InRange(Math.Abs(pixel.G - expectedColor.G), 0, 24);
        Assert.InRange(Math.Abs(pixel.B - expectedColor.B), 0, 24);
        Assert.Equal(expectedColor.A, pixel.A);
    }

    private static void RunOnlineAssetsWorkflow(int coverCount = 3, bool failThumbnailOnce = false, bool damagedExistingCover = false)
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Aurorix executable was not found: {executable}");

        string root = Path.Combine(Path.GetTempPath(), "AurorixOnlineAssetsUiTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string localAppData = Path.Combine(root, "LocalAppData");
        string networkLog = Path.Combine(
            localAppData, "AuroraAssetTool", "Logs", "artwork-network.log");
        string gameData = Path.Combine(root, "GameData");
        string firstFolder = Path.Combine(gameData, "12345678_ABCDEF12");
        string secondFolder = Path.Combine(gameData, "12345678_ABCDEF13");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(localAppData);
        Directory.CreateDirectory(firstFolder);
        Directory.CreateDirectory(secondFolder);

        using var fixtureServer = new XboxUnityFixtureServer
        {
            CoverCount = coverCount,
            FailThumbnailFirstTwoRequestsForCoverId = failThumbnailOnce ? (100 + coverCount).ToString() : null
        };
        fixtureServer.Start();

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add("--ui-test");
        startInfo.Environment["APPDATA"] = appData;
        startInfo.Environment["LOCALAPPDATA"] = localAppData;
        startInfo.Environment["AURORIX_UI_TEST_NETWORK_DIAGNOSTICS_PATH"] = networkLog;
        startInfo.Environment["AURORIX_UI_TEST_SETTINGS_DIRECTORY"] = appData;
        startInfo.Environment["AURORIX_UI_TEST_XBOXUNITY_BASE_URL"] = fixtureServer.BaseUri.ToString();
        startInfo.Environment["AURORIX_UI_TEST_ARCHIVE_BASE_URL"] = fixtureServer.ArchiveBaseUri.ToString();

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Aurorix.");

        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
            var desktop = automation.GetDesktop();
            // Scope the main window to the process started by this test. Searching the
            // global desktop can accidentally attach to a leftover window from another test.
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);

            var gameDataInput = window!.FindFirstDescendant(cf => cf.ByAutomationId("GameDataPath"));
            var titleIdInput = window.FindFirstDescendant(cf => cf.ByAutomationId("TitleId"));
            Assert.NotNull(gameDataInput);
            Assert.NotNull(titleIdInput);
            gameDataInput!.Patterns.Value.Pattern.SetValue(gameData);
            titleIdInput!.Patterns.Value.Pattern.SetValue("12345678");

            var onlineTab = WaitForElement(window,
                cf => cf.ByName("Online Assets").And(cf.ByControlType(ControlType.TabItem)),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(onlineTab);
            onlineTab!.Click();

            var searchButton = WaitForElement(window, cf => cf.ByAutomationId("SearchCovers"), TimeSpan.FromSeconds(10));
            Assert.NotNull(searchButton);
            searchButton!.Click();

            var status = WaitForElement(window, cf => cf.ByAutomationId("OnlineAssetsStatus"), TimeSpan.FromSeconds(10));
            var counter = WaitForElement(window, cf => cf.ByAutomationId("CoverCounter"), TimeSpan.FromSeconds(10));
            var previousButton = WaitForElement(window, cf => cf.ByAutomationId("PreviousCover"), TimeSpan.FromSeconds(10));
            var nextButton = WaitForElement(window, cf => cf.ByAutomationId("NextCover"), TimeSpan.FromSeconds(10));
            var useButton = WaitForElement(window, cf => cf.ByAutomationId("UseThisCover"), TimeSpan.FromSeconds(10));
            Assert.NotNull(status);
            Assert.NotNull(counter);
            Assert.NotNull(previousButton);
            Assert.NotNull(nextButton);
            Assert.NotNull(useButton);

            Assert.True(WaitUntil(() => SafeName(status!) == $"Found {coverCount} cover(s). Browse with Prev/Next or the list on the right.",
                TimeSpan.FromSeconds(15)),
                $"Search did not return the expected fixture results. Status: {SafeName(status!)}. Requests: {string.Join(" | ", fixtureServer.Requests)}. Server errors: {string.Join(" | ", fixtureServer.ServerErrors)}");
            Assert.True(WaitUntil(() => SafeName(counter!) == $"1 of {coverCount}", TimeSpan.FromSeconds(15)),
                $"The first result was not displayed. Counter: {SafeName(counter!)}");
            Assert.True(WaitUntil(() => useButton!.IsEnabled, TimeSpan.FromSeconds(15)),
                "The first cover preview did not finish loading.");

            // Verify the measured duration is anchored to the actual Search Covers click,
            // and ends only after the main preview and requested thumbnails have completed.
            Assert.True(WaitUntil(
                    () => File.Exists(networkLog) &&
                        File.ReadAllText(networkLog).Contains("GetArtCoversClicked", StringComparison.Ordinal) &&
                        File.ReadAllText(networkLog).Contains("ArtworkOperationCompleted", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(20)),
                "The Search Covers click-to-display network timing record was not written.");

            var operationEvents = new List<(
                string OperationId,
                string EventName,
                string TimestampUtc,
                double ElapsedMs,
                JsonElement Details)>();
            foreach (string line in File.ReadLines(networkLog))
            {
                using JsonDocument document = JsonDocument.Parse(line);
                JsonElement record = document.RootElement;
                operationEvents.Add((
                    record.GetProperty("operationId").GetString() ?? string.Empty,
                    record.GetProperty("eventName").GetString() ?? string.Empty,
                    record.GetProperty("timestampUtc").GetString() ?? string.Empty,
                    record.GetProperty("elapsedMilliseconds").GetDouble(),
                    record.TryGetProperty("details", out JsonElement details) ? details.Clone() : default));
            }

            var clickEvent = operationEvents.LastOrDefault(item => item.EventName == "GetArtCoversClicked");
            Assert.False(string.IsNullOrWhiteSpace(clickEvent.OperationId),
                "The network log did not contain the actual Get Art Covers click event.");
            var completionEvent = operationEvents.LastOrDefault(item =>
                item.OperationId == clickEvent.OperationId &&
                item.EventName == "ArtworkOperationCompleted");
            Assert.False(string.IsNullOrWhiteSpace(completionEvent.OperationId),
                "The click operation did not write a matching completion event.");
            double totalElapsedMs = completionEvent.Details.GetProperty("totalElapsedMilliseconds").GetDouble();
            Assert.True(totalElapsedMs > 0 && totalElapsedMs < 15_000,
                $"The fixture-backed Get Art Covers operation should complete within 15 seconds. Measured {totalElapsedMs:F1} ms.");

            int displayedThumbnailCount = operationEvents.Count(item =>
                item.OperationId == clickEvent.OperationId &&
                item.EventName == "ArtworkThumbnailDisplayed");
            Assert.True(displayedThumbnailCount > 0,
                "The click-to-completion record must not be written before a requested visible sidebar thumbnail is displayed.");
            Assert.Contains(operationEvents, item =>
                item.OperationId == clickEvent.OperationId &&
                item.EventName == "ArtworkDisplayedInApplication");

            // Preserve the measured click-to-visible duration with the Windows UI test
            // artifact so performance can be checked without requesting a screen recording.
            string testResultsDirectory =
                Environment.GetEnvironmentVariable("AURORIX_TEST_RESULTS_DIR") ??
                Path.Combine(Environment.CurrentDirectory, "TestResults");
            Directory.CreateDirectory(testResultsDirectory);
            string timingEvidencePath = Path.Combine(
                testResultsDirectory, "get-art-covers-ui-performance.json");
            File.WriteAllText(timingEvidencePath, JsonSerializer.Serialize(new
            {
                operationId = clickEvent.OperationId,
                titleId = "12345678",
                clickedAtUtc = clickEvent.TimestampUtc,
                completedAtUtc = completionEvent.TimestampUtc,
                totalElapsedMilliseconds = totalElapsedMs,
                requestAttempts = completionEvent.Details.GetProperty("requestAttempts").GetInt32(),
                responses = completionEvent.Details.GetProperty("responses").GetInt32(),
                retries = completionEvent.Details.GetProperty("retries").GetInt32(),
                transportFailures = completionEvent.Details.GetProperty("transportFailures").GetInt32(),
                httpStatusFailures = completionEvent.Details.GetProperty("httpStatusFailures").GetInt32(),
                displayedThumbnailCount,
                providers = completionEvent.Details.GetProperty("providers").Clone()
            }, new JsonSerializerOptions { WriteIndented = true }));

            if (coverCount > 3)
            {
                int initiallyDownloadedThumbnails = fixtureServer.Requests.Count(request =>
                    request.Contains("/Cover.php?", StringComparison.Ordinal) &&
                    request.Contains("size=small", StringComparison.Ordinal));
                Assert.True(initiallyDownloadedThumbnails > 0,
                    "The visible sidebar viewport did not start any thumbnail downloads.");
                Assert.True(initiallyDownloadedThumbnails < coverCount,
                    $"The initial search downloaded all {coverCount} thumbnails instead of only visible ones. Requests: {initiallyDownloadedThumbnails}.");

                // Navigate through the slideshow to the final result. ShowSlide scrolls the
                // matching sidebar button into view, which must trigger its lazy thumbnail.
                for (int index = 2; index <= coverCount; index++)
                {
                    nextButton!.Click();
                    Assert.True(WaitUntil(
                        () => SafeName(counter!) == $"{index} of {coverCount}" && useButton!.IsEnabled,
                        TimeSpan.FromSeconds(10)),
                        $"The slideshow did not finish displaying result {index} of {coverCount}.");
                }

                Assert.True(WaitUntil(
                    () => fixtureServer.Requests.Any(request =>
                        request.Contains("/Cover.php?", StringComparison.Ordinal) &&
                        request.Contains("size=small", StringComparison.Ordinal) &&
                        request.Contains($"cid={100 + coverCount}", StringComparison.Ordinal)),
                    TimeSpan.FromSeconds(10)),
                    "Navigating to the last result did not trigger its lazy thumbnail download.");

                if (failThumbnailOnce)
                {
                    string targetCoverId = (100 + coverCount).ToString();
                    Assert.True(WaitUntil(
                        () => fixtureServer.ThumbnailFailureCount == 2,
                        TimeSpan.FromSeconds(10)),
                        "The fixture did not inject the planned one-time thumbnail failure.");

                    // Move away and back. The failed request must no longer be marked as
                    // permanently started, so the newly visible thumbnail is requested again.
                    previousButton!.Click();
                    Assert.True(WaitUntil(
                        () => SafeName(counter!) == $"{coverCount - 1} of {coverCount}",
                        TimeSpan.FromSeconds(10)),
                        "The slideshow did not move away from the failed thumbnail.");
                    nextButton!.Click();
                    Assert.True(WaitUntil(
                        () => SafeName(counter!) == $"{coverCount} of {coverCount}",
                        TimeSpan.FromSeconds(10)),
                        "The slideshow did not return to the failed thumbnail.");
                    Assert.True(WaitUntil(
                        () => fixtureServer.Requests.Count(request =>
                            request.Contains("/Cover.php?", StringComparison.Ordinal) &&
                            request.Contains("size=small", StringComparison.Ordinal) &&
                            request.Contains($"cid={targetCoverId}", StringComparison.Ordinal)) == 3,
                        TimeSpan.FromSeconds(10)),
                        "The thumbnail should make exactly two provider attempts, then one UI-level retry after navigation.");
                }
                return;
            }

            Assert.False(previousButton!.IsEnabled, "Previous should be disabled on the first result.");
            Assert.True(nextButton!.IsEnabled, "Next should be enabled when multiple results exist.");

            nextButton.Click();
            Assert.True(WaitUntil(() => SafeName(counter!) == "2 of 3", TimeSpan.FromSeconds(10)),
                $"Next did not advance to result 2. Counter: {SafeName(counter!)}");

            previousButton.Click();
            Assert.True(WaitUntil(() => SafeName(counter!) == "1 of 3", TimeSpan.FromSeconds(10)),
                $"Previous did not return to result 1. Counter: {SafeName(counter!)}");

            var thirdThumbnail = WaitForElement(window,
                cf => cf.ByAutomationId("CoverThumbnail_3"),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(thirdThumbnail);
            thirdThumbnail!.Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView();
            Assert.False(thirdThumbnail.IsOffscreen, "The third cover thumbnail should be brought into the visible sidebar before clicking.");

            var thumbnailInvoke = thirdThumbnail.Patterns.Invoke.PatternOrDefault;
            if (thumbnailInvoke is not null)
                thumbnailInvoke.Invoke();
            else
                thirdThumbnail.Click();

            Assert.True(WaitUntil(() => SafeName(counter!) == "3 of 3", TimeSpan.FromSeconds(10)),
                $"Selecting a sidebar thumbnail did not show result 3. Counter: {SafeName(counter!)}");
            Assert.False(nextButton.IsEnabled, "Next should be disabled on the final result.");
            Assert.True(previousButton.IsEnabled, "Previous should be enabled on the final result.");

            previousButton.Click();
            Assert.True(WaitUntil(() => SafeName(counter!) == "2 of 3", TimeSpan.FromSeconds(10)),
                $"Previous did not return from result 3 to result 2. Counter: {SafeName(counter!)}");
            Assert.True(WaitUntil(() => useButton!.IsEnabled, TimeSpan.FromSeconds(15)),
                "The selected cover preview did not finish loading.");

            byte[] damagedAssetBytes = [0x41, 0x55, 0x52];
            string damagedAssetPath = Path.Combine(firstFolder, "GC12345678.asset");
            if (damagedExistingCover)
                File.WriteAllBytes(damagedAssetPath, damagedAssetBytes);
            int largeRequestsBeforeSave = fixtureServer.Requests.Count(request =>
                request.Contains("/Cover.php?", StringComparison.Ordinal) &&
                request.Contains("size=large", StringComparison.Ordinal));

            useButton!.Click();

            // The application must ask before overwriting an existing GC asset.
            var confirmDialog = WaitForElement(desktop,
                cf => cf.ByName("Confirm").And(cf.ByControlType(ControlType.Window)),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(confirmDialog);
            var yesButton = WaitForElement(confirmDialog!,
                cf => cf.ByName("Yes").And(cf.ByControlType(ControlType.Button)),
                TimeSpan.FromSeconds(5));
            Assert.NotNull(yesButton);
            yesButton!.Click();

            if (damagedExistingCover)
            {
                Assert.True(WaitUntil(
                    () => SafeName(status!).Contains("damaged", StringComparison.OrdinalIgnoreCase) &&
                          SafeName(status!).Contains("GC12345678.asset", StringComparison.OrdinalIgnoreCase),
                    TimeSpan.FromSeconds(10)),
                    $"The damaged asset was not reported clearly. Status: {SafeName(status!)}");
                Assert.True(WaitUntil(() => useButton!.IsEnabled, TimeSpan.FromSeconds(5)),
                    "Use this cover remained disabled after rejecting a damaged asset.");
                Assert.Equal(damagedAssetBytes, File.ReadAllBytes(damagedAssetPath));
                Assert.False(File.Exists(Path.Combine(secondFolder, "GC12345678.asset")),
                    "No other matching folder should be written when preflight finds a damaged asset.");
                Assert.Equal(largeRequestsBeforeSave, fixtureServer.Requests.Count(request =>
                    request.Contains("/Cover.php?", StringComparison.Ordinal) &&
                    request.Contains("size=large", StringComparison.Ordinal)));
                return;
            }

            Assert.True(WaitUntil(() => SafeName(status!) == "Saved cover for 12345678 to 2/2 matching folders.",
                TimeSpan.FromSeconds(20)), $"Cover was not saved successfully. Status: {SafeName(status!)}");

            string assetName = "GC12345678.asset";
            VerifySavedCover(Path.Combine(firstFolder, assetName), Color.FromArgb(255, 220, 80, 40));
            VerifySavedCover(Path.Combine(secondFolder, assetName), Color.FromArgb(255, 220, 80, 40));

            Assert.Contains(fixtureServer.Requests, request => request.Contains("/CoverInfo.php?titleid=12345678", StringComparison.Ordinal));
            Assert.Contains(fixtureServer.Requests, request => request.Contains("cid=102", StringComparison.Ordinal));
            Assert.True(WaitUntil(() => fixtureServer.Requests.Any(request => request.Contains("size=small", StringComparison.Ordinal)),
                TimeSpan.FromSeconds(10)), "The sidebar did not request thumbnail-sized cover images.");
            Assert.Contains(fixtureServer.Requests, request => request.Contains("size=large", StringComparison.Ordinal));

            // A later search with no results must clear the previous slideshow and disable saving.
            titleIdInput.Patterns.Value.Pattern.SetValue("87654321");
            searchButton.Click();
            Assert.True(WaitUntil(() => SafeName(status!) == "No covers found.",
                TimeSpan.FromSeconds(15)), $"Empty search did not clear the previous results. Status: {SafeName(status!)}");
            Assert.Equal("No covers found", SafeName(counter!));
            Assert.False(useButton.IsEnabled, "Use this cover must be disabled after an empty search.");
            Assert.False(previousButton.IsEnabled, "Previous must be disabled after an empty search.");
            Assert.False(nextButton.IsEnabled, "Next must be disabled after an empty search.");
            Assert.Contains(fixtureServer.Requests, request => request.Contains("/CoverInfo.php?titleid=87654321", StringComparison.Ordinal));
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    if (!process.WaitForExit(5000))
                        process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException) { }

            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void AssertFixtureServerReady(XboxUnityFixtureServer server)
    {
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
        using var response = client.GetAsync(new Uri(server.BaseUri, "CoverInfo.php?titleid=12345678"))
            .GetAwaiter().GetResult();
        response.EnsureSuccessStatusCode();
        string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        Assert.Contains("101", body, StringComparison.Ordinal);
        Assert.Contains(server.Requests, request => request.Contains("CoverInfo.php", StringComparison.Ordinal));
        server.ClearRequests();
    }

    private static void VerifySavedCover(string path, Color expectedColor)
    {
        Assert.True(File.Exists(path), $"The cover asset was not created: {path}");
        var asset = AssetFile.LoadOrCreate(path, out bool damaged);
        Assert.False(damaged, $"The saved asset was reported as damaged: {path}");
        Assert.True(asset.HasImage(AssetType.Boxart), $"The saved asset has no boxart image: {path}");

        using Bitmap? decoded = asset.GetImage(AssetType.Boxart);
        Assert.NotNull(decoded);
        Assert.Equal(ImageIO.AuroraCoverWidth, decoded!.Width);
        Assert.Equal(ImageIO.AuroraCoverHeight, decoded.Height);

        Color pixel = decoded.GetPixel(decoded.Width / 2, decoded.Height / 2);
        Assert.InRange(Math.Abs(pixel.R - expectedColor.R), 0, 24);
        Assert.InRange(Math.Abs(pixel.G - expectedColor.G), 0, 24);
        Assert.InRange(Math.Abs(pixel.B - expectedColor.B), 0, 24);
        Assert.Equal(expectedColor.A, pixel.A);
    }

    private static string SafeName(FlaUI.Core.AutomationElements.AutomationElement element)
    {
        try { return element.Name; }
        catch { return ""; }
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
            if (element is not null) return element;
            Thread.Sleep(200);
        }
        return null;
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            if (condition()) return true;
            Thread.Sleep(200);
        }
        return condition();
    }

    [Fact]
    public void Igdb_credentials_dialog_saves_client_id_and_protects_secret()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunIgdbCredentialSaveWorkflow(); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "IGDB credential save UI workflow did not finish within two minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunIgdbCredentialSaveWorkflow()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        string root = Path.Combine(Path.GetTempPath(), "AurorixIgdbCredentialSaveUiTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        Directory.CreateDirectory(appData);

        const string clientId = "fixture-client-id";
        const string clientSecret = "fixture-client-secret-never-store-plaintext";
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add("--ui-test");
        startInfo.Environment["APPDATA"] = appData;
        startInfo.Environment["AURORIX_UI_TEST_SETTINGS_DIRECTORY"] = appData;

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Aurorix.");

        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
            var desktop = automation.GetDesktop();
            // Scope the main window to the process started by this test. Searching the
            // global desktop can accidentally attach to a leftover window from another test.
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);

            var settingsMenu = WaitForElement(window!,
                cf => cf.ByName("Settings").And(cf.ByControlType(ControlType.MenuItem)),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(settingsMenu);
            settingsMenu!.Click();

            var credentialsItem = WaitForElement(desktop,
                cf => cf.ByName("IGDB API Credentials..."),
                TimeSpan.FromSeconds(5));
            Assert.NotNull(credentialsItem);
            credentialsItem!.Click();

            var dialog = WaitForElement(desktop,
                cf => cf.ByName("IGDB API Credentials").And(cf.ByControlType(ControlType.Window)),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(dialog);

            var clientIdBox = WaitForElement(dialog!,
                cf => cf.ByAutomationId("IgdbClientId"),
                TimeSpan.FromSeconds(5));
            var clientSecretBox = WaitForElement(dialog!,
                cf => cf.ByAutomationId("IgdbClientSecret"),
                TimeSpan.FromSeconds(5));
            var saveButton = WaitForElement(dialog!,
                cf => cf.ByAutomationId("SaveIgdbCredentials"),
                TimeSpan.FromSeconds(5));
            Assert.NotNull(clientIdBox);
            Assert.NotNull(clientSecretBox);
            Assert.NotNull(saveButton);

            clientIdBox!.Patterns.Value.Pattern.SetValue(clientId);
            clientSecretBox!.Patterns.Value.Pattern.SetValue(clientSecret);
            saveButton!.Patterns.Invoke.Pattern.Invoke();
            Assert.True(WaitUntil(() => desktop.FindFirstDescendant(
                cf => cf.ByName("IGDB API Credentials").And(cf.ByControlType(ControlType.Window))) is null,
                TimeSpan.FromSeconds(5)), "The Save button did not close the IGDB credentials dialog.");

            string settingsPath = Path.Combine(appData, "AuroraAssetTool", "settings.json");
            Assert.True(WaitUntil(() => File.Exists(settingsPath), TimeSpan.FromSeconds(5)),
                $"Saving IGDB credentials did not create settings.json");
            string json = File.ReadAllText(settingsPath);
            using var document = JsonDocument.Parse(json);
            var settings = document.RootElement;
            Assert.Equal(clientId, settings.GetProperty("IgdbClientId").GetString());
            Assert.True(settings.TryGetProperty("ProtectedIgdbClientSecret", out var protectedSecret));
            Assert.False(string.IsNullOrWhiteSpace(protectedSecret.GetString()));
            Assert.DoesNotContain(clientSecret, json, StringComparison.Ordinal);
            Assert.False(settings.TryGetProperty("IgdbClientSecret", out _),
                "The legacy plaintext secret property must not be serialized.");
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    if (!process.WaitForExit(5000))
                        process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException) { }

            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed class XboxUnityFixtureServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentQueue<string> _requests = new();
        private readonly ConcurrentQueue<string> _serverErrors = new();
        private Task? _serverTask;
        private readonly byte[][] _coverImages =
        [
            CreatePng(Color.FromArgb(255, 32, 160, 224), 128, 192),
            CreatePng(Color.FromArgb(255, 220, 80, 40), 128, 192),
            CreatePng(Color.FromArgb(255, 40, 190, 90), 128, 192),
        ];
        private readonly byte[] _x360DbBackground = CreateJpeg(Color.FromArgb(255, 32, 160, 224), 128, 128);
        private readonly byte[] _x360DbIcon = CreatePng(Color.FromArgb(255, 220, 80, 40), 64, 64);
        private readonly byte[] _x360DbBanner = CreatePng(Color.FromArgb(255, 40, 190, 90), 128, 64);

        public XboxUnityFixtureServer()
        {
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUri = new Uri($"http://127.0.0.1:{port}/Resources/Lib/");
        }

        public Uri BaseUri { get; }
        public Uri ArchiveBaseUri => new(BaseUri, "/archive/");
        public string[] Requests => _requests.ToArray();
        public string[] ServerErrors => _serverErrors.ToArray();
        public bool FailBackground { get; set; }
        public string? FailThumbnailFirstTwoRequestsForCoverId { get; set; }
        private int _thumbnailFailureCount;
        private int _thumbnailFailureAttempts;
        public int ThumbnailFailureCount => Volatile.Read(ref _thumbnailFailureCount);
        public int CoverCount { get; set; } = 3;

        public void ClearRequests()
        {
            while (_requests.TryDequeue(out _)) { }
        }

        public void Start() => _serverTask = Task.Run(ServeAsync);

        private async Task ServeAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (OperationCanceledException) { break; }
                catch (SocketException) { break; }
                catch (ObjectDisposedException) { break; }

                using (client)
                {
                    try
                    {
                        using NetworkStream stream = client.GetStream();
                        using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                        string? requestLine = await reader.ReadLineAsync();
                        if (string.IsNullOrWhiteSpace(requestLine)) continue;

                        string[] requestParts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                        if (requestParts.Length < 2) continue;
                        var requestUri = new Uri("http://localhost" + requestParts[1]);
                        while (await reader.ReadLineAsync() is { Length: > 0 }) { }

                        string pathAndQuery = requestUri.PathAndQuery;
                        _requests.Enqueue(pathAndQuery);
                        byte[] body;
                        string contentType;
                        int statusCode = 200;
                        string statusText = "OK";

                        if (requestUri.AbsolutePath.StartsWith("/archive/", StringComparison.OrdinalIgnoreCase))
                        {
                            statusCode = 404;
                            statusText = "Not Found";
                            body = [];
                            contentType = "text/html";
                        }
                        else if (requestUri.AbsolutePath.EndsWith("/CoverInfo.php", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!string.Equals(GetQueryValue(requestUri, "titleid"), "12345678", StringComparison.OrdinalIgnoreCase))
                            {
                                body = Encoding.UTF8.GetBytes("{\"Covers\":[]}");
                                contentType = "application/json";
                            }
                            else
                            {
                                string json = JsonSerializer.Serialize(new
                                {
                                    Covers = Enumerable.Range(0, CoverCount).Select(index => new
                                    {
                                        CoverID = (101 + index).ToString(),
                                        Rating = (5 - (index % 5)).ToString(),
                                        Official = index == 0 ? "1" : "0",
                                        Username = $"FixtureUser{index + 1}",
                                        FileSize = (12 + index).ToString(),
                                        UploadedDate = "2026-01-01"
                                    }).ToArray()
                                });
                                body = Encoding.UTF8.GetBytes(json);
                                contentType = "application/json";
                            }
                        }
                        else if (requestUri.AbsolutePath.EndsWith("/titles/12345678/info.json", StringComparison.OrdinalIgnoreCase))
                        {
                            body = Encoding.UTF8.GetBytes("""
                                {
                                  "title":{"full":"Fixture Xbox 360 Game","reduced":"Fixture Game"},
                                  "description":{"full":"Fixture metadata description"},
                                  "publisher":"Fixture Publisher",
                                  "developer":"Fixture Developer",
                                  "release_date":"2005-01-01",
                                  "user_rating":"4.5",
                                  "artwork":{"gallery":[]}
                                }
                                """);
                            contentType = "application/json";
                        }
                        else if (requestUri.AbsolutePath.EndsWith("/titles/12345678/artwork/background.jpg", StringComparison.OrdinalIgnoreCase))
                        {
                            if (FailBackground)
                            {
                                body = Encoding.UTF8.GetBytes("<html>temporarily unavailable</html>");
                                contentType = "text/html";
                            }
                            else
                            {
                                body = _x360DbBackground;
                                contentType = "image/jpeg";
                            }
                        }
                        else if (requestUri.AbsolutePath.EndsWith("/titles/12345678/artwork/icon.png", StringComparison.OrdinalIgnoreCase))
                        {
                            body = _x360DbIcon;
                            contentType = "image/png";
                        }
                        else if (requestUri.AbsolutePath.EndsWith("/titles/12345678/artwork/banner.png", StringComparison.OrdinalIgnoreCase))
                        {
                            body = _x360DbBanner;
                            contentType = "image/png";
                        }
                        else if (requestUri.AbsolutePath.EndsWith("/Cover.php", StringComparison.OrdinalIgnoreCase))
                        {
                            string coverId = GetQueryValue(requestUri, "cid") ?? "";
                            int index = int.TryParse(coverId, out int parsedCoverId)
                                ? parsedCoverId - 101
                                : -1;
                            if (index < 0 || index >= CoverCount)
                            {
                                statusCode = 404;
                                statusText = "Not Found";
                                body = [];
                            }
                            else if (GetQueryValue(requestUri, "size") == "small" &&
                                string.Equals(coverId, FailThumbnailFirstTwoRequestsForCoverId, StringComparison.Ordinal) &&
                                Interlocked.Increment(ref _thumbnailFailureAttempts) <= 2)
                            {
                                Interlocked.Increment(ref _thumbnailFailureCount);
                                statusCode = 503;
                                statusText = "Service Unavailable";
                                body = Encoding.UTF8.GetBytes("temporary fixture failure");
                            }
                            else
                            {
                                body = _coverImages[index % _coverImages.Length];
                            }
                            contentType = "image/png";
                        }
                        else if (requestUri.AbsolutePath.EndsWith("/Icon.php", StringComparison.OrdinalIgnoreCase))
                        {
                            body = _x360DbIcon;
                            contentType = "image/png";
                        }
                        else
                        {
                            statusCode = 404;
                            statusText = "Not Found";
                            body = [];
                            contentType = "text/plain";
                        }

                        byte[] headers = Encoding.ASCII.GetBytes(
                            $"HTTP/1.1 {statusCode} {statusText}\r\n" +
                            $"Content-Type: {contentType}\r\n" +
                            $"Content-Length: {body.Length}\r\n" +
                            "Connection: close\r\n\r\n");
                        await stream.WriteAsync(headers);
                        if (body.Length > 0)
                            await stream.WriteAsync(body);
                        await stream.FlushAsync();
                    }
                    catch (IOException ex) { _serverErrors.Enqueue(ex.ToString()); }
                    catch (ObjectDisposedException ex) { _serverErrors.Enqueue(ex.ToString()); }
                    catch (Exception ex) { _serverErrors.Enqueue(ex.ToString()); }
                }
            }
        }

        private static string? GetQueryValue(Uri uri, string name)
        {
            foreach (string pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = pair.Split('=', 2);
                if (Uri.UnescapeDataString(parts[0]).Equals(name, StringComparison.OrdinalIgnoreCase))
                    return parts.Length > 1 ? Uri.UnescapeDataString(parts[1].Replace("+", " ", StringComparison.Ordinal)) : "";
            }
            return null;
        }

        private static byte[] CreateJpeg(Color color, int width, int height)
        {
            using var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (Graphics graphics = Graphics.FromImage(bitmap))
                graphics.Clear(color);
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Jpeg);
            return stream.ToArray();
        }

        private static byte[] CreatePng(Color color, int width, int height)
        {
            using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (Graphics graphics = Graphics.FromImage(bitmap))
                graphics.Clear(color);
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            try { _serverTask?.Wait(TimeSpan.FromSeconds(2)); }
            catch (AggregateException) { }
            _stop.Dispose();
        }
    }
}
