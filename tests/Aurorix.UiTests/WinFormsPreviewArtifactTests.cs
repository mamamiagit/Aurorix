using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using AuroraAssetTool.AssetFormat;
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

        CreateGameFixture(gameData, "00000001_00000001", Color.FromArgb(46, 111, 176), Color.FromArgb(239, 185, 58));
        CreateGameFixture(gameData, "00000002_00000002", Color.FromArgb(61, 143, 78), Color.FromArgb(222, 87, 62));
        Directory.CreateDirectory(Path.Combine(gameData, "00000003_00000003")); // missing-art fallback

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add("--ui-test");
        startInfo.Environment["APPDATA"] = appData;

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Aurorix for preview capture.");

        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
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

            var viewMenu = window.FindFirstDescendant(cf =>
                cf.ByName("View").And(cf.ByControlType(ControlType.MenuItem)))
                ?? throw new InvalidOperationException("View menu was not found.");
            viewMenu.Click();
            var darkMode = window.FindFirstDescendant(cf => cf.ByName("Dark Mode"))
                ?? throw new InvalidOperationException("Dark Mode menu item was not found.");
            darkMode.Click();
            Thread.Sleep(300);

            // Capture the main artwork workspace in dark mode, then the Advanced section
            // separately so the two screenshots show distinct parts of the application.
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

            viewMenu = window.FindFirstDescendant(cf =>
                cf.ByName("View").And(cf.ByControlType(ControlType.MenuItem)))
                ?? throw new InvalidOperationException("View menu was not found after theme change.");
            viewMenu.Click();
            darkMode = window.FindFirstDescendant(cf => cf.ByName("Dark Mode"))
                ?? throw new InvalidOperationException("Dark Mode menu item was not found after theme change.");
            darkMode.Click();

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
            Assert.InRange(pathBox.BoundingRectangle.Height, 28, 34);
            Assert.InRange(titleIdBox.BoundingRectangle.Height, 28, 34);
            Assert.InRange(gameSelectorBox.BoundingRectangle.Height, 28, 34);
            Assert.InRange(Math.Abs(pathBox.BoundingRectangle.Height - titleIdBox.BoundingRectangle.Height), 0, 2);
            Assert.InRange(Math.Abs(pathBox.BoundingRectangle.Height - gameSelectorBox.BoundingRectangle.Height), 0, 2);
            pathBox.Patterns.Value.Pattern.SetValue(gameData);
            var scanButton = window.FindFirstDescendant(cf => cf.ByName("Scan For Games"))
                ?? throw new InvalidOperationException("Scan For Games button was not found.");
            scanButton.Click();

            var scanStatus = window.FindFirstDescendant(cf => cf.ByAutomationId("GameScanStatus"))
                ?? throw new InvalidOperationException("Game scan status was not found.");
            Assert.True(WaitUntil(() => scanStatus.Name.StartsWith("3 game(s) loaded", StringComparison.Ordinal),
                TimeSpan.FromSeconds(15)), $"The local GameData fixture did not load three entries. Status: {scanStatus.Name}");

            var selectorElement = window.FindFirstDescendant(cf => cf.ByAutomationId("GameSelector"))
                ?? throw new InvalidOperationException("Game selector was not found.");
            Thread.Sleep(1200); // allow local GL asset decoding and resized-image caching to finish
            selectorElement.Click();
            Thread.Sleep(400);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "07-game-dropdown.png"));

            Keyboard.Press(VirtualKeyShort.DOWN);
            Keyboard.Press(VirtualKeyShort.ENTER);
            Thread.Sleep(300);
            CaptureWindow(new IntPtr(window.Properties.NativeWindowHandle.Value), Path.Combine(output, "08-game-selected.png"));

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
        asset.Save(Path.Combine(folder, $"GL{titleId}.asset"));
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
