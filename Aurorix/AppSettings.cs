using System.Text.Json;
using System.Drawing;
using System.Security;

namespace Aurorix;

/// <summary>
/// User-facing preferences stored in the current user's AppData folder.
/// </summary>
public sealed class AppSettings
{
    public bool DarkMode { get; set; }
    public bool AutoResizeCoverArt { get; set; } = true;
    public bool UseCompression { get; set; } = true;
    public string ThemeAccentColor { get; set; } = "#107C10";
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
            return Color.FromArgb(16, 124, 16);
        try
        {
            Color parsed = ColorTranslator.FromHtml(value);
            return parsed.IsEmpty || parsed.A == 0 ? Color.FromArgb(16, 124, 16) : parsed;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            return Color.FromArgb(16, 124, 16);
        }
    }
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
            return Path.Combine(root, "Aurorix", "settings.json");
        }
    }

    public static AppSettings Load() => Load(out _);

    public static AppSettings Load(out string? warning) => LoadFromFile(FilePath, out warning);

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
