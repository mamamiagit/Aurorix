using System.Text.Json;

namespace AuroraAssetTool;

/// <summary>
/// The handful of user-facing toggles (Dark Mode, auto-resize, BC3 compression), persisted as a
/// small JSON file in the user's AppData folder so they survive between runs - previously these
/// were just in-memory bools on MainForm that silently reset to defaults every launch.
/// Load()/Save() are both best-effort: a missing file, bad permissions, or corrupt JSON just
/// falls back to defaults rather than crashing the app - these are convenience preferences, not
/// critical data worth failing hard over.
/// </summary>
public sealed class AppSettings
{
    public bool DarkMode { get; set; }
    public bool AutoResizeCoverArt { get; set; } = true;
    public bool UseCompression { get; set; } = true;
    public string IgdbClientId { get; set; } = "";
    public string IgdbClientSecret { get; set; } = "";

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AuroraAssetTool", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            string json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            string path = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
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
}
