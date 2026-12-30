using System.Diagnostics;
using System.Runtime.ExceptionServices;
using FlaUI.Core;
using Application = FlaUI.Core.Application;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aurorix.UiTests;

public sealed class MetadataWorkflowTests
{
    [Fact]
    public void Metadata_preview_can_be_cancelled_and_batch_field_selection_applies_only_selected_fields()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunWorkflow(); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)),
            "Metadata UI workflow did not finish within three minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunWorkflow()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Aurorix executable was not found: {executable}");

        string root = Path.Combine(Path.GetTempPath(), "AurorixMetadataUiTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string dataRoot = Path.Combine(root, "Data");
        string gameData = Path.Combine(dataRoot, "GameData");
        string databaseFolder = Path.Combine(dataRoot, "Databases");
        string databasePath = Path.Combine(databaseFolder, "content.db");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(Path.Combine(gameData, "12345678_ABCDEF12"));
        Directory.CreateDirectory(databaseFolder);
        CreateFixtureDatabase(databasePath);

        using var fixtureServer = new OnlineAssetsWorkflowTests.XboxUnityFixtureServer();
        fixtureServer.Start();

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add("--ui-test");
        startInfo.Environment["APPDATA"] = appData;
        startInfo.Environment["AURORIX_UI_TEST_SETTINGS_DIRECTORY"] = appData;
        startInfo.Environment["AURORIX_UI_TEST_X360DB_BASE_URL"] = fixtureServer.BaseUri.ToString();
        startInfo.Environment["AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA"] = "1";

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
            Assert.NotNull(gameDataInput);
            Assert.NotNull(titleIdInput);
            gameDataInput!.Patterns.Value.Pattern.SetValue(gameData);
            titleIdInput!.Patterns.Value.Pattern.SetValue("12345678");

            SelectTab(window, "Advanced");
            SelectTab(window, "Metadata");

            // Single-game metadata preview. Choosing No must not write any database values.
            var singleButton = window.FindFirstDescendant(cf => cf.ByAutomationId("ApplyMetadataToSelectedGame"));
            Assert.NotNull(singleButton);
            singleButton!.Click();
            var singlePreview = WaitForElement(desktop,
                cf => cf.ByName("Confirm content.db update").And(cf.ByControlType(ControlType.Window)),
                TimeSpan.FromSeconds(20));
            Assert.NotNull(singlePreview);
            ResolveDialog(singlePreview!, "No");
            Assert.Equal("Old fixture title", ReadValue(databasePath, "TitleName"));
            Assert.Equal("Old fixture publisher", ReadValue(databasePath, "Publisher"));
            Assert.Empty(Directory.GetFiles(databaseFolder, "content.backup-*.db"));

            // Batch mode exposes individual field checkboxes. Keep only Title name selected.
            var batchButton = window.FindFirstDescendant(cf => cf.ByAutomationId("BatchApplyMetadata"));
            Assert.NotNull(batchButton);
            batchButton!.Click();

            var fieldDialog = WaitForElement(desktop,
                cf => cf.ByName("Choose metadata fields").And(cf.ByControlType(ControlType.Window)),
                TimeSpan.FromSeconds(20));
            Assert.NotNull(fieldDialog);

            foreach (string field in new[]
            {
                "Description", "Publisher", "Developer", "Release date", "Live rating", "Live raters"
            })
            {
                var checkbox = fieldDialog!.FindFirstDescendant(cf =>
                    cf.ByName(field).And(cf.ByControlType(ControlType.CheckBox)));
                Assert.NotNull(checkbox);
                checkbox!.Click();
            }

            var continueButton = fieldDialog!.FindFirstDescendant(cf =>
                cf.ByName("Continue").And(cf.ByControlType(ControlType.Button)));
            Assert.NotNull(continueButton);
            continueButton!.Click();

            var batchPreview = WaitForElement(desktop,
                cf => cf.ByName("Apply metadata to all games").And(cf.ByControlType(ControlType.Window)),
                TimeSpan.FromSeconds(20));
            Assert.NotNull(batchPreview);
            var previewTextBox = batchPreview!.FindFirstDescendant(cf =>
                cf.ByControlType(ControlType.Edit));
            Assert.NotNull(previewTextBox);
            string previewText = SafeValue(previewTextBox!);
            Assert.Contains("Fixture Xbox 360 Game", previewText, StringComparison.Ordinal);
            Assert.DoesNotContain("Fixture Publisher", previewText, StringComparison.Ordinal);

            var applyButton = batchPreview.FindFirstDescendant(cf =>
                cf.ByName("Apply to 1 game(s)").And(cf.ByControlType(ControlType.Button)));
            Assert.NotNull(applyButton);
            applyButton!.Click();

            var successDialog = WaitForElement(desktop,
                cf => cf.ByName("Metadata applied").And(cf.ByControlType(ControlType.Window)),
                TimeSpan.FromSeconds(20));
            Assert.NotNull(successDialog);
            ResolveDialog(successDialog!, "OK");

            Assert.True(WaitUntil(
                () => ReadValue(databasePath, "TitleName") == "Fixture Xbox 360 Game",
                TimeSpan.FromSeconds(15)),
                "The selected Title name field was not written to content.db.");
            Assert.Equal("Old fixture publisher", ReadValue(databasePath, "Publisher"));
            Assert.Equal("Old fixture description", ReadValue(databasePath, "Description"));
            Assert.Equal("Old fixture developer", ReadValue(databasePath, "Developer"));
            Assert.Equal("2000-01-01", ReadValue(databasePath, "ReleaseDate"));
            Assert.NotEmpty(Directory.GetFiles(databaseFolder, "content.backup-*.db"));
            Assert.Contains(fixtureServer.Requests, request =>
                request.Contains("/titles/12345678/info.json", StringComparison.OrdinalIgnoreCase));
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

    private static void SelectTab(
        FlaUI.Core.AutomationElements.AutomationElement window,
        string name)
    {
        var tab = window.FindFirstDescendant(cf =>
            cf.ByName(name).And(cf.ByControlType(ControlType.TabItem)));
        Assert.NotNull(tab);
        tab!.Click();
        Thread.Sleep(250);
    }

    private static void ResolveDialog(
        FlaUI.Core.AutomationElements.AutomationElement dialog,
        string buttonName)
    {
        var button = WaitForElement(dialog,
            cf => cf.ByName(buttonName).And(cf.ByControlType(ControlType.Button)),
            TimeSpan.FromSeconds(10));
        Assert.NotNull(button);
        button!.Click();
    }

    private static void CreateFixtureDatabase(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE ContentItems (
                TitleId INTEGER NOT NULL,
                TitleName TEXT,
                Description TEXT,
                Publisher TEXT,
                Developer TEXT,
                ReleaseDate TEXT,
                LiveRating REAL,
                LiveRaters INTEGER
            );
            INSERT INTO ContentItems
                (TitleId, TitleName, Description, Publisher, Developer, ReleaseDate, LiveRating, LiveRaters)
            VALUES
                (305419896, 'Old fixture title', 'Old fixture description',
                 'Old fixture publisher', 'Old fixture developer', '2000-01-01', 1.5, 10);
            """;
        command.ExecuteNonQuery();
    }

    private static string? ReadValue(string path, string column)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {column} FROM ContentItems WHERE TitleId = 305419896";
        object? value = command.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value);
    }

    private static string SafeName(FlaUI.Core.AutomationElements.AutomationElement element)
    {
        try { return element.Name; }
        catch { return string.Empty; }
    }

    private static string SafeValue(FlaUI.Core.AutomationElements.AutomationElement element)
    {
        try { return element.Patterns.Value.Pattern.Value; }
        catch { return string.Empty; }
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
            if (element is not null)
                return element;
            Thread.Sleep(100);
        }

        return null;
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            if (condition())
                return true;
            Thread.Sleep(100);
        }

        return condition();
    }
}
