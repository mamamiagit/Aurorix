using System.Text.Json;
using Aurorix;
using Xunit;

namespace Aurorix.Tests;

public sealed class AppSettingsTests
{
    [Fact]
    public void NewSettingsUseExactOriginalXbox360Green()
    {
        Assert.Equal("#92C83E", AppSettings.DefaultAccentColorHex);
        Assert.Equal("#92C83E", new AppSettings().ThemeAccentColor);
        Assert.Equal(System.Drawing.Color.FromArgb(146, 200, 62), AppSettings.ParseAccentColor(null));
    }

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
        Assert.Equal(AppSettings.DefaultAccentColorHex, root.GetProperty(nameof(AppSettings.ThemeAccentColor)).GetString());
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

    [Fact]
    public void LoadFromFile_MigratesLegacyAuroraAssetToolSettingsAndLeavesOriginalUntouched()
    {
        string root = Path.Combine(Path.GetTempPath(), $"aurorix-settings-{Guid.NewGuid():N}");
        string currentPath = Path.Combine(root, "Aurorix", "settings.json");
        string legacyPath = Path.Combine(root, "AuroraAssetTool", "settings.json");
        const string legacyJson =
            """{"DarkMode":true,"AutoResizeCoverArt":false,"UseCompression":false,"ThemeAccentColor":"#2D7DD2","RememberWindowState":false,"WindowWidth":1280,"WindowHeight":800,"BackupRetentionCount":7,"IgdbClientId":"old-id","IgdbClientSecret":"legacy-plaintext-secret","ProtectedIgdbClientSecret":"obsolete-protected-value"}""";
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        File.WriteAllText(legacyPath, legacyJson);

        try
        {
            AppSettings settings = AppSettings.LoadFromFile(currentPath, legacyPath, out string? warning);

            Assert.Null(warning);
            Assert.True(settings.DarkMode);
            Assert.False(settings.AutoResizeCoverArt);
            Assert.False(settings.UseCompression);
            Assert.Equal("#2D7DD2", settings.ThemeAccentColor);
            Assert.False(settings.RememberWindowState);
            Assert.Equal(1280, settings.WindowWidth);
            Assert.Equal(800, settings.WindowHeight);
            Assert.Equal(7, settings.BackupRetentionCount);
            Assert.True(File.Exists(currentPath));
            string sanitizedLegacyJson = File.ReadAllText(legacyPath);
            Assert.DoesNotContain("IgdbClientId", sanitizedLegacyJson, StringComparison.Ordinal);
            Assert.DoesNotContain("IgdbClientSecret", sanitizedLegacyJson, StringComparison.Ordinal);
            Assert.DoesNotContain("ProtectedIgdbClientSecret", sanitizedLegacyJson, StringComparison.Ordinal);
            Assert.DoesNotContain("legacy-plaintext-secret", sanitizedLegacyJson, StringComparison.Ordinal);
            Assert.Contains("DarkMode", sanitizedLegacyJson, StringComparison.Ordinal);

            string migratedJson = File.ReadAllText(currentPath);
            Assert.DoesNotContain("IgdbClientId", migratedJson, StringComparison.Ordinal);
            Assert.DoesNotContain("IgdbClientSecret", migratedJson, StringComparison.Ordinal);
            Assert.DoesNotContain("ProtectedIgdbClientSecret", migratedJson, StringComparison.Ordinal);
            Assert.DoesNotContain("legacy-plaintext-secret", migratedJson, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoadFromFile_LegacySettingsMigrationWriteFailurePreservesOriginalAndReportsWarning()
    {
        string root = Path.Combine(Path.GetTempPath(), $"aurorix-settings-{Guid.NewGuid():N}");
        string currentPath = Path.Combine(root, "Aurorix", "settings.json");
        string legacyPath = Path.Combine(root, "AuroraAssetTool", "settings.json");
        const string legacyJson = """{"DarkMode":true,"AutoResizeCoverArt":false,"UseCompression":false}""";
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        File.WriteAllText(legacyPath, legacyJson);

        try
        {
            int saveAttempts = 0;
            AppSettings settings = AppSettings.LoadFromFile(
                currentPath,
                legacyPath,
                out string? warning,
                (_, targetPath) =>
                {
                    saveAttempts++;
                    Assert.Equal(currentPath, targetPath);
                    return (Saved: false, Error: "simulated migration write failure");
                });

            Assert.Equal(1, saveAttempts);
            Assert.True(settings.DarkMode);
            Assert.False(settings.AutoResizeCoverArt);
            Assert.False(settings.UseCompression);
            Assert.NotNull(warning);
            Assert.Contains("could not migrate", warning, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("simulated migration write failure", warning, StringComparison.Ordinal);
            Assert.False(File.Exists(currentPath));
            Assert.Equal(legacyJson, File.ReadAllText(legacyPath));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoadFromFile_CurrentSettingsTakePrecedenceOverLegacySettings()
    {
        string root = Path.Combine(Path.GetTempPath(), $"aurorix-settings-{Guid.NewGuid():N}");
        string currentPath = Path.Combine(root, "Aurorix", "settings.json");
        string legacyPath = Path.Combine(root, "AuroraAssetTool", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(currentPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        File.WriteAllText(currentPath, """{"DarkMode":false,"AutoResizeCoverArt":true,"UseCompression":true}""");
        File.WriteAllText(legacyPath, """{"DarkMode":true,"AutoResizeCoverArt":false,"UseCompression":false}""");

        try
        {
            AppSettings settings = AppSettings.LoadFromFile(currentPath, legacyPath, out string? warning);

            Assert.Null(warning);
            Assert.False(settings.DarkMode);
            Assert.True(settings.AutoResizeCoverArt);
            Assert.True(settings.UseCompression);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }


    [Fact]
    public void LoadFromFile_LegacyCredentialScrubFailureKeepsMigratedSettingsAndReportsWarning()
    {
        string root = Path.Combine(Path.GetTempPath(), $"aurorix-settings-{Guid.NewGuid():N}");
        string currentPath = Path.Combine(root, "Aurorix", "settings.json");
        string legacyPath = Path.Combine(root, "AuroraAssetTool", "settings.json");
        const string legacyJson =
            """{"DarkMode":true,"AutoResizeCoverArt":false,"UseCompression":false,"IgdbClientId":"old-id","IgdbClientSecret":"legacy-secret"}""";
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        File.WriteAllText(legacyPath, legacyJson);

        try
        {
            int saveAttempts = 0;
            AppSettings settings = AppSettings.LoadFromFile(
                currentPath,
                legacyPath,
                out string? warning,
                (candidate, targetPath) =>
                {
                    saveAttempts++;
                    if (targetPath == currentPath)
                    {
                        bool saved = candidate.SaveToFile(targetPath, out string? error);
                        return (Saved: saved, Error: error);
                    }

                    return (Saved: false, Error: "simulated legacy cleanup failure");
                });

            Assert.Equal(2, saveAttempts);
            Assert.True(settings.DarkMode);
            Assert.False(settings.AutoResizeCoverArt);
            Assert.False(settings.UseCompression);
            Assert.True(File.Exists(currentPath));
            Assert.Equal(legacyJson, File.ReadAllText(legacyPath));
            Assert.NotNull(warning);
            Assert.Contains("could not remove obsolete IGDB credential fields", warning, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("simulated legacy cleanup failure", warning, StringComparison.Ordinal);
            Assert.DoesNotContain("IgdbClientSecret", File.ReadAllText(currentPath), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

}
