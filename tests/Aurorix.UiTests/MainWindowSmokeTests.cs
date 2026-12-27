using System.Diagnostics;
using System.Runtime.ExceptionServices;
using FlaUI.Core;
using Application = FlaUI.Core.Application;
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

            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);
            Assert.Equal("Aurorix", window!.Name);

            foreach (string toolbarAction in new[]
            {
                "Browse for GameData folder",
                "Scan GameData for games",
                "Check missing artwork",
                "Batch download all artwork",
                "Load cover asset",
                "Load background asset",
                "Load icon and banner assets",
                "Load screenshot assets",
                "Open Aurorix GitHub repository",
                "Open Aurorix credits",
                "Send feedback or report an issue",
                "Toggle light/dark mode",
            })
            {
                var toolbarButton = window.FindFirstDescendant(cf => cf.ByName(toolbarAction));
                Assert.NotNull(toolbarButton);
            }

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
                "Advanced",
            };

            foreach (string tab in expectedTabs)
                Assert.Contains(tab, tabs);

            string[] expectedControls =
            {
                "Scan For Games",
                "Check Missing Artwork",
                "Batch Download All Artwork",
            };

            foreach (string controlName in expectedControls)
            {
                var control = window.FindFirstDescendant(cf => cf.ByName(controlName));
                Assert.NotNull(control);
            }

            var advancedTab = window.FindFirstDescendant(cf =>
                cf.ByName("Advanced").And(cf.ByControlType(ControlType.TabItem)));
            Assert.NotNull(advancedTab);
            advancedTab!.Click();

            var databaseTab = window.FindFirstDescendant(cf =>
                cf.ByName("Database").And(cf.ByControlType(ControlType.TabItem)));
            Assert.NotNull(databaseTab);
            databaseTab!.Click();
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByAutomationId("LoadContentDatabase")));

            var metadataTab = window.FindFirstDescendant(cf =>
                cf.ByName("Metadata").And(cf.ByControlType(ControlType.TabItem)));
            Assert.NotNull(metadataTab);
            metadataTab!.Click();

            foreach (string controlName in new[] { "Apply Metadata to Selected Game", "Batch Apply Metadata" })
            {
                var control = window.FindFirstDescendant(cf => cf.ByName(controlName));
                Assert.NotNull(control);
            }

            var onlineAssetsTab = window.FindFirstDescendant(cf =>
                cf.ByName("Online Assets").And(cf.ByControlType(ControlType.TabItem)));
            Assert.NotNull(onlineAssetsTab);
            onlineAssetsTab!.Click();
            string[] onlineActionIds =
            {
                "SearchCovers",
                "DownloadAllArtwork",
                "GetScreenshots",
                "BatchDownloadAllScreenshots",
            };
            var onlineActionButtons = onlineActionIds
                .Select(automationId => window.FindFirstDescendant(cf => cf.ByAutomationId(automationId)))
                .ToArray();
            Assert.All(onlineActionButtons, Assert.NotNull);

            // These four actions must remain in one horizontal row. Comparing their
            // automation bounds catches layout regressions that place batch screenshots
            // on a separate line or shift one button vertically.
            double actionRowTop = onlineActionButtons[0]!.BoundingRectangle.Top;
            double actionButtonHeight = onlineActionButtons[0]!.BoundingRectangle.Height;
            foreach (var actionButton in onlineActionButtons.Skip(1))
            {
                Assert.InRange(Math.Abs(actionButton!.BoundingRectangle.Top - actionRowTop), 0, 2);
                Assert.InRange(Math.Abs(actionButton.BoundingRectangle.Height - actionButtonHeight), 0, 1);
            }

            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("Browse")));
            Assert.Null(window.FindFirstDescendant(cf => cf.ByName("Browse...")));

            Assert.Null(window.FindFirstDescendant(cf => cf.ByName("View")));

            var themeToggle = window.FindFirstDescendant(cf => cf.ByName("Toggle light/dark mode"));
            Assert.NotNull(themeToggle);

            foreach (string menuName in new[] { "File", "Settings" })
            {
                var menu = window.FindFirstDescendant(cf => cf.ByName(menuName));
                Assert.NotNull(menu);
            }

            var fileMenu = window.FindFirstDescendant(cf => cf.ByName("File"));
            Assert.NotNull(fileMenu);
            fileMenu!.Click();
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("Import Offline Game Lists...")));
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("Update Offline Game Lists")));

            // Repeatedly move keyboard focus across icon-bearing WinForms buttons.
            // Their LostFocus handlers replace the corresponding ImageList glyph.
            foreach (string buttonName in new[] { "Browse", "Scan For Games", "Check Missing Artwork" })
            {
                var iconButton = window.FindFirstDescendant(cf => cf.ByName(buttonName));
                Assert.NotNull(iconButton);
                iconButton!.SetFocus();
            }

            var creditsButton = window.FindFirstDescendant(cf => cf.ByName("Open Aurorix credits"));
            Assert.NotNull(creditsButton);
            creditsButton!.Click();

            var desktop = automation.GetDesktop();
            Assert.True(WaitUntil(() =>
                desktop.FindFirstDescendant(cf => cf.ByName("About Aurorix").And(cf.ByControlType(ControlType.Window))) is not null,
                TimeSpan.FromSeconds(5)),
                "The Credits window did not appear in the desktop window tree after its toolbar action.");

            var creditsWindow = desktop.FindFirstDescendant(
                cf => cf.ByName("About Aurorix").And(cf.ByControlType(ControlType.Window)));
            Assert.NotNull(creditsWindow);
            Assert.NotNull(creditsWindow!.FindFirstDescendant(cf => cf.ByAutomationId("CreditsDetails")));
            var closeCredits = creditsWindow.FindFirstDescendant(cf => cf.ByAutomationId("CreditsClose"));
            Assert.NotNull(closeCredits);
            closeCredits!.Click();
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    bool exitedCleanly = process.WaitForExit(10000);
                    int? exitCode = exitedCleanly ? process.ExitCode : null;
                    if (!exitedCleanly)
                        process.Kill(entireProcessTree: true);

                    Assert.True(exitedCleanly,
                        "Aurorix did not close cleanly after repeatedly changing focus on icon-bearing buttons. " +
                        "A WinForms exception dialog may have blocked shutdown.");
                    Assert.Equal(0, exitCode);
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

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (condition())
                return true;

            Thread.Sleep(50);
        }

        return condition();
    }
}
