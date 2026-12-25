using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.ExceptionServices;
using FlaUI.Core;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Xunit;

namespace Aurorix.UiTests;

public sealed class ZeroDestinationArtworkWorkflowTests
{
    [Theory]
    [InlineData("Icon/Banner", "IconPreview", "ReplaceSelectedIconBanner", "IconBannerStatus")]
    [InlineData("Screenshots", "ScreenshotPreview", "ReplaceSelectedScreenshot", "ScreenshotStatus")]
    public void Artwork_import_reports_failure_when_matching_folder_disappears_before_save(
        string tabName, string previewAutomationId, string importButtonAutomationId, string statusAutomationId)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunTest(tabName, previewAutomationId, importButtonAutomationId, statusAutomationId); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "Zero-destination artwork UI test did not finish within two minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunTest(string tabName, string previewAutomationId, string importButtonAutomationId, string statusAutomationId)
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Aurorix executable was not found: {executable}");

        string root = Path.Combine(Path.GetTempPath(), "AurorixZeroDestinationUiTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string gameData = Path.Combine(root, "GameData");
        string gameFolder = Path.Combine(gameData, "12345678_ABCDEF12");
        string iconImage = Path.Combine(root, "icon.png");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(gameFolder);
        using (var bitmap = new Bitmap(64, 64, PixelFormat.Format32bppArgb))
        {
            using (Graphics graphics = Graphics.FromImage(bitmap))
                graphics.Clear(Color.FromArgb(255, 220, 80, 40));
            bitmap.Save(iconImage, ImageFormat.Png);
        }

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

            var tab = window.FindFirstDescendant(cf =>
                cf.ByName(tabName).And(cf.ByControlType(ControlType.TabItem)));
            Assert.NotNull(tab);
            tab!.Click();
            Thread.Sleep(250);

            if (!string.IsNullOrWhiteSpace(previewAutomationId))
            {
                var preview = window.FindFirstDescendant(cf => cf.ByAutomationId(previewAutomationId));
                Assert.NotNull(preview);
                preview!.Click();
            }

            // Simulate a removable drive or folder disappearing after the asset was loaded.
            Directory.Delete(gameFolder, recursive: true);

            var replaceButton = window.FindFirstDescendant(cf => cf.ByAutomationId(importButtonAutomationId));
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
            Keyboard.Type(iconImage);
            var openButton = WaitForElement(fileDialog,
                cf => cf.ByAutomationId("1").And(cf.ByName("Open")).And(cf.ByControlType(ControlType.Button)),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(openButton);
            openButton!.Patterns.Invoke.Pattern.Invoke();

            var failureDialog = WaitForElement(desktop,
                cf => cf.ByName("Save failed").And(cf.ByControlType(ControlType.Window)),
                TimeSpan.FromSeconds(15));
            Assert.NotNull(failureDialog);

            var status = window.FindFirstDescendant(cf => cf.ByAutomationId(statusAutomationId));
            Assert.NotNull(status);
            Assert.Contains("was not written", status!.Name, StringComparison.OrdinalIgnoreCase);

            var okButton = failureDialog!.FindFirstDescendant(cf =>
                cf.ByName("OK").And(cf.ByControlType(ControlType.Button)));
            Assert.NotNull(okButton);
            okButton!.Patterns.Invoke.Pattern.Invoke();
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
}
