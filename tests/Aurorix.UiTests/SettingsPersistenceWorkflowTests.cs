using System.Diagnostics;
using System.Runtime.ExceptionServices;
using FlaUI.Core;
using Application = FlaUI.Core.Application;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Xunit;

namespace Aurorix.UiTests;

public sealed class SettingsPersistenceWorkflowTests
{
    [Fact]
    public void Unreadable_settings_and_failed_save_are_reported_without_closing_the_application()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunSettingsPersistenceWorkflow(); }
            catch (Exception ex) { failure = ex; }
        })
        {
            IsBackground = true,
            Name = "Aurorix settings persistence UI automation",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)),
            "Settings persistence UI workflow did not finish within two minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunSettingsPersistenceWorkflow()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Aurorix executable was not found: {executable}");

        string root = Path.Combine(Path.GetTempPath(), "AurorixSettingsUiTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string settingsFileAsDirectory = Path.Combine(appData, "Aurorix", "settings.json");
        Directory.CreateDirectory(settingsFileAsDirectory);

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
        int processId = process.Id;

        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
            var desktop = automation.GetDesktop();
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);

            var loadWarning = WaitFor(
                () => desktop.FindFirstDescendant(cf =>
                    cf.ByName("Settings could not be loaded").And(cf.ByControlType(ControlType.Window))),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(loadWarning);
            Assert.Contains("Default preferences are active",
                string.Join(" ", loadWarning!.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
                    .Select(element => element.Name)),
                StringComparison.OrdinalIgnoreCase);
            var loadOk = loadWarning.FindFirstDescendant(cf =>
                cf.ByName("OK").And(cf.ByControlType(ControlType.Button)));
            Assert.NotNull(loadOk);
            loadOk!.Click();

            var settingsMenu = window!.FindFirstDescendant(cf => cf.ByName("Settings"));
            Assert.NotNull(settingsMenu);
            settingsMenu!.Click();

            var preferencesOption = WaitFor(
                () => window.FindFirstDescendant(cf => cf.ByName("Preferences...")),
                TimeSpan.FromSeconds(5));
            Assert.NotNull(preferencesOption);
            preferencesOption!.Click();

            var settingsWindow = WaitFor(
                () => desktop.FindFirstDescendant(cf =>
                    cf.ByName("Aurorix Settings").And(cf.ByControlType(ControlType.Window))),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(settingsWindow);
            var artworkTab = settingsWindow!.FindFirstDescendant(cf => cf.ByName("Artwork"));
            Assert.NotNull(artworkTab);
            artworkTab!.Click();
            var compressionOption = WaitFor(
                () => settingsWindow.FindFirstDescendant(cf => cf.ByName("Use BC3 (DXT5) compression for saved artwork")),
                TimeSpan.FromSeconds(5));
            Assert.NotNull(compressionOption);
            compressionOption!.Click();
            var settingsOk = settingsWindow.FindFirstDescendant(cf =>
                cf.ByName("OK").And(cf.ByControlType(ControlType.Button)));
            Assert.NotNull(settingsOk);
            settingsOk!.Click();

            var saveWarning = WaitFor(
                () => desktop.FindFirstDescendant(cf =>
                    cf.ByName("Settings could not be saved").And(cf.ByControlType(ControlType.Window))),
                TimeSpan.FromSeconds(10));
            Assert.NotNull(saveWarning);
            Assert.Contains("active for this session",
                string.Join(" ", saveWarning!.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
                    .Select(element => element.Name)),
                StringComparison.OrdinalIgnoreCase);
            var saveOk = saveWarning.FindFirstDescendant(cf =>
                cf.ByName("OK").And(cf.ByControlType(ControlType.Button)));
            Assert.NotNull(saveOk);
            saveOk!.Click();

            using (var currentProcess = Process.GetProcessById(processId))
                Assert.False(currentProcess.HasExited);
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("Settings")));
        }
        finally
        {
            try
            {
                using var cleanupProcess = Process.GetProcessById(processId);
                if (!cleanupProcess.HasExited)
                {
                    cleanupProcess.CloseMainWindow();
                    if (!cleanupProcess.WaitForExit(5000))
                        cleanupProcess.Kill(entireProcessTree: true);
                }
            }
            catch (ArgumentException)
            {
                // The application has already exited.
            }
            catch (InvalidOperationException)
            {
                // The process exited while the cleanup handle was being inspected.
            }

            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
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
}
