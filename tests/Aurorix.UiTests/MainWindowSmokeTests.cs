using System.Diagnostics;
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
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Aurorix executable was not found: {executable}");

        string appData = Path.Combine(Path.GetTempPath(), "AurorixStartupUiTest", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(appData);
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.Environment["APPDATA"] = appData;

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Aurorix.");
        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);
            Assert.Equal("Aurora Asset Studio", window!.Title);

            string[] tabs = window.FindAllDescendants(cf => cf.ByControlType(ControlType.TabItem))
                .Select(tab => tab.Name)
                .ToArray();

            Assert.Contains("Boxart/Cover", tabs);
            Assert.Contains("Background", tabs);
            Assert.Contains("Icon/Banner", tabs);
            Assert.Contains("Screenshots", tabs);
            Assert.Contains("Online Assets", tabs);
            Assert.Contains("Database", tabs);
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
