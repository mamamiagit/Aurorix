using System.Diagnostics;
using System.Runtime.ExceptionServices;
using FlaUI.Core;
using FlaUI.Core.Definitions;
using Application = FlaUI.Core.Application;
using FlaUI.UIA3;
using Xunit;

namespace Aurorix.UiTests;

public sealed class GameDataDiscoveryWorkflowTests
{
    [Fact]
    public void Auto_detect_finds_fixture_drive_and_loads_duplicate_title_ids_once()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunAutoDetectWorkflow(); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)),
            "GameData auto-detection UI workflow did not finish within two minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void Auto_detect_rejects_malformed_layout_with_actionable_feedback()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunMalformedLayoutWorkflow(); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)),
            "Malformed GameData layout UI workflow did not finish within two minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunAutoDetectWorkflow()
    {
        string executable = GetExecutable();
        string root = Path.Combine(Path.GetTempPath(), "AurorixGameDataDiscoveryUiTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string usbRoot = Path.Combine(root, "RemovableDrive");
        string gameData = Path.Combine(usbRoot, "Apps", "Aurora", "Data", "GameData");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(Path.Combine(gameData, "DEADBEEF_00000001"));
        Directory.CreateDirectory(Path.Combine(gameData, "DEADBEEF_00000002"));
        Directory.CreateDirectory(Path.Combine(gameData, "12345678_00000001"));

        var startInfo = CreateStartInfo(executable, appData);
        startInfo.Environment["AURORIX_UI_TEST_USB_ROOT"] = usbRoot;
        startInfo.Environment["AURORIX_UI_TEST_GAME_NAMES"] =
            "{\"DEADBEEF\":\"Fixture Xbox 360 Game\",\"12345678\":\"Fixture Original Xbox Game\"}";
        startInfo.Environment["AURORIX_UI_TEST_ORIGINAL_XBOX_TITLE_IDS"] = "12345678";

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Aurorix.");
        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);

            var detectButton = window!.FindFirstDescendant(cf => cf.ByName("Auto-detect (USB)"));
            var pathInput = window.FindFirstDescendant(cf => cf.ByAutomationId("GameDataPath"));
            Assert.NotNull(detectButton);
            Assert.NotNull(pathInput);

            detectButton!.Click();

            Assert.True(WaitUntil(
                () => GetVisibleText(window).Contains(
                    "2 game(s) loaded from the offline title lists.",
                    StringComparison.Ordinal),
                TimeSpan.FromSeconds(20)),
                $"Auto-detection did not load the two unique fixture titles. Visible text: {GetVisibleText(window)}");

            string detectedPath = pathInput!.Patterns.Value.Pattern.Value;
            Assert.Equal(gameData, detectedPath);

            var selector = window.FindFirstDescendant(cf => cf.ByAutomationId("GameSelector"));
            Assert.NotNull(selector);
            selector!.Click();

            Assert.True(WaitUntil(() =>
            {
                string visible = GetVisibleText(window);
                return visible.Contains("Fixture Xbox 360 Game", StringComparison.Ordinal) &&
                       visible.Contains("Fixture Original Xbox Game", StringComparison.Ordinal);
            }, TimeSpan.FromSeconds(5)),
                $"The game selector did not expose both fixture names. Visible text: {GetVisibleText(window)}");

            string selectorText = GetVisibleText(window);
            Assert.Contains("Xbox 360 Games", selectorText, StringComparison.Ordinal);
            Assert.Contains("Original Xbox Games", selectorText, StringComparison.Ordinal);
            Assert.Equal(1, CountOccurrences(selectorText, "Fixture Xbox 360 Game"));
            Assert.Equal(1, CountOccurrences(selectorText, "Fixture Original Xbox Game"));
        }
        finally
        {
            CloseProcess(process);
            TryDeleteDirectory(root);
        }
    }

    private static void RunMalformedLayoutWorkflow()
    {
        string executable = GetExecutable();
        string root = Path.Combine(Path.GetTempPath(), "AurorixMalformedGameDataUiTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string usbRoot = Path.Combine(root, "RemovableDrive");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(Path.Combine(usbRoot, "Apps", "Aurora", "Data", "NotGameData"));
        Directory.CreateDirectory(Path.Combine(usbRoot, "Aurora", "Data", "Games"));

        var startInfo = CreateStartInfo(executable, appData);
        startInfo.Environment["AURORIX_UI_TEST_USB_ROOT"] = usbRoot;

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Aurorix.");
        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);

            var detectButton = window!.FindFirstDescendant(cf => cf.ByName("Auto-detect (USB)"));
            var pathInput = window.FindFirstDescendant(cf => cf.ByAutomationId("GameDataPath"));
            Assert.NotNull(detectButton);
            Assert.NotNull(pathInput);
            detectButton!.Click();

            var desktop = automation.GetDesktop();
            Assert.True(WaitUntil(
                () => desktop.FindFirstDescendant(cf =>
                    cf.ByName("Not found").And(cf.ByControlType(ControlType.Window))) is not null,
                TimeSpan.FromSeconds(10)),
                "Malformed GameData layout did not produce the expected validation dialog.");

            var dialog = desktop.FindFirstDescendant(cf =>
                cf.ByName("Not found").And(cf.ByControlType(ControlType.Window)));
            Assert.NotNull(dialog);
            var closeDialog = dialog!.FindFirstDescendant(cf => cf.ByName("OK"));
            Assert.NotNull(closeDialog);
            closeDialog!.Click();

            Assert.True(WaitUntil(
                () => GetVisibleText(window).Contains(
                    "No valid Aurora GameData folder was found on the connected drive.",
                    StringComparison.Ordinal),
                TimeSpan.FromSeconds(5)),
                $"The malformed layout did not produce actionable status text. Visible text: {GetVisibleText(window)}");
            Assert.Equal(string.Empty, pathInput!.Patterns.Value.Pattern.Value);
        }
        finally
        {
            CloseProcess(process);
            TryDeleteDirectory(root);
        }
    }

    private static string GetExecutable()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Aurorix executable was not found: {executable}");
        return executable;
    }

    private static ProcessStartInfo CreateStartInfo(string executable, string appData)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add("--ui-test");
        startInfo.Environment["APPDATA"] = appData;
        return startInfo;
    }

    private static string GetVisibleText(FlaUI.Core.AutomationElements.AutomationElement window) =>
        string.Join(" | ", window.FindAllDescendants()
            .Select(element =>
            {
                try { return element.Name; }
                catch { return string.Empty; }
            })
            .Where(name => !string.IsNullOrWhiteSpace(name)));

    private static int CountOccurrences(string value, string search)
    {
        int count = 0;
        int offset = 0;
        while ((offset = value.IndexOf(search, offset, StringComparison.Ordinal)) >= 0)
        {
            count++;
            offset += search.Length;
        }

        return count;
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (condition())
                return true;
            Thread.Sleep(100);
        }

        return condition();
    }

    private static void CloseProcess(Process process)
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
    }

    private static void TryDeleteDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
