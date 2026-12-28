using System.Text.Json;
using AuroraAssetTool;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class AppSettingsTests
{
    [Fact]
    public void SaveAndLoad_PreservesPreferencesAndProtectedSecretInPathContainingSpaces()
    {
        string root = Path.Combine(Path.GetTempPath(), "Aurorix Settings Upgrade Test", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(root, "User Profile With Spaces", "settings.json");
        const string secret = "settings-round-trip-secret";
        try
        {
            var settings = new AppSettings
            {
                DarkMode = true,
                AutoResizeCoverArt = false,
                UseCompression = false,
                IgdbClientId = "fixture-client-id",
                IgdbClientSecret = secret,
            };

            settings.SaveToFile(path);

            Assert.True(File.Exists(path));
            string storedJson = File.ReadAllText(path);
            Assert.DoesNotContain(secret, storedJson);
            Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp"));

            AppSettings loaded = AppSettings.LoadFromFile(path);
            Assert.True(loaded.DarkMode);
            Assert.False(loaded.AutoResizeCoverArt);
            Assert.False(loaded.UseCompression);
            Assert.Equal("fixture-client-id", loaded.IgdbClientId);
            Assert.Equal(secret, loaded.IgdbClientSecret);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoadFromFile_MissingSettingsUsesFirstRunDefaults()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            "Aurorix First Run Settings",
            Guid.NewGuid().ToString("N"),
            "settings.json");

        AppSettings settings = AppSettings.LoadFromFile(path);

        Assert.False(settings.DarkMode);
        Assert.True(settings.AutoResizeCoverArt);
        Assert.True(settings.UseCompression);
        Assert.Equal("", settings.IgdbClientId);
        Assert.Equal("", settings.IgdbClientSecret);
    }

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
}
