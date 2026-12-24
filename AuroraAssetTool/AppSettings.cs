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

    private static string FilePath
    {
        get
        {
            // Windows UI automation uses a private settings directory so credential tests never
            // read or modify the runner's real per-user preferences.
            string? testDirectory = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_SETTINGS_DIRECTORY");
            string root = string.IsNullOrWhiteSpace(testDirectory)
                ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
                : testDirectory;
            return Path.Combine(root, "AuroraAssetTool", "settings.json");
        }
    }

    public static AppSettings Load()
    {
        try
        {
            return Deserialize(File.ReadAllText(FilePath));
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        string path = FilePath;
        string? diagnosticPath = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_DIAGNOSTIC_PATH");
        try
        {
            if (!string.IsNullOrWhiteSpace(diagnosticPath))
                File.AppendAllText(diagnosticPath, $"Settings save started: {path}{Environment.NewLine}");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string json = SerializeForStorage();
            string tempPath = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, path, overwrite: true);
                if (!string.IsNullOrWhiteSpace(diagnosticPath))
                    File.AppendAllText(diagnosticPath, $"Settings save succeeded: {path}{Environment.NewLine}");
            }
            finally
            {
                try { File.Delete(tempPath); } catch { /* best effort */ }
            }
        }
        catch (Exception ex)
        {
            // Keep the normal best-effort behavior. UI tests can opt into diagnostics so a
            // failed credential save is distinguishable from a test looking in the wrong folder.
            string? diagnosticPath = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_DIAGNOSTIC_PATH");
            if (!string.IsNullOrWhiteSpace(diagnosticPath))
            {
                try { File.AppendAllText(diagnosticPath, $"Settings save path: {path}{Environment.NewLine}Settings save error: {ex}{Environment.NewLine}"); }
                catch { /* diagnostics must never change normal save behavior */ }
            }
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
