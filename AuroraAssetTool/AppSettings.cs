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

    public static AppSettings Load() => Load(out _);

    public static AppSettings Load(out string? warning) => LoadFromFile(FilePath, out warning);

    internal static AppSettings LoadFromFile(string path) => LoadFromFile(path, out _);

    internal static AppSettings LoadFromFile(string path, out string? warning)
    {
        warning = null;
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (FileNotFoundException)
        {
            // A missing settings file is the normal first-run state.
            return new AppSettings();
        }
        catch (DirectoryNotFoundException)
        {
            // A missing settings directory is also normal on first launch.
            return new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            warning = $"Aurorix could not read its settings file. Default preferences are active for this session. Check the file and folder permissions. Details: {ex.Message}";
            return new AppSettings();
        }

        try
        {
            AppSettings settings = Deserialize(json);

            // Immediately rewrite legacy plaintext secrets as DPAPI-protected values so they
            // are not left in the settings file until the user next changes a preference.
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty(nameof(IgdbClientSecret), out _)
                && !settings.SaveToFile(path, out string? migrationError))
            {
                warning = $"Aurorix loaded your settings but could not migrate the legacy IGDB credential to protected storage. Check the settings folder permissions. Details: {migrationError}";
            }

            return settings;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
        {
            warning = $"Aurorix found a damaged or unsupported settings file and loaded default preferences for this session. Repair or remove the settings file to resolve this. Details: {ex.Message}";
            return new AppSettings();
        }
    }

    public bool Save(out string? error) => SaveToFile(FilePath, out error);

    internal bool SaveToFile(string path, out string? error)
    {
        error = null;
        string? tempPath = null;
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(directory))
                throw new ArgumentException("A settings directory is required.", nameof(path));

            Directory.CreateDirectory(directory);
            string json = SerializeForStorage();
            tempPath = path + $".{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException or ArgumentException or NotSupportedException
            or CryptographicException)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (tempPath is not null)
            {
                try { File.Delete(tempPath); }
                catch (IOException) { /* best-effort cleanup; preserve the original save result */ }
                catch (UnauthorizedAccessException) { /* best-effort cleanup; preserve the original save result */ }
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
