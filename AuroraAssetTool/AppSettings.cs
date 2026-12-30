using System.Text.Json;

namespace AuroraAssetTool;

/// <summary>
/// User-facing preferences stored in the current user's AppData folder.
/// </summary>
public sealed class AppSettings
{
    public bool DarkMode { get; set; }
    public bool AutoResizeCoverArt { get; set; } = true;
    public bool UseCompression { get; set; } = true;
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

            // Remove obsolete IGDB credentials from older settings files. In particular,
            // discard legacy plaintext secrets instead of leaving them on disk indefinitely.
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("IgdbClientId", out _)
                || document.RootElement.TryGetProperty("IgdbClientSecret", out _)
                || document.RootElement.TryGetProperty("ProtectedIgdbClientSecret", out _))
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

    internal string SerializeForStorage() => JsonSerializer.Serialize(
        this,
        new JsonSerializerOptions { WriteIndented = true });

    internal static AppSettings Deserialize(string json)
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        return settings;
    }


}
