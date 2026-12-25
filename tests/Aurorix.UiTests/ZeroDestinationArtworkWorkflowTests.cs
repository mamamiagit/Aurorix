using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.ExceptionServices;
using AuroraAssetTool.AssetFormat;
using FlaUI.Core;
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

    [Fact]
    public void Icon_import_reports_failure_when_matching_folder_disappears_before_save()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunZeroDestinationIconImport(); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "Zero-destination artwork UI test did not finish within two minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunZeroDestinationIconImport()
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
        CreateFixtureImage(iconImage, Color.FromArgb(255, 220, 80, 40));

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

            SelectTab(window, "Icon/Banner");
            var iconPreview = window.FindFirstDescendant(cf => cf.ByAutomationId("IconPreview"));
            Assert.NotNull(iconPreview);
            iconPreview!.Click();

            // Simulate a removable drive or folder disappearing after the asset was loaded.
            Directory.Delete(gameFolder, recursive: true);
            ImportThroughFilePicker(desktop, window, "ReplaceSelectedIconBanner", iconImage);

            var failureDialog = WaitForElement(desktop,
                cf => cf.ByName("Save failed").And(cf.ByControlType(ControlType.Window)),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(failureDialog);

            var status = window.FindFirstDescendant(cf => cf.ByAutomationId("IconBannerStatus"));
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

