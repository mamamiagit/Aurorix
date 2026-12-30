using System.Text.Json;
using AuroraAssetTool;
using Xunit;

namespace AuroraAssetTool.Tests;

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
    public void JsonSerialization_PreservesSupportedPreferencesOnly()
    {
        var settings = new AppSettings { DarkMode = true, AutoResizeCoverArt = false, UseCompression = false };
        string json = JsonSerializer.Serialize(settings);
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        Assert.True(root.GetProperty(nameof(AppSettings.DarkMode)).GetBoolean());
        Assert.False(root.GetProperty(nameof(AppSettings.AutoResizeCoverArt)).GetBoolean());
        Assert.False(root.GetProperty(nameof(AppSettings.UseCompression)).GetBoolean());
        Assert.Equal(3, root.EnumerateObject().Count());
    }
}
