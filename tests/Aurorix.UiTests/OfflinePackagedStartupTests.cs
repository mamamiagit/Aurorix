using System.Diagnostics;
using System.Runtime.ExceptionServices;
using FlaUI.Core;
using Application = FlaUI.Core.Application;
using FlaUI.UIA3;
using Xunit;

namespace Aurorix.UiTests;

public sealed class OfflinePackagedStartupTests
{
    [Fact]
    public void Published_executable_starts_and_saves_settings_with_network_blocked()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunOfflineStartup(); }
            catch (Exception ex) { failure = ex; }
        })
        {
            IsBackground = true,
            Name = "Aurorix offline packaged startup verification",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)),
            "Offline packaged startup verification did not finish within two minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static T? WaitFor<T>(Func<T?> find, TimeSpan timeout) where T : class
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            T? element = find();
            if (element is not null)
                return element;
            Thread.Sleep(50);
        }

        return find();
    }

    private static void RunOfflineStartup()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the published Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Published executable was not found: {executable}");

        string profileRoot = Path.Combine(Path.GetTempPath(), "Aurorix Offline Profile - spaces - 漢字");
        string profile = Path.Combine(profileRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        // Use the app's explicit UI-test switch only to redirect settings into this
        // disposable profile. No provider fixture URLs are supplied, so the published app
        // still opens the normal MainForm and exercises its real local startup path.
        startInfo.ArgumentList.Add("--ui-test");
        startInfo.Environment["AURORIX_UI_TEST_SETTINGS_DIRECTORY"] = profile;

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start the published Aurorix executable.");
        int processId = process.Id;

        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);
            Assert.Equal("Aurorix", window!.Name);

            var desktop = automation.GetDesktop();
            var settingsMenu = window.FindFirstDescendant(cf => cf.ByName("Settings"));
            Assert.NotNull(settingsMenu);
            settingsMenu!.Click();
            var preferencesOption = WaitFor(
                () => window.FindFirstDescendant(cf => cf.ByName("Preferences...")),
                TimeSpan.FromSeconds(5));
            Assert.NotNull(preferencesOption);
            preferencesOption!.Click();
            var settingsWindow = WaitFor(
                () => desktop.FindFirstDescendant(cf => cf.ByName("Aurorix Settings")),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(settingsWindow);
            var settingsOk = settingsWindow!.FindFirstDescendant(cf => cf.ByName("OK"));
            Assert.NotNull(settingsOk);
            settingsOk!.Click();

            using (var closeProcess = Process.GetProcessById(processId))
            {
                Assert.True(closeProcess.CloseMainWindow(), "Aurorix did not expose a closeable main window.");
                Assert.True(closeProcess.WaitForExit(15000),
                    "Aurorix did not shut down cleanly after the offline startup check.");
            }

            string settingsPath = Path.Combine(profile, "Aurorix", "settings.json");
            Assert.True(File.Exists(settingsPath),
                "Aurorix did not persist first-run settings in the isolated Unicode profile.");
            using (var settings = System.Text.Json.JsonDocument.Parse(File.ReadAllText(settingsPath)))
                Assert.Equal("#107C10", settings.RootElement.GetProperty("ThemeAccentColor").GetString());

            // Simulate an in-place app update while the application is closed. User settings
            // must remain in the isolated AppData profile rather than beside the executable.
            string updatePayload = Path.Combine(profile, "Aurorix-update.exe");
            File.Copy(executable, updatePayload);
            File.Copy(updatePayload, executable, overwrite: true);

            var upgradedStartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(executable)!,
            };
            upgradedStartInfo.ArgumentList.Add("--ui-test");
            upgradedStartInfo.Environment["AURORIX_UI_TEST_SETTINGS_DIRECTORY"] = profile;

            using var upgradedProcess = Process.Start(upgradedStartInfo)
                ?? throw new InvalidOperationException("Failed to start Aurorix after replacing the executable.");
            using var upgradedApplication = Application.Attach(upgradedProcess);
            using var upgradedAutomation = new UIA3Automation();
            var upgradedWindow = upgradedApplication.GetMainWindow(upgradedAutomation, TimeSpan.FromSeconds(30));
            Assert.NotNull(upgradedWindow);
            Assert.Equal("Aurorix", upgradedWindow!.Name);
            Assert.True(upgradedProcess.CloseMainWindow(), "Updated Aurorix did not expose a closeable main window.");
            Assert.True(upgradedProcess.WaitForExit(15000),
                "Updated Aurorix did not shut down cleanly.");

            using var retainedSettings = System.Text.Json.JsonDocument.Parse(File.ReadAllText(settingsPath));
            Assert.Equal("#107C10", retainedSettings.RootElement.GetProperty("ThemeAccentColor").GetString());
        }
        finally
        {
            try
            {
                using var cleanupProcess = Process.GetProcessById(processId);
                if (!cleanupProcess.HasExited)
                {
                    cleanupProcess.Kill(entireProcessTree: true);
                    cleanupProcess.WaitForExit(10000);
                }
            }
            catch (ArgumentException)
            {
                // The application already exited.
            }

            try { Directory.Delete(profile, recursive: true); }
            catch (IOException) { /* best-effort cleanup after process shutdown */ }
            catch (UnauthorizedAccessException) { /* best-effort cleanup after process shutdown */ }

            try
            {
                if (Directory.Exists(profileRoot) && !Directory.EnumerateFileSystemEntries(profileRoot).Any())
                    Directory.Delete(profileRoot);
            }
            catch (IOException) { /* best-effort cleanup of the temporary profile root */ }
            catch (UnauthorizedAccessException) { /* best-effort cleanup of the temporary profile root */ }
        }
    }
}
