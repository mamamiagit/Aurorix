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

namespace Aurorix.UiTests;

public sealed class DatabaseNavigationWorkflowTests
{
    [Fact]
    public void Unsaved_database_navigation_supports_cancel_discard_and_save()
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
            "Database navigation UI workflow did not finish within three minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunWorkflow()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Aurorix executable was not found: {executable}");

        string root = Path.Combine(Path.GetTempPath(), "AurorixDatabaseNavigationUiTest", Guid.NewGuid().ToString("N"));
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
            var desktop = automation.GetDesktop();
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);

            var gameDataInput = window!.FindFirstDescendant(cf => cf.ByAutomationId("GameDataPath"));
            Assert.NotNull(gameDataInput);
            gameDataInput!.Patterns.Value.Pattern.SetValue(gameData);

            SelectTab(window, "Advanced");
            SelectTab(window, "Database");
            LoadDatabaseIfNeeded(window);

            // Cancel must keep the user on the database tab and leave the database untouched.
            EditTitleCell(window, "Cancel this navigation");
            SelectTab(window, "Metadata");
            ResolveUnsavedDialog(desktop, "Cancel");
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByAutomationId("DatabaseGrid")));
            Assert.Equal("Old fixture title", ReadTitle(databasePath));

            // No discards the pending edit and permits navigation without writing it.
            EditTitleCell(window, "Discard this navigation");
            SelectTab(window, "Metadata");
            ResolveUnsavedDialog(desktop, "No");
            Assert.True(WaitUntil(
                () => IsTabSelected(window, "Metadata"),
                TimeSpan.FromSeconds(10)),
                "The Metadata tab did not open after choosing No.");
            Assert.Equal("Old fixture title", ReadTitle(databasePath));

            // Yes saves the pending edit before allowing navigation away from the table.
            SelectTab(window, "Database");
            LoadDatabaseIfNeeded(window);
            EditTitleCell(window, "Saved by navigation");
            SelectTab(window, "Metadata");
            ResolveUnsavedDialog(desktop, "Yes");
            Assert.True(WaitUntil(
                () => IsTabSelected(window, "Metadata") && ReadTitle(databasePath) == "Saved by navigation",
                TimeSpan.FromSeconds(15)),
                "Choosing Yes did not save the pending database edit before navigation.");
            string[] backups = Directory.GetFiles(databaseFolder, "content.backup-*.db");
            Assert.NotEmpty(backups);

            // Restore the backup produced by the published executable to a separate
            // disposable database and verify that it contains the exact pre-save value.
            string backupPath = backups.OrderByDescending(File.GetLastWriteTimeUtc).First();
            string restoredPath = Path.Combine(databaseFolder, "content-restored.db");
            File.Copy(backupPath, restoredPath);
            Assert.Equal("Old fixture title", ReadTitle(restoredPath));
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

    private static bool IsTabSelected(
        FlaUI.Core.AutomationElements.AutomationElement window,
        string name)
    {
        var tab = window.FindFirstDescendant(cf =>
            cf.ByName(name).And(cf.ByControlType(ControlType.TabItem)));
        if (tab is null)
            return false;

        try { return tab.Patterns.SelectionItem.Pattern.IsSelected; }
        catch { return false; }
    }

    private static void LoadDatabaseIfNeeded(
        FlaUI.Core.AutomationElements.AutomationElement window)
    {
        var grid = window.FindFirstDescendant(cf => cf.ByAutomationId("DatabaseGrid"));
        bool hasLoadedRows = grid is not null && grid.FindAllDescendants()
            .Any(element => SafeName(element).StartsWith("TitleName Row ", StringComparison.Ordinal));
        if (hasLoadedRows)
            return;

        var loadButton = window.FindFirstDescendant(cf => cf.ByAutomationId("LoadContentDatabase"));
        Assert.NotNull(loadButton);
        loadButton!.Click();
        Assert.True(WaitUntil(() =>
        {
            var loadedGrid = window.FindFirstDescendant(cf => cf.ByAutomationId("DatabaseGrid"));
            return loadedGrid is not null && loadedGrid.FindAllDescendants()
                .Any(element => SafeName(element).StartsWith("TitleName Row ", StringComparison.Ordinal));
        }, TimeSpan.FromSeconds(15)), "The fixture content.db did not load.");
    }

    private static void EditTitleCell(
        FlaUI.Core.AutomationElements.AutomationElement window,
        string value)
    {
        var grid = window.FindFirstDescendant(cf => cf.ByAutomationId("DatabaseGrid"));
        Assert.NotNull(grid);
        var cell = WaitForElement(grid!, cf =>
            cf.ByName("TitleName Row 0").And(cf.ByControlType(ControlType.Custom)),
            TimeSpan.FromSeconds(5));

        cell ??= grid!.FindAllDescendants()
            .FirstOrDefault(element => SafeName(element).Contains("TitleName Row ", StringComparison.Ordinal));
        Assert.NotNull(cell);
        cell!.Click();
        Keyboard.Type(value);
        Keyboard.Press(VirtualKeyShort.ENTER);
    }

    private static void ResolveUnsavedDialog(
        FlaUI.Core.AutomationElements.AutomationElement desktop,
        string buttonName)
    {
        var dialog = WaitForElement(desktop,
            cf => cf.ByName("Unsaved database edits").And(cf.ByControlType(ControlType.Window)),
            TimeSpan.FromSeconds(10));
        Assert.NotNull(dialog);
        var button = WaitForElement(dialog!,
            cf => cf.ByName(buttonName).And(cf.ByControlType(ControlType.Button)),
            TimeSpan.FromSeconds(5));
        Assert.NotNull(button);
        button!.Click();
        Assert.True(WaitUntil(
            () => desktop.FindFirstDescendant(cf =>
                cf.ByName("Unsaved database edits").And(cf.ByControlType(ControlType.Window))) is null,
            TimeSpan.FromSeconds(10)),
            "The unsaved database edits dialog did not close.");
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

    private static string SafeName(FlaUI.Core.AutomationElements.AutomationElement element)
    {
        try { return element.Name; }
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
