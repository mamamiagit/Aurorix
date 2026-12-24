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
