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
        int applicationProcessId = 0;
        string activeStep = "starting UI automation";
        void ReportStep(string step) => Volatile.Write(ref activeStep, step);

        var thread = new Thread(() =>
        {
            try
            {
                RunUiTest(
                    ReportStep,
                    processId => Volatile.Write(ref applicationProcessId, processId));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        })
        {
            IsBackground = true,
            Name = "Aurorix Windows UI automation",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromMinutes(2)))
        {
            int processId = Volatile.Read(ref applicationProcessId);
            if (processId > 0)
            {
                try
                {
                    using var applicationProcess = Process.GetProcessById(processId);
                    if (!applicationProcess.HasExited)
                        applicationProcess.Kill(entireProcessTree: true);
                }
                catch (ArgumentException)
                {
                    // The application already exited.
                }
                catch (InvalidOperationException)
                {
                    // The process exited while the timeout handler was checking it.
                }
            }

            throw new TimeoutException(
                $"UI automation did not finish within two minutes. Last recorded step: {Volatile.Read(ref activeStep)}.");
        }

        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunUiTest(Action<string> reportStep, Action<int> onProcessStarted)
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

        reportStep("starting the standalone Aurorix executable");
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Aurorix.");
        onProcessStarted(process.Id);

        try
        {
            reportStep("attaching FlaUI to the application process");
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();

            reportStep("waiting for the main window");
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);
            Assert.Equal("Aurorix", window!.Name);

            reportStep("checking the main toolbar");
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
                "Open Aurorix settings",
            })
            {
                var toolbarButton = window.FindFirstDescendant(cf => cf.ByName(toolbarAction));
                Assert.True(toolbarButton is not null, $"Missing accessible toolbar action: {toolbarAction}");
            }

            var settingsButton = window.FindFirstDescendant(cf => cf.ByName("Open Aurorix settings"));
            Assert.NotNull(settingsButton);
            settingsButton!.Click();
            var settingsDialog = automation.GetDesktop().FindFirstDescendant(cf =>
                cf.ByName("Aurorix Settings").And(cf.ByControlType(ControlType.Window)));
            Assert.NotNull(settingsDialog);
            Assert.NotNull(settingsDialog!.FindFirstDescendant(cf => cf.ByName("Appearance")));
            var cancelSettings = settingsDialog.FindFirstDescendant(cf =>
                cf.ByName("Cancel").And(cf.ByControlType(ControlType.Button)));
            Assert.NotNull(cancelSettings);
            cancelSettings!.Click();

            reportStep("checking the main navigation tabs");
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

            reportStep("checking Advanced and Database workflows");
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

            reportStep("checking online asset actions and layout");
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

            reportStep("checking toolbar shortcuts and Settings import actions");
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("Open Aurorix settings")));
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("Open Aurorix GitHub repository")));
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("Send feedback or report an issue")));
            var settingsGear = window.FindFirstDescendant(cf => cf.ByName("Open Aurorix settings"));
            Assert.NotNull(settingsGear);
            settingsGear!.Click();
            var settingsDialogForImports = automation.GetDesktop().FindFirstDescendant(cf =>
                cf.ByName("Aurorix Settings").And(cf.ByControlType(ControlType.Window)));
            Assert.NotNull(settingsDialogForImports);
            Assert.NotNull(settingsDialogForImports!.FindFirstDescendant(cf => cf.ByName("Import offline game lists...")));
            Assert.NotNull(settingsDialogForImports.FindFirstDescendant(cf => cf.ByName("Update online game lists")));
            var closeSettingsForImports = settingsDialogForImports.FindFirstDescendant(cf =>
                cf.ByName("Cancel").And(cf.ByControlType(ControlType.Button)));
            Assert.NotNull(closeSettingsForImports);
            closeSettingsForImports!.Click();

            reportStep("moving focus across icon-bearing toolbar buttons");
            // Repeatedly move keyboard focus across icon-bearing WinForms buttons.
            // Their LostFocus handlers replace the corresponding ImageList glyph.
            foreach (string buttonName in new[] { "Browse", "Scan For Games", "Check Missing Artwork" })
            {
                var iconButton = window.FindFirstDescendant(cf => cf.ByName(buttonName));
                Assert.NotNull(iconButton);
                iconButton!.Focus();
            }

            reportStep("opening the Credits window");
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
            reportStep("finishing UI verification");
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
