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
        string directory = Path.Combine(root, "AuroraAssetTool");
        string path = Path.Combine(directory, "settings.json");
        string? previousDirectory = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_SETTINGS_DIRECTORY");
        bool previousMode = AppSettings.IsUiTestMode;
        const string secret = "legacy-secret-that-must-not-remain-plaintext";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path,
                """{"IgdbClientId":"client-id","IgdbClientSecret":"legacy-secret-that-must-not-remain-plaintext","DarkMode":true}""");
            Environment.SetEnvironmentVariable("AURORIX_UI_TEST_SETTINGS_DIRECTORY", root);
            AppSettings.IsUiTestMode = true;

            AppSettings settings = AppSettings.Load();
            string savedJson = File.ReadAllText(path);

            Assert.Equal(secret, settings.IgdbClientSecret);
            Assert.DoesNotContain(secret, savedJson);
            using var document = JsonDocument.Parse(savedJson);
            Assert.Equal(secret, AppSettings.UnprotectSecret(
                document.RootElement.GetProperty(nameof(AppSettings.ProtectedIgdbClientSecret)).GetString()!));
        }
        finally
        {
            AppSettings.IsUiTestMode = previousMode;
            Environment.SetEnvironmentVariable("AURORIX_UI_TEST_SETTINGS_DIRECTORY", previousDirectory);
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
