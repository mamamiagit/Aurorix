using System.Diagnostics;
using System.Runtime.ExceptionServices;
using FlaUI.Core;
using Application = FlaUI.Core.Application;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Microsoft.Data.Sqlite;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Aurorix.UiTests;

public sealed class DatabaseWorkflowTests
{
    [Fact]
    public void Database_tab_edits_fixture_and_persists_change()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunDatabaseWorkflow(); }
            catch (Exception ex) { failure = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "Database UI workflow did not finish within two minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunDatabaseWorkflow()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Aurorix executable was not found: {executable}");

        string root = Path.Combine(Path.GetTempPath(), "AurorixDatabaseUiTest", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string gameData = Path.Combine(root, "Data", "GameData");
        string gameFolder = Path.Combine(gameData, "12345678_ABCDEF12");
        string databaseFolder = Path.Combine(root, "Data", "Databases");
        string databasePath = Path.Combine(databaseFolder, "content.db");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(gameFolder);
        Directory.CreateDirectory(databaseFolder);
        CreateFixtureDatabase(databasePath);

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

            var gameDataInput = window!.FindFirstDescendant(cf => cf.ByAutomationId("GameDataPath"));
            var titleIdInput = window.FindFirstDescendant(cf => cf.ByAutomationId("TitleId"));
            Assert.NotNull(gameDataInput);
            Assert.NotNull(titleIdInput);
            gameDataInput!.Patterns.Value.Pattern.SetValue(gameData);
            titleIdInput!.Patterns.Value.Pattern.SetValue("12345678");

            var advancedTab = window.FindFirstDescendant(cf =>
                cf.ByName("Advanced").And(cf.ByControlType(ControlType.TabItem)));
            Assert.NotNull(advancedTab);
            advancedTab!.Click();

            var databaseTab = window.FindFirstDescendant(cf =>
                cf.ByName("Database").And(cf.ByControlType(ControlType.TabItem)));
            Assert.NotNull(databaseTab);
            databaseTab!.Click();

            var loadButton = WaitForElement(window,
                cf => cf.ByAutomationId("LoadContentDatabase"),
                TimeSpan.FromSeconds(10));
            if (loadButton is null)
            {
                string visibleControls = string.Join(" | ", window.FindAllDescendants()
                    .Take(180)
                    .Select(element => $"{SafeControlType(element)} id='{SafeAutomationId(element)}' name='{SafeName(element)}'"));
                throw new InvalidOperationException(
                    $"LoadContentDatabase was not available after selecting the Database tab. Visible controls: {visibleControls}");
            }
            loadButton.Patterns.Invoke.Pattern.Invoke();

            var grid = WaitForElement(window, cf => cf.ByAutomationId("DatabaseGrid"), TimeSpan.FromSeconds(15));
            Assert.NotNull(grid);

            // WinForms DataGridView exposes cell accessibility names by column and row,
            // not by the cell's current value. Target the TitleName cell in the first data row.
            var titleCell = WaitForElementByNamePrefix(grid!, "TitleName Row ", TimeSpan.FromSeconds(15));
            if (titleCell is null)
            {
                string visibleTree = string.Join(" | ", grid!.FindAllDescendants()
                    .Select(e => SafeName(e))
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Take(100));
                throw new InvalidOperationException("Could not locate the first-row TitleName cell in the database grid. Accessible names: " + visibleTree);
            }

            titleCell.Click();
            Keyboard.Type("Edited fixture title");
            Keyboard.Press(VirtualKeyShort.ENTER);

            var saveButton = window.FindFirstDescendant(cf => cf.ByAutomationId("SaveDatabaseChanges"));
            Assert.NotNull(saveButton);
            saveButton!.Patterns.Invoke.Pattern.Invoke();

            WaitUntil(() => ReadTitle(databasePath) == "Edited fixture title", TimeSpan.FromSeconds(15));
            Assert.Equal("Edited fixture title", ReadTitle(databasePath));
            Assert.True(Directory.GetFiles(databaseFolder, "content.backup-*.db").Length > 0,
                "Saving through the UI should create a database backup.");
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

    private static string SafeName(FlaUI.Core.AutomationElements.AutomationElement element)
    {
        try { return element.Name; }
        catch (Exception ex) { return $"<name unavailable: {ex.GetType().Name}>"; }
    }

    private static string SafeAutomationId(FlaUI.Core.AutomationElements.AutomationElement element)
    {
        try { return element.AutomationId; }
        catch { return "<unavailable>"; }
    }

    private static string SafeControlType(FlaUI.Core.AutomationElements.AutomationElement element)
    {
        try { return element.ControlType.ToString(); }
        catch { return "<unavailable>"; }
    }

    private static void CreateFixtureDatabase(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE Games (
                Id INTEGER PRIMARY KEY,
                TitleName TEXT,
                Publisher TEXT
            );
            INSERT INTO Games (TitleName, Publisher)
            VALUES ('Old fixture title', 'Fixture publisher');
            """;
        command.ExecuteNonQuery();
    }

    private static string? ReadTitle(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT TitleName FROM Games WHERE Id = 1";
        return command.ExecuteScalar() as string;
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
            if (element is not null) return element;
            Thread.Sleep(200);
        }
        return null;
    }

    private static FlaUI.Core.AutomationElements.AutomationElement? WaitForElementByNamePrefix(
        FlaUI.Core.AutomationElements.AutomationElement parent,
        string namePrefix,
        TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            string match = namePrefix.Trim();
            var element = parent.FindAllDescendants()
                .FirstOrDefault(candidate => SafeName(candidate).Contains(match, StringComparison.Ordinal));
            if (element is not null) return element;
            Thread.Sleep(200);
        }
        return null;
    }

    private static void WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            if (condition()) return;
            Thread.Sleep(200);
        }
        Assert.True(condition(), "Timed out waiting for the fixture database to reflect the UI edit.");
    }
}
