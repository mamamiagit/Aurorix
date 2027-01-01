using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.ExceptionServices;
using Aurorix.AssetFormat;
using FlaUI.Core;
using Application = FlaUI.Core.Application;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Xunit;

namespace Aurorix.UiTests;

public sealed class RemainingArtworkWorkflowTests
{
    [Fact]
    public void Background_icon_banner_and_screenshot_imports_save_to_all_matching_folders()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunArtworkWorkflows(); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "Artwork UI workflows did not finish within three minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunArtworkWorkflows()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Aurorix executable was not found: {executable}");

        string root = Path.Combine(Path.GetTempPath(), "AurorixRemainingArtworkUiTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string gameData = Path.Combine(root, "GameData");
        string firstFolder = Path.Combine(gameData, "12345678_ABCDEF12");
        string secondFolder = Path.Combine(gameData, "12345678_ABCDEF13");
        string backgroundImage = Path.Combine(root, "background.png");
        string iconImage = Path.Combine(root, "icon.png");
        string bannerImage = Path.Combine(root, "banner.png");
        string screenshotImage = Path.Combine(root, "screenshot.png");
        string secondScreenshotImage = Path.Combine(root, "screenshot-2.png");
        string thirdScreenshotImage = Path.Combine(root, "screenshot-3.png");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(firstFolder);
        Directory.CreateDirectory(secondFolder);
        CreateFixtureImage(backgroundImage, Color.FromArgb(255, 32, 160, 224));
        CreateFixtureImage(iconImage, Color.FromArgb(255, 220, 80, 40));
        CreateFixtureImage(bannerImage, Color.FromArgb(255, 40, 190, 90));
        CreateFixtureImage(screenshotImage, Color.FromArgb(255, 180, 60, 200));
        CreateFixtureImage(secondScreenshotImage, Color.FromArgb(255, 70, 120, 210));
        CreateFixtureImage(thirdScreenshotImage, Color.FromArgb(255, 230, 140, 50));

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add("--ui-test");
        startInfo.Environment["APPDATA"] = appData;

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Aurorix.");

        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
            var desktop = automation.GetDesktop();
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);

            var gameDataInput = window!.FindFirstDescendant(cf => cf.ByAutomationId("GameDataPath"));
            var titleIdInput = window.FindFirstDescendant(cf => cf.ByAutomationId("TitleId"));
            Assert.NotNull(gameDataInput);
            Assert.NotNull(titleIdInput);
            gameDataInput!.Patterns.Value.Pattern.SetValue(gameData);
            titleIdInput!.Patterns.Value.Pattern.SetValue("12345678");

            // Background
            SelectTab(window, "Background");
            ImportThroughFilePicker(desktop, window, "ReplaceBackgroundFromFile", backgroundImage);
            VerifySavedAsset(firstFolder, secondFolder, "BK12345678.asset", AssetType.Background,
                Color.FromArgb(255, 32, 160, 224));

            // Icon and banner share GL{TitleId}.asset. Verify that importing the second slot
            // preserves the first slot rather than replacing the whole asset.
            SelectTab(window, "Icon/Banner");
            var iconPreview = window.FindFirstDescendant(cf => cf.ByAutomationId("IconPreview"));
            Assert.NotNull(iconPreview);
            iconPreview!.Click();
            ImportThroughFilePicker(desktop, window, "ReplaceSelectedIconBanner", iconImage);
            VerifySavedAsset(firstFolder, secondFolder, "GL12345678.asset", AssetType.Icon,
                Color.FromArgb(255, 220, 80, 40));

            var bannerPreview = window.FindFirstDescendant(cf => cf.ByAutomationId("BannerPreview"));
            Assert.NotNull(bannerPreview);
            bannerPreview!.Click();
            ImportThroughFilePicker(desktop, window, "ReplaceSelectedIconBanner", bannerImage);
            VerifySavedAsset(firstFolder, secondFolder, "GL12345678.asset", AssetType.Icon,
                Color.FromArgb(255, 220, 80, 40));
            VerifySavedAsset(firstFolder, secondFolder, "GL12345678.asset", AssetType.Banner,
                Color.FromArgb(255, 40, 190, 90));

            // Screenshot 1 is the first slot selected by default on the Screenshots tab.
            SelectTab(window, "Screenshots");
            var screenshotSelector = window.FindFirstDescendant(cf => cf.ByAutomationId("ScreenshotSelector"));
            Assert.NotNull(screenshotSelector);
            ImportThroughFilePicker(desktop, window, "ReplaceSelectedScreenshot", screenshotImage);
            VerifySavedAsset(firstFolder, secondFolder, "SS12345678.asset", (AssetType)(1u << 5),
                Color.FromArgb(255, 180, 60, 200));

            // Select a second slot, leave the tab, and return. The selected slot must remain
            // selected and its preview should be reused instead of decoding the first image again.
            screenshotSelector!.Click();
            Keyboard.Press(VirtualKeyShort.DOWN);
            Keyboard.Press(VirtualKeyShort.ENTER);
            Assert.True(WaitUntil(() => string.Equals(
                SafeValue(screenshotSelector), "Screenshot 2", StringComparison.Ordinal),
                TimeSpan.FromSeconds(5)), "Screenshot 2 could not be selected.");
            ImportThroughFilePicker(desktop, window, "ReplaceSelectedScreenshot", secondScreenshotImage);
            VerifySavedAsset(firstFolder, secondFolder, "SS12345678.asset", (AssetType)(1u << 6),
                Color.FromArgb(255, 70, 120, 210));

            SelectTab(window, "Background");
            SelectTab(window, "Screenshots");

            // Replace again without touching the selector. If tab navigation reset the
            // selection to the first populated slot, this image would overwrite slot 1.
            ImportThroughFilePicker(desktop, window, "ReplaceSelectedScreenshot", thirdScreenshotImage);
            VerifySavedAsset(firstFolder, secondFolder, "SS12345678.asset", (AssetType)(1u << 6),
                Color.FromArgb(255, 230, 140, 50));
            VerifySavedAsset(firstFolder, secondFolder, "SS12345678.asset", (AssetType)(1u << 5),
                Color.FromArgb(255, 180, 60, 200));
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

    private static void SelectTab(FlaUI.Core.AutomationElements.AutomationElement window, string name)
    {
        var tab = window.FindFirstDescendant(cf =>
            cf.ByName(name).And(cf.ByControlType(ControlType.TabItem)));
        Assert.NotNull(tab);
        tab!.Click();
        Thread.Sleep(250);
    }

    private static void ImportThroughFilePicker(
        FlaUI.Core.AutomationElements.AutomationElement desktop,
        FlaUI.Core.AutomationElements.AutomationElement window,
        string buttonAutomationId,
        string imagePath)
    {
        var replaceButton = window.FindFirstDescendant(cf => cf.ByAutomationId(buttonAutomationId));
        Assert.NotNull(replaceButton);
        replaceButton!.Click();

        var fileDialog = WaitForElement(desktop,
            cf => cf.ByName("Open").And(cf.ByControlType(ControlType.Window)),
            TimeSpan.FromSeconds(15));
        Assert.NotNull(fileDialog);

        var fileNameInput = WaitForElement(fileDialog!,
            cf => cf.ByAutomationId("1148").And(cf.ByControlType(ControlType.Edit)),
            TimeSpan.FromSeconds(10));
        Assert.NotNull(fileNameInput);
        fileNameInput!.Click();
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.Type(imagePath);

        bool pathEntered = WaitUntil(() =>
            string.Equals(SafeValue(fileNameInput), imagePath, StringComparison.OrdinalIgnoreCase),
            TimeSpan.FromSeconds(5));
        Assert.True(pathEntered, $"The Windows file-name field did not accept '{imagePath}'.");

        // Native button ID 1 is the actual Open confirmation button, not its drop-down.
        var openButton = WaitForElement(fileDialog,
            cf => cf.ByAutomationId("1").And(cf.ByName("Open")).And(cf.ByControlType(ControlType.Button)),
            TimeSpan.FromSeconds(10));
        Assert.NotNull(openButton);
        openButton!.Patterns.Invoke.Pattern.Invoke();

        bool dialogClosed = WaitUntil(() =>
            desktop.FindFirstDescendant(cf => cf.ByName("Open").And(cf.ByControlType(ControlType.Window))) is null,
            TimeSpan.FromSeconds(10));
        Assert.True(dialogClosed, "The Windows file picker remained open after selecting the fixture image.");
    }

    private static void VerifySavedAsset(
        string firstFolder,
        string secondFolder,
        string fileName,
        AssetType type,
        Color expectedColor)
    {
        string firstPath = Path.Combine(firstFolder, fileName);
        string secondPath = Path.Combine(secondFolder, fileName);
        WaitUntil(() => File.Exists(firstPath) && File.Exists(secondPath), TimeSpan.FromSeconds(15));
        VerifyAssetSlot(firstPath, type, expectedColor);
        VerifyAssetSlot(secondPath, type, expectedColor);
    }

    private static void VerifyAssetSlot(string path, AssetType type, Color expectedColor)
    {
        var asset = AssetFile.LoadOrCreate(path, out bool damaged);
        Assert.False(damaged, $"The saved asset was reported as damaged: {path}");
        Assert.True(asset.HasImage(type), $"The saved asset has no {type} image: {path}");

        using Bitmap? decoded = asset.GetImage(type);
        Assert.NotNull(decoded);
        Assert.Equal(64, decoded!.Width);
        Assert.Equal(64, decoded.Height);

        Color actual = decoded.GetPixel(32, 32);
        Assert.InRange(Math.Abs(actual.R - expectedColor.R), 0, 24);
        Assert.InRange(Math.Abs(actual.G - expectedColor.G), 0, 24);
        Assert.InRange(Math.Abs(actual.B - expectedColor.B), 0, 24);
        Assert.Equal(expectedColor.A, actual.A);
    }

    private static void CreateFixtureImage(string path, Color color)
    {
        using var bitmap = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.Clear(color);
        bitmap.Save(path, ImageFormat.Png);
    }

    private static string SafeValue(FlaUI.Core.AutomationElements.AutomationElement element)
    {
        try { return element.Patterns.Value.Pattern.Value; }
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

    private static void WaitUntil(Func<bool> condition, TimeSpan timeout, string failureMessage)
    {
        Assert.True(WaitUntil(condition, timeout), failureMessage);
    }
}
