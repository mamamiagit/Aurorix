using System.Text.Json;
using AuroraAssetTool;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class AppSettingsTests
{
    [Fact]
    public void ProtectedSecret_RoundTripsForCurrentUser()
    {
        const string secret = "test-igdb-client-secret";

        string protectedValue = AppSettings.ProtectSecret(secret);

        Assert.NotEqual(secret, protectedValue);
        Assert.Equal(secret, AppSettings.UnprotectSecret(protectedValue));
    }

    [Fact]
    public void Deserialize_LegacyPlaintextSecretCanBeMigratedOnNextSave()
    {
        const string secret = "legacy-client-secret";
        var settings = AppSettings.Deserialize(
            """{"IgdbClientId":"client-id","IgdbClientSecret":"legacy-client-secret","DarkMode":true}""");

        Assert.Equal(secret, settings.IgdbClientSecret);

        string json = settings.SerializeForStorage();
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        Assert.False(root.TryGetProperty(nameof(AppSettings.IgdbClientSecret), out _));
        Assert.DoesNotContain(secret, json);
        Assert.Equal(secret, AppSettings.UnprotectSecret(
            root.GetProperty(nameof(AppSettings.ProtectedIgdbClientSecret)).GetString()!));
        Assert.True(root.GetProperty(nameof(AppSettings.DarkMode)).GetBoolean());
    }

    [Fact]
    public void Load_ImmediatelyMigratesLegacyPlaintextSecret()
    {
        string root = Path.Combine(Path.GetTempPath(), $"aurorix-settings-{Guid.NewGuid():N}");
        string path = Path.Combine(root, "settings.json");
        const string secret = "legacy-secret-that-must-not-remain-plaintext";
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(path,
                """{"IgdbClientId":"client-id","IgdbClientSecret":"legacy-secret-that-must-not-remain-plaintext","DarkMode":true}""");

            AppSettings settings = AppSettings.LoadFromFile(path);
            string savedJson = File.ReadAllText(path);

            Assert.Equal(secret, settings.IgdbClientSecret);
            Assert.DoesNotContain(secret, savedJson);
            using var document = JsonDocument.Parse(savedJson);
            Assert.Equal(secret, AppSettings.UnprotectSecret(
                document.RootElement.GetProperty(nameof(AppSettings.ProtectedIgdbClientSecret)).GetString()!));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"ProtectedIgdbClientSecret":"not-base64"}""")]
    [InlineData("""{"ProtectedIgdbClientSecret":"AQIDBA=="}""")]
    [InlineData("""{"ProtectedIgdbClientSecret":null}""")]
    [InlineData("""{}""")]
    public void Deserialize_MissingOrCorruptProtectedSecretDoesNotThrow(string json)
    {
        var settings = AppSettings.Deserialize(json);

        Assert.Equal("", settings.IgdbClientSecret);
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
            var settings = new AppSettings { DarkMode = true, AutoResizeCoverArt = false };

            Assert.True(settings.SaveToFile(path, out string? error), error);

            AppSettings loaded = AppSettings.LoadFromFile(path, out string? warning);
            Assert.Null(warning);
            Assert.True(loaded.DarkMode);
            Assert.False(loaded.AutoResizeCoverArt);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

}
