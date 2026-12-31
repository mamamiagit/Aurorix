using System.IO.Compression;
using Aurorix.AssetFormat;

namespace Aurorix;

internal static class SettingsManagementService
{
    public static string LogsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aurorix", "Logs");

    public static void ExportSettings(AppSettings settings, string path)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        File.WriteAllText(path, settings.SerializeForStorage());
    }

    public static AppSettings ImportSettings(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return AppSettings.Deserialize(File.ReadAllText(path));
    }

    public static IReadOnlyList<FileInfo> GetDatabaseBackups(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        string directory = Path.GetDirectoryName(Path.GetFullPath(databasePath))!;
        string baseName = Path.GetFileNameWithoutExtension(databasePath);
        if (!Directory.Exists(directory))
            return Array.Empty<FileInfo>();
        return Directory.GetFiles(directory, baseName + ".backup-*.db", SearchOption.TopDirectoryOnly)
            .Select(path => new FileInfo(path))
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ToArray();
    }

    public static string CreateDatabaseBackup(string databasePath) =>
        ContentDbUpdater.BackupDatabase(databasePath);

    public static int ApplyBackupRetention(string databasePath, int retentionCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        retentionCount = Math.Clamp(retentionCount, 1, 100);
        IReadOnlyList<FileInfo> backups = GetDatabaseBackups(databasePath);
        int removed = 0;
        foreach (FileInfo backup in backups.Skip(retentionCount))
        {
            backup.Delete();
            removed++;
        }
        return removed;
    }

    public static void ExportDiagnostics(string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        string? destinationDirectory = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
        if (!string.IsNullOrWhiteSpace(destinationDirectory))
            Directory.CreateDirectory(destinationDirectory);

        if (File.Exists(destinationPath))
            File.Delete(destinationPath);

        using var archive = ZipFile.Open(destinationPath, ZipArchiveMode.Create);
        string logs = LogsDirectory;
        if (Directory.Exists(logs))
        {
            foreach (string file in Directory.GetFiles(logs, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(logs, file);
                archive.CreateEntryFromFile(file, Path.Combine("Logs", relative).Replace('\\\\', '/'));
            }
        }

        string version = typeof(SettingsManagementService).Assembly.GetName().Version?.ToString() ?? "unknown";
        string report = $"Aurorix version: {version}{Environment.NewLine}" +
            $"OS: {Environment.OSVersion}{Environment.NewLine}" +
            $".NET: {Environment.Version}{Environment.NewLine}" +
            $"Log directory present: {Directory.Exists(logs)}{Environment.NewLine}";
        using var writer = new StreamWriter(archive.CreateEntry("diagnostics.txt").Open());
        writer.Write(report);
    }
}
