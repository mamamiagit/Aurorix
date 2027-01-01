using System.Text.Json;
using System.Drawing;
using System.Security;

namespace Aurorix;

/// <summary>
/// User-facing preferences stored in the current user's AppData folder.
/// </summary>
public sealed class AppSettings
{
    public const string DefaultAccentColorHex = "#92C83E";

    public bool DarkMode { get; set; }
    public bool AutoResizeCoverArt { get; set; } = true;
    public bool UseCompression { get; set; } = true;
    public string ThemeAccentColor { get; set; } = DefaultAccentColorHex;
    public bool RememberWindowState { get; set; } = true;
    public int WindowLeft { get; set; } = -1;
    public int WindowTop { get; set; } = -1;
    public int WindowWidth { get; set; } = 920;
    public int WindowHeight { get; set; } = 700;
    public int LastSelectedTabIndex { get; set; }
    public int BackupRetentionCount { get; set; } = 10;

    public static Color ParseAccentColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return ColorTranslator.FromHtml(DefaultAccentColorHex);
        try
        {
            Color parsed = ColorTranslator.FromHtml(value);
            return parsed.IsEmpty || parsed.A == 0 ? ColorTranslator.FromHtml(DefaultAccentColorHex) : parsed;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            return ColorTranslator.FromHtml(DefaultAccentColorHex);
        }
    }
    internal static bool IsUiTestMode { get; set; }

    private static string SettingsRoot
    {
        get
        {
            // Only the explicit --ui-test startup mode may redirect settings to a fixture directory.
            string? testDirectory = IsUiTestMode
                ? Environment.GetEnvironmentVariable("AURORIX_UI_TEST_SETTINGS_DIRECTORY")
                : null;
            return string.IsNullOrWhiteSpace(testDirectory)
                ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
                : testDirectory;
        }
    }

    internal static string LocalApplicationDataRoot
    {
        get
        {
            string? testDirectory = IsUiTestMode
                ? Environment.GetEnvironmentVariable("AURORIX_UI_TEST_LOCAL_APP_DATA_DIRECTORY")
                : null;
            return string.IsNullOrWhiteSpace(testDirectory)
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : testDirectory;
        }
    }

    private static string FilePath => Path.Combine(SettingsRoot, "Aurorix", "settings.json");
    private static string LegacyFilePath => Path.Combine(SettingsRoot, "AuroraAssetTool", "settings.json");

    public static AppSettings Load() => Load(out _);

    public static AppSettings Load(out string? warning) =>
        LoadFromFile(FilePath, LegacyFilePath, out warning);

    internal static AppSettings LoadFromFile(string path, string legacyPath, out string? warning) =>
        LoadFromFile(path, legacyPath, out warning, static (settings, targetPath) =>
        {
            bool saved = settings.SaveToFile(targetPath, out string? error);
            return (Saved: saved, Error: error);
        });

    internal static AppSettings LoadFromFile(
        string path,
        string legacyPath,
        out string? warning,
        Func<AppSettings, string, (bool Saved, string? Error)> saveSettings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(legacyPath);
        ArgumentNullException.ThrowIfNull(saveSettings);

        if (File.Exists(path) || !File.Exists(legacyPath))
            return LoadFromFile(path, out warning, saveSettings);

        warning = null;
        string legacyJson;
        try
        {
            legacyJson = File.ReadAllText(legacyPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            warning = $"Aurorix could not read previous AuroraAssetTool settings. Default preferences are active for this session. Details: {ex.Message}";
            return new AppSettings();
        }

        AppSettings legacySettings;
        try
        {
            legacySettings = Deserialize(legacyJson);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
        {
            warning = $"Aurorix found damaged or unsupported settings from the previous AuroraAssetTool application. Default preferences are active for this session. Details: {ex.Message}";
            return new AppSettings();
        }

        (bool saved, string? error) = saveSettings(legacySettings, path);
        if (!saved)
        {
            warning = $"Aurorix loaded previous AuroraAssetTool preferences but could not migrate them to the new settings folder. The original settings file was left untouched. Details: {error}";
            return legacySettings;
        }

        using var legacyDocument = JsonDocument.Parse(legacyJson);
        JsonElement legacyRoot = legacyDocument.RootElement;
        bool hasObsoleteCredentials =
            legacyRoot.TryGetProperty("IgdbClientId", out _) ||
            legacyRoot.TryGetProperty("IgdbClientSecret", out _) ||
            legacyRoot.TryGetProperty("ProtectedIgdbClientSecret", out _);
        if (hasObsoleteCredentials)
        {
            (bool scrubbed, string? scrubError) = saveSettings(legacySettings, legacyPath);
            if (!scrubbed)
            {
                warning = $"Aurorix migrated your preferences but could not remove obsolete IGDB credential fields from the previous settings file. Review or remove that legacy file. Details: {scrubError}";
            }
        }

        return legacySettings;
    }

    internal static AppSettings LoadFromFile(string path) => LoadFromFile(path, out _);

    internal static AppSettings LoadFromFile(string path, out string? warning) =>
        LoadFromFile(path, out warning, static (settings, targetPath) =>
        {
            bool saved = settings.SaveToFile(targetPath, out string? error);
            return (Saved: saved, Error: error);
        });

    internal static AppSettings LoadFromFile(
        string path,
        out string? warning,
        Func<AppSettings, string, (bool Saved, string? Error)> saveSettings)
    {
        ArgumentNullException.ThrowIfNull(saveSettings);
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            warning = $"Aurorix could not read its settings file. Default preferences are active for this session. Check the file and folder permissions. Details: {ex.Message}";
            return new AppSettings();
        }

        try
        {
            AppSettings settings = Deserialize(json);

            // Remove obsolete IGDB credentials from older settings files. If migration cannot
            // rewrite the file, keep the supported preferences active and report the failure.
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("IgdbClientId", out _)
                || document.RootElement.TryGetProperty("IgdbClientSecret", out _)
                || document.RootElement.TryGetProperty("ProtectedIgdbClientSecret", out _))
            {
                (bool saved, string? migrationError) = saveSettings(settings, path);
                if (!saved)
                {
                    warning = $"Aurorix loaded your settings but could not remove obsolete credential fields from the settings file. Check the settings folder permissions. Details: {migrationError}";
                }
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
            or SecurityException or ArgumentException or NotSupportedException)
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
                catch (SecurityException) { /* best-effort cleanup; preserve the original save result */ }
            }
        }
    }

    internal string SerializeForStorage() => JsonSerializer.Serialize(
        this,
        new JsonSerializerOptions { WriteIndented = true });

    internal static AppSettings Deserialize(string json)
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        settings.WindowWidth = Math.Clamp(settings.WindowWidth, 820, 10000);
        settings.WindowHeight = Math.Clamp(settings.WindowHeight, 580, 10000);
        settings.BackupRetentionCount = Math.Clamp(settings.BackupRetentionCount, 1, 100);
        settings.LastSelectedTabIndex = Math.Max(0, settings.LastSelectedTabIndex);
        return settings;
    }


}
