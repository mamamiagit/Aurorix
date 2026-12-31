using Aurorix;
using Xunit;

namespace Aurorix.Tests;

public sealed class SettingsManagementServiceTests
{
    [Fact]
    public void ExportAndImportSettings_RoundTripSupportedPreferences()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string path = Path.Combine(root, "settings.json");
        try
        {
            var original = new AppSettings
            {
                DarkMode = true,
                AutoResizeCoverArt = false,
                UseCompression = false,
                ThemeAccentColor = "#2D7DD2",
                RememberWindowState = false,
                WindowLeft = 120,
                WindowTop = 80,
                WindowWidth = 1200,
                WindowHeight = 850,
                LastSelectedTabIndex = 3,
                BackupRetentionCount = 17,
            };

            SettingsManagementService.ExportSettings(original, path);
            AppSettings imported = SettingsManagementService.ImportSettings(path);

            Assert.True(imported.DarkMode);
            Assert.False(imported.AutoResizeCoverArt);
            Assert.False(imported.UseCompression);
            Assert.Equal("#2D7DD2", imported.ThemeAccentColor);
            Assert.False(imported.RememberWindowState);
            Assert.Equal(120, imported.WindowLeft);
            Assert.Equal(80, imported.WindowTop);
            Assert.Equal(1200, imported.WindowWidth);
            Assert.Equal(850, imported.WindowHeight);
            Assert.Equal(3, imported.LastSelectedTabIndex);
            Assert.Equal(17, imported.BackupRetentionCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BackupRetention_KeepsNewestFilesAndRemovesOnlyMatchingDatabaseBackups()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string database = Path.Combine(root, "content.db");
        try
        {
            File.WriteAllText(database, "database-placeholder");
            string first = Path.Combine(root, "content.backup-20260101-000000-a.db");
            string second = Path.Combine(root, "content.backup-20260102-000000-b.db");
            string third = Path.Combine(root, "content.backup-20260103-000000-c.db");
            string unrelated = Path.Combine(root, "other.backup-20260104-000000-d.db");
            foreach (string path in new[] { first, second, third, unrelated })
                File.WriteAllText(path, "backup");
            File.SetLastWriteTimeUtc(first, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(second, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(third, new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc));

            int removed = SettingsManagementService.ApplyBackupRetention(database, 1);

            Assert.Equal(2, removed);
            Assert.False(File.Exists(first));
            Assert.False(File.Exists(second));
            Assert.True(File.Exists(third));
            Assert.True(File.Exists(unrelated));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
