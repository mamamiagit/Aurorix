using System.Diagnostics;
using System.Runtime.ExceptionServices;
using FlaUI.Core;
using Application = FlaUI.Core.Application;
using FlaUI.UIA3;
using Xunit;

namespace Aurorix.UiTests;

public sealed class GameDataAvailabilityWorkflowTests
{
    [Fact]
    public void Scan_reports_a_GameData_path_that_disappears_after_a_successful_scan()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunWorkflow(); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)),
            "GameData availability UI workflow did not finish within two minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunWorkflow()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Aurorix executable was not found: {executable}");

        string root = Path.Combine(Path.GetTempPath(), "AurorixGameDataAvailabilityUiTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string gameData = Path.Combine(root, "RemovableDrive", "Apps", "Aurora", "Data", "GameData");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(Path.Combine(gameData, "12345678_ABCDEF12"));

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
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);

            var pathInput = window!.FindFirstDescendant(cf => cf.ByAutomationId("GameDataPath"));
            var scanButton = window.FindFirstDescendant(cf => cf.ByAutomationId("ScanForGames"));
            var status = window.FindFirstDescendant(cf => cf.ByAutomationId("GameScanStatus"));
            Assert.NotNull(pathInput);
            Assert.NotNull(scanButton);
            Assert.NotNull(status);

            pathInput!.Patterns.Value.Pattern.SetValue(gameData);
            scanButton!.Click();
            Assert.True(WaitUntil(
                () => status!.Name.Contains("1 game(s) loaded", StringComparison.Ordinal),
                TimeSpan.FromSeconds(15)),
                $"The valid fixture GameData folder was not scanned. Status: {status!.Name}");

            // Simulate a removable USB drive being disconnected after the initial scan.
            Directory.Delete(Path.Combine(gameData, "12345678_ABCDEF12"), recursive: true);
            Directory.Delete(gameData, recursive: true);

            scanButton.Click();
            Assert.True(WaitUntil(
                () => status!.Name.Contains("GameData folder not found", StringComparison.Ordinal),
                TimeSpan.FromSeconds(15)),
                $"A disconnected GameData path was not reported. Status: {status!.Name}");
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
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (condition())
                return true;
            Thread.Sleep(100);
        }

        return condition();
    }
}
