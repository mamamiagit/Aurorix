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
    public void Main_window_starts_and_exposes_primary_workflow_tabs()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunUiTest(); }
            catch (Exception ex) { failure = ex; }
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
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurora Asset Studio.exe.");
        Assert.True(File.Exists(executable), $"Aurora Asset Studio executable was not found: {executable}");

        string appData = Path.Combine(Path.GetTempPath(), "AurorixStartupUiTest", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(appData);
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
            Assert.Equal("Aurora Asset Studio", window!.Name);

            string[] tabs = window.FindAllDescendants(cf => cf.ByControlType(ControlType.TabItem))
                .Select(tab => tab.Name)
                .ToArray();

            foreach (string expected in new[]
            {
                "Boxart/Cover",
                "Background",
                "Icon/Banner",
                "Screenshots",
                "Online Assets",
                "Database",
            })
            {
                Assert.Contains(expected, tabs);
            }

            foreach (string expected in new[] { "File", "Settings", "View" })
                Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName(expected)));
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

            try { Directory.Delete(appData, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
