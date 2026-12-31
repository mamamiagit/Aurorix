using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using Aurorix.AssetFormat;
using FlaUI.Core;
using Application = FlaUI.Core.Application;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Xunit;

namespace Aurorix.UiTests;

public sealed class WinFormsPreviewArtifactTests
{
    [Fact]
    public void Captures_light_dark_advanced_and_game_selector_previews()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunPreviewCapture(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "Preview screenshot capture did not finish within two minutes.");
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunPreviewCapture()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        string root = Path.Combine(Path.GetTempPath(), "AurorixPreviewTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string gameData = Path.Combine(root, "Data", "GameData");
        string output = Path.Combine(
            Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") ?? Directory.GetCurrentDirectory(),
            "TestResults", "Aurorix-preview");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(gameData);
        Directory.CreateDirectory(output);

        string usbRoot = Path.Combine(root, "USB");
        string usbGameData = Path.Combine(usbRoot, "Apps", "Aurora", "Data", "GameData");
        Directory.CreateDirectory(usbGameData);

        CreateGameFixture(gameData, "4D530004_4D530004", Color.FromArgb(46, 111, 176), Color.FromArgb(239, 185, 58));
        CreateGameFixture(gameData, "4D53000D_4D53000D", Color.FromArgb(61, 143, 78), Color.FromArgb(222, 87, 62));
        Directory.CreateDirectory(Path.Combine(gameData, "4D530064_4D530064")); // missing-art fallback
        CreateGameFixture(usbGameData, "4D530064_4D530064", Color.FromArgb(112, 74, 164), Color.FromArgb(229, 189, 74));

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add("--ui-test");
        startInfo.Environment["APPDATA"] = appData;
        startInfo.Environment["AURORIX_UI_TEST_USB_ROOT"] = usbRoot;
        startInfo.Environment["AURORIX_UI_TEST_GAME_NAMES"] = JsonSerializer.Serialize(
            new Dictionary<string, string>
            {
                ["4D530004"] = "Halo: Combat Evolved",
                ["4D53000D"] = "Fable",
                ["4D530064"] = "Halo 2",
            });
        startInfo.Environment["AURORIX_UI_TEST_ORIGINAL_XBOX_TITLE_IDS"] = "4D530064";

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Aurorix for preview capture.");

        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
            var desktop = automation.GetDesktop();
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30))
                ?? throw new InvalidOperationException("Aurorix main window did not appear.");

            Thread.Sleep(500);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "01-main-light.png"));

            var advancedTab = window.FindFirstDescendant(cf =>
                cf.ByName("Advanced").And(cf.ByControlType(ControlType.TabItem)))
                ?? throw new InvalidOperationException("Advanced tab was not found.");
            advancedTab.Click();
            Thread.Sleep(300);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "02-advanced-light.png"));

            var metadataTab = window.FindFirstDescendant(cf =>
                cf.ByName("Metadata").And(cf.ByControlType(ControlType.TabItem)))
                ?? throw new InvalidOperationException("Metadata tab was not found in light mode.");
            metadataTab.Click();
            Thread.Sleep(250);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "03-metadata-light.png"));

            var onlineAssetsTab = window.FindFirstDescendant(cf =>
                cf.ByName("Online Assets").And(cf.ByControlType(ControlType.TabItem)))
                ?? throw new InvalidOperationException("Online Assets tab was not found in light mode.");
            Assert.True(onlineAssetsTab.BoundingRectangle.Width >= 125,
                $"Online Assets tab width is too small to display its full label: {onlineAssetsTab.BoundingRectangle.Width}.");
            onlineAssetsTab.Click();
            Thread.Sleep(250);

            var sourceButtons = new[]
            {
                window.FindFirstDescendant(cf => cf.ByAutomationId("SearchCovers")) ??
                    throw new InvalidOperationException("Search Covers source action was not found."),
                window.FindFirstDescendant(cf => cf.ByAutomationId("DownloadAllArtwork")) ??
                    throw new InvalidOperationException("Download All Artwork action was not found."),
                window.FindFirstDescendant(cf => cf.ByAutomationId("GetScreenshots")) ??
                    throw new InvalidOperationException("Get Screenshots action was not found."),
            };
            var sourceBounds = sourceButtons.Select(button => button.BoundingRectangle).ToArray();
            Assert.InRange(sourceBounds.Max(bounds => bounds.Top) - sourceBounds.Min(bounds => bounds.Top), 0, 3);
            Assert.True(sourceBounds.All(bounds => bounds.Right <= window.BoundingRectangle.Right),
                "The Online Assets source controls must fit inside the window.");

            var useThisCover = window.FindFirstDescendant(cf => cf.ByAutomationId("UseThisCover"))
                ?? throw new InvalidOperationException("Use this cover action was not found.");
            var nextCover = window.FindFirstDescendant(cf => cf.ByAutomationId("NextCover"))
                ?? throw new InvalidOperationException("Next cover action was not found.");
            Assert.True(useThisCover.BoundingRectangle.Left > nextCover.BoundingRectangle.Left);
            Assert.True(useThisCover.BoundingRectangle.Right <= window.BoundingRectangle.Right,
                "Use this cover must remain inside the right edge of the cover workspace.");
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "15-online-assets-light.png"));

            var settingsMenu = window.FindFirstDescendant(cf => cf.ByName("Settings"))
                ?? throw new InvalidOperationException("The Settings menu was not found.");
            settingsMenu.Click();
            var preferences = window.FindFirstDescendant(cf => cf.ByName("Preferences..."))
                ?? throw new InvalidOperationException("The Settings preferences command was not found.");
            preferences.Click();
            var settingsDialog = desktop.FindFirstDescendant(cf =>
                cf.ByName("Aurorix Settings").And(cf.ByControlType(ControlType.Window)))
                ?? throw new InvalidOperationException("The Settings dialog was not found.");
            var appearanceTab = settingsDialog.FindFirstDescendant(cf =>
                cf.ByName("Appearance").And(cf.ByControlType(ControlType.TabItem)))
                ?? throw new InvalidOperationException("The Appearance settings tab was not found.");
            appearanceTab.Click();
            var themeMode = settingsDialog.FindFirstDescendant(cf => cf.ByControlType(ControlType.ComboBox))
                ?? throw new InvalidOperationException("The theme mode selector was not found.");
            themeMode.Click();
            var darkOption = desktop.FindFirstDescendant(cf =>
                cf.ByName("Dark").And(cf.ByControlType(ControlType.ListItem)))
                ?? throw new InvalidOperationException("The Dark theme option was not found in the selector.");
            darkOption.Click();
            var settingsOk = settingsDialog.FindFirstDescendant(cf =>
                cf.ByName("OK").And(cf.ByControlType(ControlType.Button)))
                ?? throw new InvalidOperationException("The Settings confirmation button was not found.");
            settingsOk.Click();
            Assert.True(WaitUntil(
                () => desktop.FindFirstDescendant(cf => cf.ByName("Aurorix Settings")) is null,
                TimeSpan.FromSeconds(5)),
                "The Settings dialog did not close after applying Dark Mode.");
            Thread.Sleep(300);

            // Capture the main artwork workspace in dark mode, then the Advanced section
            // separately so the two screenshots show distinct parts of the application.
            var darkOnlineAssetsTab = window.FindFirstDescendant(cf =>
                cf.ByName("Online Assets").And(cf.ByControlType(ControlType.TabItem)))
                ?? throw new InvalidOperationException("Online Assets tab was not found in dark mode.");
            darkOnlineAssetsTab.Click();
            Thread.Sleep(250);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "16-online-assets-dark.png"));

            var darkArtworkTab = window.FindFirstDescendant(cf =>
                cf.ByName("Boxart/Cover").And(cf.ByControlType(ControlType.TabItem)))
                ?? throw new InvalidOperationException("Boxart/Cover tab was not found in dark mode.");
            darkArtworkTab.Click();
            Thread.Sleep(300);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "04-main-dark.png"));

            advancedTab = window.FindFirstDescendant(cf =>
                cf.ByName("Advanced").And(cf.ByControlType(ControlType.TabItem)))
                ?? throw new InvalidOperationException("Advanced tab was not found in dark mode.");
            advancedTab.Click();
            Thread.Sleep(300);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "05-advanced-dark.png"));

            metadataTab = window.FindFirstDescendant(cf =>
                cf.ByName("Metadata").And(cf.ByControlType(ControlType.TabItem)))
                ?? throw new InvalidOperationException("Metadata tab was not found in dark mode.");
            metadataTab.Click();
            Thread.Sleep(250);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "06-metadata-dark.png"));

            var settingsMenuForLight = window.FindFirstDescendant(cf => cf.ByName("Settings"))
                ?? throw new InvalidOperationException("The Settings menu was not found while returning to Light Mode.");
            settingsMenuForLight.Click();
            var preferencesForLight = window.FindFirstDescendant(cf => cf.ByName("Preferences..."))
                ?? throw new InvalidOperationException("The Settings preferences command was not found.");
            preferencesForLight.Click();
            var lightSettingsDialog = desktop.FindFirstDescendant(cf =>
                cf.ByName("Aurorix Settings").And(cf.ByControlType(ControlType.Window)))
                ?? throw new InvalidOperationException("The Settings dialog was not found.");
            var lightAppearanceTab = lightSettingsDialog.FindFirstDescendant(cf =>
                cf.ByName("Appearance").And(cf.ByControlType(ControlType.TabItem)))
                ?? throw new InvalidOperationException("The Appearance settings tab was not found.");
            lightAppearanceTab.Click();
            var lightThemeMode = lightSettingsDialog.FindFirstDescendant(cf => cf.ByControlType(ControlType.ComboBox))
                ?? throw new InvalidOperationException("The theme mode selector was not found.");
            lightThemeMode.Click();
            var lightOption = desktop.FindFirstDescendant(cf =>
                cf.ByName("Light").And(cf.ByControlType(ControlType.ListItem)))
                ?? throw new InvalidOperationException("The Light theme option was not found in the selector.");
            lightOption.Click();
            var lightSettingsOk = lightSettingsDialog.FindFirstDescendant(cf =>
                cf.ByName("OK").And(cf.ByControlType(ControlType.Button)))
                ?? throw new InvalidOperationException("The Settings confirmation button was not found.");
            lightSettingsOk.Click();
            Assert.True(WaitUntil(
                () => desktop.FindFirstDescendant(cf => cf.ByName("Aurorix Settings")) is null,
                TimeSpan.FromSeconds(5)),
                "The Settings dialog did not close after applying Light Mode.");
            Thread.Sleep(300);

            // Return to the primary artwork tab so both game-selector captures show the
            // actual main workspace rather than the Advanced database editor.
            var artworkTab = window.FindFirstDescendant(cf =>
                cf.ByName("Boxart/Cover").And(cf.ByControlType(ControlType.TabItem)))
                ?? throw new InvalidOperationException("Boxart/Cover tab was not found.");
            artworkTab.Click();
            Thread.Sleep(250);

            var pathBox = window.FindFirstDescendant(cf => cf.ByAutomationId("GameDataPath"))
                ?? throw new InvalidOperationException("GameData path field was not found.");
            var titleIdBox = window.FindFirstDescendant(cf => cf.ByAutomationId("TitleId"))
                ?? throw new InvalidOperationException("Title ID field was not found.");
            var gameSelectorBox = window.FindFirstDescendant(cf => cf.ByAutomationId("GameSelector"))
                ?? throw new InvalidOperationException("Game selector was not found.");
            Assert.InRange(pathBox.BoundingRectangle.Height, 24, 42);
            Assert.InRange(titleIdBox.BoundingRectangle.Height, 24, 42);
            Assert.InRange(gameSelectorBox.BoundingRectangle.Height, 24, 42);
            Assert.InRange(Math.Abs(pathBox.BoundingRectangle.Height - titleIdBox.BoundingRectangle.Height), 0, 2);
            Assert.InRange(Math.Abs(pathBox.BoundingRectangle.Height - gameSelectorBox.BoundingRectangle.Height), 0, 2);
            pathBox.Patterns.Value.Pattern.SetValue(gameData);
            var scanButton = window.FindFirstDescendant(cf =>
                cf.ByName("Scan For Games").And(cf.ByControlType(ControlType.Button)))
                ?? throw new InvalidOperationException("Scan For Games button was not found.");
            var checkArtworkButton = window.FindFirstDescendant(cf =>
                cf.ByName("Check Missing Artwork").And(cf.ByControlType(ControlType.Button)))
                ?? throw new InvalidOperationException("Check Missing Artwork button was not found.");
            var batchArtworkButton = window.FindFirstDescendant(cf =>
                cf.ByName("Batch Download All Artwork").And(cf.ByControlType(ControlType.Button)))
                ?? throw new InvalidOperationException("Batch Download All Artwork button was not found.");

            var scanBounds = scanButton.BoundingRectangle;
            var checkBounds = checkArtworkButton.BoundingRectangle;
            var batchBounds = batchArtworkButton.BoundingRectangle;
            Assert.InRange(Math.Abs(scanBounds.Top - checkBounds.Top), 0, 2);
            Assert.InRange(Math.Abs(scanBounds.Top - batchBounds.Top), 0, 2);
            Assert.True(scanBounds.Right <= checkBounds.Left);
            Assert.True(checkBounds.Right <= batchBounds.Left);
            Assert.True(batchBounds.Right <= window.BoundingRectangle.Right,
                "The artwork action row must fit inside the main window.");

            scanButton.Click();

            var scanStatus = window.FindFirstDescendant(cf => cf.ByAutomationId("GameScanStatus"))
                ?? throw new InvalidOperationException("Game scan status was not found.");
            Assert.True(WaitUntil(() => scanStatus.Name.StartsWith("3 game(s) loaded", StringComparison.Ordinal),
                TimeSpan.FromSeconds(15)), $"The local GameData fixture did not load three entries. Status: {scanStatus.Name}");

            var selectorElement = window.FindFirstDescendant(cf => cf.ByAutomationId("GameSelector"))
                ?? throw new InvalidOperationException("Game selector was not found.");

            // Direct Title ID input should follow the same selection path as the dropdown.
            titleIdBox.Click();
            titleIdBox.Patterns.Value.Pattern.SetValue("4D53000D");
            Keyboard.Press(VirtualKeyShort.ENTER);
            Assert.True(WaitUntil(
                () => titleIdBox.Patterns.Value.Pattern.Value == "4D53000D" &&
                      scanStatus.Name.StartsWith("Selected", StringComparison.Ordinal),
                TimeSpan.FromSeconds(5)),
                $"A valid Title ID did not select the corresponding game. Status: {scanStatus.Name}");

            titleIdBox.Patterns.Value.Pattern.SetValue("GGGGGGGG");
            Keyboard.Press(VirtualKeyShort.ENTER);
            Assert.Equal("4D53000D", titleIdBox.Patterns.Value.Pattern.Value);
            Assert.Contains("Invalid Title ID", scanStatus.Name);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "12-title-id-selection.png"));

            // Start at the final Xbox 360 entry so one Down key crosses the group boundary.
            titleIdBox.Click();
            titleIdBox.Patterns.Value.Pattern.SetValue("4D530004");
            Keyboard.Press(VirtualKeyShort.ENTER);
            Assert.True(WaitUntil(
                () => titleIdBox.Patterns.Value.Pattern.Value == "4D530004",
                TimeSpan.FromSeconds(5)),
                "The Title ID field could not select the final Xbox 360 game.");

            Thread.Sleep(1200); // allow local GL asset decoding and resized-image caching to finish
            selectorElement.Click();
            Thread.Sleep(400);
            string[] dropdownNames = automation.GetDesktop()
                .FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
                .Select(item => item.Name)
                .ToArray();
            Assert.Contains("Xbox 360 Games", dropdownNames);
            Assert.Contains("Original Xbox Games", dropdownNames);
            Assert.Contains("Halo 2 (4D530064)", dropdownNames);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "07-game-dropdown.png"));

            // The group headings are not selectable. Moving down from the last Xbox 360 title
            // skips the Original Xbox header and lands on the first Original Xbox game.
            Keyboard.Press(VirtualKeyShort.DOWN);
            Keyboard.Press(VirtualKeyShort.ENTER);
            Assert.True(WaitUntil(
                () => titleIdBox.Patterns.Value.Pattern.Value == "4D530064",
                TimeSpan.FromSeconds(5)),
                "Keyboard navigation did not move from the Xbox 360 group into the Original Xbox group.");

            // Restore the Fable selection to keep downstream artwork assertions unchanged.
            titleIdBox.Click();
            titleIdBox.Patterns.Value.Pattern.SetValue("4D53000D");
            Keyboard.Press(VirtualKeyShort.ENTER);
            Assert.True(WaitUntil(
                () => titleIdBox.Patterns.Value.Pattern.Value == "4D53000D",
                TimeSpan.FromSeconds(5)),
                "The Title ID field could not restore the Xbox 360 game selection.");
            Thread.Sleep(300);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "08-game-selected.png"));
            var coverStatus = window.FindFirstDescendant(cf => cf.ByAutomationId("CoverStatus"))
                ?? throw new InvalidOperationException("Cover status was not found.");
            Assert.Contains("Loaded", coverStatus.Name);

            var iconBannerTab = window.FindFirstDescendant(cf =>
                cf.ByName("Icon/Banner").And(cf.ByControlType(ControlType.TabItem)))
                ?? throw new InvalidOperationException("Icon/Banner tab was not found.");
            iconBannerTab.Click();
            Thread.Sleep(250);
            var iconBannerStatus = window.FindFirstDescendant(cf => cf.ByAutomationId("IconBannerStatus"))
                ?? throw new InvalidOperationException("Icon/Banner status was not found.");
            Assert.Contains("Loaded", iconBannerStatus.Name);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "09-icon-banner-game2.png"));

            var backgroundTab = window.FindFirstDescendant(cf =>
                cf.ByName("Background").And(cf.ByControlType(ControlType.TabItem)))
                ?? throw new InvalidOperationException("Background tab was not found.");
            backgroundTab.Click();
            Thread.Sleep(250);
            var backgroundStatus = window.FindFirstDescendant(cf => cf.ByAutomationId("BackgroundStatus"))
                ?? throw new InvalidOperationException("Background status was not found.");
            Assert.Contains("Loaded", backgroundStatus.Name);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "10-background-game2.png"));

            var screenshotsTab = window.FindFirstDescendant(cf =>
                cf.ByName("Screenshots").And(cf.ByControlType(ControlType.TabItem)))
                ?? throw new InvalidOperationException("Screenshots tab was not found.");
            screenshotsTab.Click();
            Thread.Sleep(250);
            var screenshotStatus = window.FindFirstDescendant(cf => cf.ByAutomationId("ScreenshotStatus"))
                ?? throw new InvalidOperationException("Screenshot status was not found.");
            Assert.Contains("Loaded", screenshotStatus.Name);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "11-screenshots-game2.png"));

            var artworkTabForScan = window.FindFirstDescendant(cf =>
                cf.ByName("Boxart/Cover").And(cf.ByControlType(ControlType.TabItem)))
                ?? throw new InvalidOperationException("Boxart/Cover tab was not found after artwork checks.");
            artworkTabForScan.Click();
            Thread.Sleep(200);

            // Exercise a large local library after capturing the compact three-game visual.
            // Folder creation is test setup; discovery and ComboBox population are measured
            // separately to ensure the application does not enumerate GameData on the UI thread.
            for (int i = 4; i < 1004; i++)
            {
                string titleId = i.ToString("X8");
                Directory.CreateDirectory(Path.Combine(gameData, $"{titleId}_{titleId}"));
            }

            var scanTimer = Stopwatch.StartNew();
            scanButton.Click();
            Assert.True(scanTimer.Elapsed < TimeSpan.FromSeconds(2),
                $"Starting a 1,003-game scan blocked the UI thread for {scanTimer.Elapsed}.");

            Assert.True(WaitUntil(() => scanStatus.Name.StartsWith("1003 game(s) loaded", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(20)),
                $"The large local GameData fixture did not load 1,003 entries. Status: {scanStatus.Name}");
            Assert.True(WaitUntil(() => scanButton.IsEnabled, TimeSpan.FromSeconds(5)),
                "The scan button did not become available after the large GameData scan.");
            Thread.Sleep(500);

            // USB auto-detection must select the detected path and start exactly one normal scan.
            var detectUsbButton = window.FindFirstDescendant(cf =>
                cf.ByName("Auto-detect (USB)").And(cf.ByControlType(ControlType.Button)))
                ?? throw new InvalidOperationException("Auto-detect (USB) button was not found.");
            detectUsbButton.Click();
            Assert.True(WaitUntil(
                () => pathBox.Patterns.Value.Pattern.Value == usbGameData &&
                      scanStatus.Name.StartsWith("1 game(s) loaded", StringComparison.Ordinal),
                TimeSpan.FromSeconds(15)),
                $"USB detection did not start its scan. Path: {pathBox.Patterns.Value.Pattern.Value}; status: {scanStatus.Name}");

            var toolsStatus = window.FindFirstDescendant(cf => cf.ByAutomationId("ToolsStatus"))
                ?? throw new InvalidOperationException("Tools status was not found after USB detection.");
            Assert.True(WaitUntil(() => toolsStatus.Name == "USB GameData detected.", TimeSpan.FromSeconds(5)),
                $"USB detection did not finish with a concise status. Status: {toolsStatus.Name}");
            var gameStatusBounds = scanStatus.BoundingRectangle;
            var toolsStatusBounds = toolsStatus.BoundingRectangle;
            Assert.True(gameStatusBounds.Bottom <= toolsStatusBounds.Top ||
                        toolsStatusBounds.Bottom <= gameStatusBounds.Top,
                "Game scan and tool status messages must be displayed on separate rows.");

            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "13-usb-auto-detect.png"));

            pathBox.Patterns.Value.Pattern.SetValue(gameData);
            scanButton.Click();
            Assert.True(WaitUntil(
                () => scanStatus.Name.StartsWith("1003 game(s) loaded", StringComparison.Ordinal),
                TimeSpan.FromSeconds(20)),
                $"The original GameData path did not restore after USB detection. Status: {scanStatus.Name}");

            // The missing-art scan must return to the caller immediately, then complete in the background.
            var missingScanTimer = Stopwatch.StartNew();
            checkArtworkButton.Click();
            Assert.True(missingScanTimer.Elapsed < TimeSpan.FromSeconds(2),
                $"Starting the missing-art scan blocked the UI thread for {missingScanTimer.Elapsed}.");


            bool reportFound = WaitUntil(() =>
                desktop.FindFirstDescendant(cf => cf.ByName("Missing Artwork Report").And(cf.ByControlType(ControlType.Window))) is not null,
                TimeSpan.FromSeconds(30));

            if (!reportFound)
            {
                string visibleWindows = string.Join(", ",
                    desktop.FindAllDescendants(cf => cf.ByControlType(ControlType.Window))
                        .Select(candidate => candidate.Name)
                        .Where(name => !string.IsNullOrWhiteSpace(name)));
                Assert.Fail($"Missing Artwork Report did not appear after the background scan. Desktop windows: {visibleWindows}");
            }

            var missingArtworkDialog = desktop.FindFirstDescendant(
                cf => cf.ByName("Missing Artwork Report").And(cf.ByControlType(ControlType.Window)));
            Assert.NotNull(missingArtworkDialog);
            var closeMissingReport = missingArtworkDialog!.FindFirstDescendant(cf =>
                cf.ByName("Close").And(cf.ByControlType(ControlType.Button)));
            Assert.NotNull(closeMissingReport);
            closeMissingReport!.Click();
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

        CaptureDefaultStartup(executable, output);
    }

    private static void CaptureDefaultStartup(string executable, string output)
    {
        string root = Path.Combine(Path.GetTempPath(), "AurorixDirectStartup", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string localAppData = Path.Combine(root, "LocalAppData");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(localAppData);

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.Environment["APPDATA"] = appData;
        startInfo.Environment["LOCALAPPDATA"] = localAppData;

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Aurorix without test arguments.");

        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(25))
                ?? throw new InvalidOperationException("The main Aurorix window did not open during default startup.");

            Assert.Equal("Aurorix", window.Name);
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByAutomationId("MainToolbar")));
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByAutomationId("ToolbarSettings")));
            Assert.Null(window.FindFirstDescendant(cf => cf.ByAutomationId("SplashStatus")));
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value),
                Path.Combine(output, "14-direct-startup.png"));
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

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(100);
        }
        return condition();
    }

    private static void CreateGameFixture(string gameData, string folderName, Color primary, Color secondary)
    {
        string folder = Path.Combine(gameData, folderName);
        Directory.CreateDirectory(folder);
        string titleId = folderName[..8];
        using var icon = new Bitmap(64, 64);
        using (Graphics graphics = Graphics.FromImage(icon))
        {
            graphics.Clear(primary);
            using var highlight = new SolidBrush(secondary);
            using var dark = new SolidBrush(Color.FromArgb(38, 44, 54));
            graphics.FillRectangle(highlight, 8, 8, 48, 20);
            graphics.FillEllipse(dark, 17, 34, 10, 10);
            graphics.FillEllipse(dark, 37, 34, 10, 10);
        }

        AssetFile asset = AssetFile.CreateNew();
        asset.ReplaceImage(AssetType.Icon, icon, useCompression: false);

        using (var banner = new Bitmap(128, 64))
        using (Graphics graphics = Graphics.FromImage(banner))
        {
            graphics.Clear(secondary);
            using var accent = new SolidBrush(primary);
            graphics.FillRectangle(accent, 8, 8, 112, 48);
            asset.ReplaceImage(AssetType.Banner, banner, useCompression: false);
        }
        asset.Save(Path.Combine(folder, $"GL{titleId}.asset"));

        CreateArtworkAsset(
            Path.Combine(folder, $"GC{titleId}.asset"), AssetType.Boxart,
            new Size(64, 96), primary, secondary);
        CreateArtworkAsset(
            Path.Combine(folder, $"BK{titleId}.asset"), AssetType.Background,
            new Size(160, 90), secondary, primary);
        CreateArtworkAsset(
            Path.Combine(folder, $"SS{titleId}.asset"), AssetType.Screenshot1,
            new Size(160, 90), primary, Color.FromArgb(38, 44, 54));
    }

    private static void CreateArtworkAsset(string path, AssetType type, Size size, Color primary, Color secondary)
    {
        using var image = new Bitmap(size.Width, size.Height);
        using (Graphics graphics = Graphics.FromImage(image))
        {
            graphics.Clear(primary);
            using var accent = new SolidBrush(secondary);
            graphics.FillRectangle(accent, size.Width / 8, size.Height / 4,
                size.Width * 3 / 4, size.Height / 2);
        }

        AssetFile asset = AssetFile.CreateNew();
        asset.ReplaceImage(type, image, useCompression: false);
        asset.Save(path);
    }

    private static void CaptureWindow(IntPtr windowHandle, string path)
    {
        if (windowHandle == IntPtr.Zero || !GetWindowRect(windowHandle, out WindowRect bounds))
            throw new InvalidOperationException("Could not determine the Aurorix window bounds.");

        int width = bounds.Right - bounds.Left;
        int height = bounds.Bottom - bounds.Top;
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("The Aurorix window has invalid dimensions.");

        using var bitmap = new Bitmap(width, height);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, new Size(width, height));
        bitmap.Save(path, ImageFormat.Png);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out WindowRect lpRect);
}
