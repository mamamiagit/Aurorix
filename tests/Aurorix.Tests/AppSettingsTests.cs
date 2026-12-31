using System.Text.Json;
using Aurorix;
using Xunit;

namespace Aurorix.Tests;

public sealed class AppSettingsTests
{
    [Fact]
    public void Load_RemovesObsoleteIgdbCredentialsAndPreservesPreferences()
    {
        string root = Path.Combine(Path.GetTempPath(), "aurorix-settings-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(root, "settings.json");
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(path,
                """{"DarkMode":true,"AutoResizeCoverArt":false,"UseCompression":true,"IgdbClientId":"old-id","IgdbClientSecret":"legacy-plaintext-secret","ProtectedIgdbClientSecret":"obsolete-protected-value"}""");

            AppSettings settings = AppSettings.LoadFromFile(path);
            string savedJson = File.ReadAllText(path);
            using var document = JsonDocument.Parse(savedJson);
            JsonElement saved = document.RootElement;

            Assert.True(settings.DarkMode);
            Assert.False(settings.AutoResizeCoverArt);
            Assert.True(settings.UseCompression);
            Assert.False(saved.TryGetProperty("IgdbClientId", out _));
            Assert.False(saved.TryGetProperty("IgdbClientSecret", out _));
            Assert.False(saved.TryGetProperty("ProtectedIgdbClientSecret", out _));
            Assert.DoesNotContain("legacy-plaintext-secret", savedJson, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoadFromFile_MigrationWriteFailurePreservesPreferencesAndReportsWarning()
    {
        string root = Path.Combine(Path.GetTempPath(), $"aurorix-settings-{Guid.NewGuid():N}");
        string path = Path.Combine(root, "settings.json");
        const string legacyJson =
            """{"DarkMode":true,"AutoResizeCoverArt":false,"UseCompression":true,"IgdbClientId":"old-id","IgdbClientSecret":"legacy-secret"}""";
        Directory.CreateDirectory(root);
        File.WriteAllText(path, legacyJson);

        try
        {
            int saveAttempts = 0;
            AppSettings settings = AppSettings.LoadFromFile(
                path,
                out string? warning,
                (_, _) =>
                {
                    saveAttempts++;
                    return (Saved: false, Error: "simulated write failure");
                });

            Assert.Equal(1, saveAttempts);
            Assert.True(settings.DarkMode);
            Assert.False(settings.AutoResizeCoverArt);
            Assert.True(settings.UseCompression);
            Assert.NotNull(warning);
            Assert.Contains("could not remove obsolete credential fields", warning, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("simulated write failure", warning, StringComparison.Ordinal);
            Assert.Equal(legacyJson, File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void JsonSerialization_PreservesSupportedPreferencesOnly()
    {
        var settings = new AppSettings { DarkMode = true, AutoResizeCoverArt = false, UseCompression = false };
        string json = JsonSerializer.Serialize(settings);
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        Assert.True(root.GetProperty(nameof(AppSettings.DarkMode)).GetBoolean());
        Assert.False(root.GetProperty(nameof(AppSettings.AutoResizeCoverArt)).GetBoolean());
        Assert.False(root.GetProperty(nameof(AppSettings.UseCompression)).GetBoolean());
        Assert.Equal(11, root.EnumerateObject().Count());
        Assert.Equal("#107C10", root.GetProperty(nameof(AppSettings.ThemeAccentColor)).GetString());
    }

    [Fact]
    public void Deserialize_ClampsWindowAndBackupPreferencesToSafeRanges()
    {
        AppSettings settings = AppSettings.Deserialize(
            """{"WindowWidth":100,"WindowHeight":100,"BackupRetentionCount":1000,"LastSelectedTabIndex":-5}""");

        Assert.Equal(820, settings.WindowWidth);
        Assert.Equal(580, settings.WindowHeight);
        Assert.Equal(100, settings.BackupRetentionCount);
        Assert.Equal(0, settings.LastSelectedTabIndex);
    }

    [Fact]
    public void LoadFromFile_MissingSettingsFileIsNormalFirstRunWithoutWarning()
    {
        string root = Path.Combine(Path.GetTempPath(), $"aurorix-settings-{Guid.NewGuid():N}");
        string path = Path.Combine(root, "settings.json");

        AppSettings settings = AppSettings.LoadFromFile(path, out string? warning);

        Assert.Null(warning);
        Assert.True(settings.AutoResizeCoverArt);
        Assert.True(settings.UseCompression);
    }

    [Fact]
    public void LoadFromFile_MalformedExistingFileReturnsDefaultsAndWarning()
    {
        string root = Path.Combine(Path.GetTempPath(), $"aurorix-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "settings.json");
        File.WriteAllText(path, "{ this is not valid json");

        try
        {
            AppSettings settings = AppSettings.LoadFromFile(path, out string? warning);

            Assert.NotNull(warning);
            Assert.Contains("damaged", warning, StringComparison.OrdinalIgnoreCase);
            Assert.True(settings.AutoResizeCoverArt);
            Assert.True(settings.UseCompression);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoadFromFile_UnreadableExistingPathReturnsDefaultsAndWarning()
    {
        string root = Path.Combine(Path.GetTempPath(), $"aurorix-settings-{Guid.NewGuid():N}");
        string path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(path);

        try
        {
            AppSettings settings = AppSettings.LoadFromFile(path, out string? warning);

            Assert.NotNull(warning);
            Assert.Contains("could not read", warning, StringComparison.OrdinalIgnoreCase);
            Assert.True(settings.AutoResizeCoverArt);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SaveToFile_WriteFailureReturnsFalseAndCleansTemporaryFile()
    {
        string root = Path.Combine(Path.GetTempPath(), $"aurorix-settings-{Guid.NewGuid():N}");
        string path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(path);

        try
        {
            var settings = new AppSettings { DarkMode = true };

            bool saved = settings.SaveToFile(path, out string? error);

            Assert.False(saved);
            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.Empty(Directory.GetFiles(root));
            Assert.True(Directory.Exists(path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SaveToFile_SuccessReturnsTrueAndPersistsCurrentPreferences()
    {
        string root = Path.Combine(Path.GetTempPath(), $"aurorix-settings-{Guid.NewGuid():N}");
        string path = Path.Combine(root, "settings.json");

        try
        {
            var settings = new AppSettings { DarkMode = true, AutoResizeCoverArt = false, ThemeAccentColor = "#2D7DD2" };

            Assert.True(settings.SaveToFile(path, out string? error), error);

            AppSettings loaded = AppSettings.LoadFromFile(path, out string? warning);
            Assert.Null(warning);
            Assert.True(loaded.DarkMode);
            Assert.False(loaded.AutoResizeCoverArt);
            Assert.Equal("#2D7DD2", loaded.ThemeAccentColor);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
