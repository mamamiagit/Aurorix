using System.Diagnostics;
using System.Runtime.ExceptionServices;
using FlaUI.Core;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Xunit;

namespace Aurorix.UiTests;

public sealed class MainWindowSmokeTests
{
    [Fact]
    public void Application_launches_and_exposes_primary_workflows()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                RunUiTest();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "UI automation did not finish within two minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunUiTest()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");

        Assert.True(File.Exists(executable), $"Aurorix executable was not found: {executable}");

        string isolatedAppData = Path.Combine(Path.GetTempPath(), "AurorixUiTest", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(isolatedAppData);

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add("--ui-test");
        startInfo.Environment["APPDATA"] = isolatedAppData;

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Aurorix.");

        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();

            var desktop = automation.GetDesktop();
            var window = WaitForMainWindow(desktop, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);
            Assert.Equal("Aurorix", window!.Name);

            var tabs = window.FindAllDescendants(cf => cf.ByControlType(ControlType.TabItem))
                .Select(tab => tab.Name)
                .ToHashSet(StringComparer.Ordinal);

            string[] expectedTabs =
            {
                "Boxart/Cover",
                "Background",
                "Icon/Banner",
                "Screenshots",
                "Online Assets",
                "Database",
            };

            foreach (string tab in expectedTabs)
                Assert.Contains(tab, tabs);

            string[] expectedControls =
            {
                "Scan For Games",
                "Check Missing Artwork",
                "Batch Download All Artwork",
                "Batch Apply Metadata (OG Xbox + Xbox 360)",
            };

            foreach (string controlName in expectedControls)
            {
                var control = window.FindFirstDescendant(cf => cf.ByName(controlName));
                Assert.NotNull(control);
            }

            foreach (string menuName in new[] { "File", "Settings", "View" })
            {
                var menu = window.FindFirstDescendant(cf => cf.ByName(menuName));
                Assert.NotNull(menu);
            }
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
            catch (InvalidOperationException)
            {
                // The application already exited.
            }

            try { Directory.Delete(isolatedAppData, recursive: true); }
            catch (IOException) { /* best-effort cleanup after process shutdown */ }
            catch (UnauthorizedAccessException) { /* best-effort cleanup after process shutdown */ }
        }
    }

    private static FlaUI.Core.AutomationElements.Window? WaitForMainWindow(
        FlaUI.Core.AutomationElements.AutomationElement desktop,
        TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            var element = desktop.FindFirstDescendant(cf =>
                cf.ByName("Aurorix").And(cf.ByControlType(ControlType.Window)));

            if (element is not null)
                return element.AsWindow();

            Thread.Sleep(250);
        }

        return null;
    }
}
