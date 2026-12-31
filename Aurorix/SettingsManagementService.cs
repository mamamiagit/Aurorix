using System.IO.Compression;
using System.Text;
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

        string fullPath = Path.GetFullPath(path);
        string temporaryPath = CreateTemporaryPath(fullPath);
        try
        {
            File.WriteAllText(temporaryPath, settings.SerializeForStorage(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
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

    public static void ExportDiagnostics(string destinationPath) =>
        ExportDiagnostics(destinationPath, LogsDirectory);

    internal static void ExportDiagnostics(string destinationPath, string logsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(logsDirectory);

        string fullPath = Path.GetFullPath(destinationPath);
        string temporaryPath = CreateTemporaryPath(fullPath);
        try
        {
            using (var archive = ZipFile.Open(temporaryPath, ZipArchiveMode.Create))
            {
                if (Directory.Exists(logsDirectory))
                {
                    foreach (string file in Directory.GetFiles(logsDirectory, "*", SearchOption.AllDirectories))
                    {
                        string fullFilePath = Path.GetFullPath(file);
                        if (string.Equals(fullFilePath, fullPath, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(fullFilePath, temporaryPath, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        string relative = Path.GetRelativePath(logsDirectory, file);
                        archive.CreateEntryFromFile(file, Path.Combine("Logs", relative).Replace('\\', '/'));
                    }
                }

                string version = typeof(SettingsManagementService).Assembly.GetName().Version?.ToString() ?? "unknown";
                string report = $"Aurorix version: {version}{Environment.NewLine}" +
                    $"OS: {Environment.OSVersion}{Environment.NewLine}" +
                    $".NET: {Environment.Version}{Environment.NewLine}" +
                    $"Log directory present: {Directory.Exists(logsDirectory)}{Environment.NewLine}";
                using var writer = new StreamWriter(archive.CreateEntry("diagnostics.txt").Open());
                writer.Write(report);
            }

            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
    }

    private static string CreateTemporaryPath(string fullPath)
    {
        string directory = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
    }

    private static void TryDeleteTemporaryFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // Cleanup is best-effort and must not replace the original export error.
        }
        catch (UnauthorizedAccessException)
        {
            // Cleanup is best-effort and must not replace the original export error.
        }
    }
}
