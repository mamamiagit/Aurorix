using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.ExceptionServices;
using AuroraAssetTool.AssetFormat;
using FlaUI.Core;
using Application = FlaUI.Core.Application;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Xunit;

namespace Aurorix.UiTests;

public sealed class ArtworkWorkflowTests
{
    [Fact]
    public void Cover_import_through_file_picker_saves_asset_to_every_matching_game_folder()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunCoverImportWorkflow(); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "Cover import UI workflow did not finish within two minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunCoverImportWorkflow()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Aurorix executable was not found: {executable}");

        string root = Path.Combine(Path.GetTempPath(), "AurorixArtworkUiTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string gameData = Path.Combine(root, "GameData");
        string firstGameFolder = Path.Combine(gameData, "12345678_ABCDEF12");
        string secondGameFolder = Path.Combine(gameData, "12345678_ABCDEF13");
        string sourceImage = Path.Combine(root, "fixture-cover.png");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(firstGameFolder);
        Directory.CreateDirectory(secondGameFolder);
        CreateFixtureImage(sourceImage);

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
            var scanButton = window.FindFirstDescendant(cf => cf.ByAutomationId("ScanForGames"));
            Assert.NotNull(gameDataInput);
            Assert.NotNull(titleIdInput);
            Assert.NotNull(scanButton);
            gameDataInput!.Patterns.Value.Pattern.SetValue(gameData);
            scanButton!.Click();

            Assert.True(WaitUntil(
                () => string.Equals(SafeValue(titleIdInput!), "12345678", StringComparison.OrdinalIgnoreCase),
                TimeSpan.FromSeconds(15)),
                $"Scanning the fixture GameData folder did not select Title ID 12345678. Current value: '{SafeValue(titleIdInput!)}'.");

            var coverTab = window.FindFirstDescendant(cf =>
                cf.ByName("Boxart/Cover").And(cf.ByControlType(ControlType.TabItem)));
            Assert.NotNull(coverTab);
            coverTab!.Click();

            var replaceButton = window.FindFirstDescendant(cf => cf.ByAutomationId("ReplaceCoverFromFile"));
            Assert.NotNull(replaceButton);
            replaceButton!.Click();

            var fileDialog = WaitForElement(desktop,
                cf => cf.ByName("Open").And(cf.ByControlType(ControlType.Window)),
                TimeSpan.FromSeconds(15));
            Assert.NotNull(fileDialog);

            var editFields = fileDialog!.FindAllDescendants(cf => cf.ByControlType(ControlType.Edit));
            var fileNameInput = editFields.FirstOrDefault(element =>
                SafeAutomationId(element) == "1148" ||
                SafeName(element).Contains("File name", StringComparison.OrdinalIgnoreCase));
            if (fileNameInput is null)
            {
                string fields = string.Join(" | ", editFields.Select(element =>
                    $"AutomationId='{SafeAutomationId(element)}', Name='{SafeName(element)}'"));
                throw new InvalidOperationException("Could not identify the file-name field in the Windows dialog. Edit controls: " + fields);
            }

            // Avoid ValuePattern on the hosted Windows file dialog. Use mouse and keyboard input,
            // then click the dialog's Open button to close the modal picker deterministically.
            fileNameInput.Click();
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
            Keyboard.Type(sourceImage);
            bool pathEntered = WaitUntil(() =>
                string.Equals(SafeValue(fileNameInput), sourceImage, StringComparison.OrdinalIgnoreCase),
                TimeSpan.FromSeconds(5));
            string enteredPath = SafeValue(fileNameInput);
            if (!pathEntered)
            {
                string controls = string.Join(Environment.NewLine, fileDialog.FindAllDescendants()
                    .Take(150)
                    .Select(element => $"{SafeControlType(element)} | id='{SafeAutomationId(element)}' | name='{SafeName(element)}' | value='{SafeValue(element)}'"));
                throw new InvalidOperationException(
                    $"The selected file-name control did not contain the fixture path. Expected '{sourceImage}', actual '{enteredPath}'. Dialog controls:{Environment.NewLine}{controls}");
            }

            // The common dialog also exposes a separate "Open" drop-down button.
            // Native button ID 1 is the actual confirmation button.
            var openButton = WaitForElement(fileDialog,
                cf => cf.ByAutomationId("1").And(cf.ByName("Open")).And(cf.ByControlType(ControlType.Button)),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(openButton);
            openButton!.Patterns.Invoke.Pattern.Invoke();

            bool dialogClosed = WaitUntil(() =>
                desktop.FindFirstDescendant(cf => cf.ByName("Open").And(cf.ByControlType(ControlType.Window))) is null,
                TimeSpan.FromSeconds(10));
            Assert.True(dialogClosed, "The Windows file picker remained open after selecting the fixture image.");

            var status = WaitForElement(window, cf => cf.ByAutomationId("CoverStatus"), TimeSpan.FromSeconds(5));
            Assert.NotNull(status);
            bool saved = WaitUntil(() => status!.Name.StartsWith("Saved", StringComparison.Ordinal),
                TimeSpan.FromSeconds(20));
            if (!saved)
            {
                var dialogs = desktop.FindAllDescendants(cf => cf.ByControlType(ControlType.Window))
                    .Select(element => $"{SafeName(element)} [{SafeAutomationId(element)}]")
                    .ToArray();
                throw new InvalidOperationException(
                    $"The cover import did not report a save. Current status: '{SafeName(status!)}'. Open windows: {string.Join(" | ", dialogs)}");
            }

            string coverAssetName = "GC12345678.asset";
            string firstAssetPath = Path.Combine(firstGameFolder, coverAssetName);
            string secondAssetPath = Path.Combine(secondGameFolder, coverAssetName);
            WaitUntil(() => File.Exists(firstAssetPath) && File.Exists(secondAssetPath),
                TimeSpan.FromSeconds(20), "The cover import reported success but did not create the asset in every matching GameData folder.");

            Assert.True(File.Exists(firstAssetPath), "The first matching GameData folder did not receive the cover asset.");
            Assert.True(File.Exists(secondAssetPath), "The second matching GameData folder did not receive the cover asset.");

            VerifyCoverAsset(firstAssetPath);
            VerifyCoverAsset(secondAssetPath);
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

    private static string SafeName(FlaUI.Core.AutomationElements.AutomationElement element)
    {
        try { return element.Name; }
        catch (Exception ex) { return $"<name unavailable: {ex.GetType().Name}>"; }
    }

    private static string SafeAutomationId(FlaUI.Core.AutomationElements.AutomationElement element)
    {
        try { return element.AutomationId; }
        catch (Exception ex) { return $"<id unavailable: {ex.GetType().Name}>"; }
    }

    private static string SafeValue(FlaUI.Core.AutomationElements.AutomationElement element)
    {
        try { return element.Patterns.Value.Pattern.Value; }
        catch { return ""; }
    }

    private static string SafeControlType(FlaUI.Core.AutomationElements.AutomationElement element)
    {
        try { return element.ControlType.ToString(); }
        catch { return "<control type unavailable>"; }
    }

    private static void CreateFixtureImage(string path)
    {
        using var bitmap = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.Clear(Color.FromArgb(255, 32, 160, 224));
        bitmap.Save(path, ImageFormat.Png);
    }

    private static void VerifyCoverAsset(string path)
    {
        var asset = AssetFile.LoadOrCreate(path, out bool damaged);
        Assert.False(damaged, $"The saved asset was reported as damaged: {path}");
        Assert.True(asset.HasImage(AssetType.Boxart), $"The saved asset has no boxart image: {path}");

        using Bitmap? decoded = asset.GetImage(AssetType.Boxart);
        Assert.NotNull(decoded);
        Assert.Equal(ImageIO.AuroraCoverWidth, decoded!.Width);
        Assert.Equal(ImageIO.AuroraCoverHeight, decoded.Height);

        // The 64x64 fixture is aspect-fitted into the 900x600 cover canvas,
        // leaving horizontal padding and preserving the source color at center.
        Color pixel = decoded.GetPixel(decoded.Width / 2, decoded.Height / 2);
        Assert.InRange(Math.Abs(pixel.R - 32), 0, 24);
        Assert.InRange(Math.Abs(pixel.G - 160), 0, 24);
        Assert.InRange(Math.Abs(pixel.B - 224), 0, 24);
        Assert.Equal(255, pixel.A);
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
