using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AuroraAssetTool;

/// <summary>
/// User-facing preferences stored in the current user's AppData folder.
/// The IGDB client secret is protected with Windows DPAPI and is never serialized as plaintext.
/// </summary>
public sealed class AppSettings
{
    public bool DarkMode { get; set; }
    public bool AutoResizeCoverArt { get; set; } = true;
    public bool UseCompression { get; set; } = true;
    public string IgdbClientId { get; set; } = "";

    [JsonIgnore]
    public string IgdbClientSecret { get; set; } = "";

    public string? ProtectedIgdbClientSecret { get; set; }

    internal static bool IsUiTestMode { get; set; }

    private static string FilePath
    {
        get
        {
            // Only the explicit --ui-test startup mode may redirect settings to a fixture directory.
            string? testDirectory = IsUiTestMode
                ? Environment.GetEnvironmentVariable("AURORIX_UI_TEST_SETTINGS_DIRECTORY")
                : null;
            string root = string.IsNullOrWhiteSpace(testDirectory)
                ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
                : testDirectory;
            return Path.Combine(root, "AuroraAssetTool", "settings.json");
        }
    }

    public static AppSettings Load() => LoadFromFile(FilePath);

    internal static AppSettings LoadFromFile(string path)
    {
        try
        {
            string json = File.ReadAllText(path);
            AppSettings settings = Deserialize(json);

            // Immediately rewrite legacy plaintext secrets as DPAPI-protected values so they
            // are not left in the settings file until the user next changes a preference.
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty(nameof(IgdbClientSecret), out _))
                settings.SaveToFile(path);

            return settings;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save() => SaveToFile(FilePath);

    internal void SaveToFile(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string json = SerializeForStorage();
            string tempPath = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, path, overwrite: true);
            }
            finally
            {
                try { File.Delete(tempPath); } catch { /* best effort */ }
            }
        }
        catch
        {
            // best-effort - a failed save just means the preference doesn't stick this time
        }
    }

    internal static AppSettings Deserialize(string json)
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        if (root.TryGetProperty(nameof(ProtectedIgdbClientSecret), out JsonElement protectedValue)
            && protectedValue.ValueKind == JsonValueKind.String)
        {
            string? encrypted = protectedValue.GetString();
            if (!string.IsNullOrEmpty(encrypted))
            {
                try
                {
                    settings.IgdbClientSecret = UnprotectSecret(encrypted);
                }
                catch (CryptographicException)
                {
                    settings.IgdbClientSecret = "";
                }
                catch (FormatException)
                {
                    settings.IgdbClientSecret = "";
                }
            }
        }
        else if (root.TryGetProperty(nameof(IgdbClientSecret), out JsonElement legacyValue)
            && legacyValue.ValueKind == JsonValueKind.String)
        {
            // Legacy settings stored this value in plaintext. It is protected on the next save.
            settings.IgdbClientSecret = legacyValue.GetString() ?? "";
        }

        return settings;
    }

    internal string SerializeForStorage()
    {
        ProtectedIgdbClientSecret = string.IsNullOrEmpty(IgdbClientSecret)
            ? null
            : ProtectSecret(IgdbClientSecret);

        return JsonSerializer.Serialize(
            this,
            new JsonSerializerOptions { WriteIndented = true });
    }

    internal static string ProtectSecret(string secret)
    {
        byte[] clearBytes = Encoding.UTF8.GetBytes(secret);
        byte[] protectedBytes = ProtectedData.Protect(
            clearBytes,
            optionalEntropy: null,
            DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }

    internal static string UnprotectSecret(string protectedSecret)
    {
        byte[] protectedBytes = Convert.FromBase64String(protectedSecret);
        byte[] clearBytes = ProtectedData.Unprotect(
            protectedBytes,
            optionalEntropy: null,
            DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(clearBytes);
    }
}
