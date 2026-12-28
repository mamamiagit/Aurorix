using AuroraAssetTool.AssetFormat;

namespace AuroraAssetTool.AssetFormat;

internal sealed record AssetFileRepairResult(
    int SavedCount,
    int RepairedCount,
    bool Cancelled,
    IReadOnlyList<string> BackupPaths);

internal static class AssetFileRepairWorkflow
{
    internal static AssetFileRepairResult SaveImagesToFolders(
        AssetFile source,
        string fileName,
        IReadOnlyList<string> folders,
        IReadOnlyList<AssetType> changedTypes,
        Func<IReadOnlyList<string>, bool> confirmRepair)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(changedTypes);
        ArgumentNullException.ThrowIfNull(confirmRepair);

        if (changedTypes.Count == 0)
            throw new ArgumentException("At least one changed asset slot must be specified.", nameof(changedTypes));

        var prepared = new List<(string Path, AssetFile Asset, bool Damaged)>(folders.Count);
        foreach (string folder in folders)
        {
            string path = Path.Combine(folder, fileName);
            AssetFile target = AssetFile.LoadOrCreate(path, out bool damaged);
            prepared.Add((path, target, damaged));
        }

        string[] damagedPaths = prepared
            .Where(item => item.Damaged)
            .Select(item => item.Path)
            .ToArray();

        if (damagedPaths.Length > 0 && !confirmRepair(damagedPaths))
            return new AssetFileRepairResult(0, 0, Cancelled: true, Array.Empty<string>());

        // Preserve the exact original bytes before replacing any damaged destination.
        // Create every backup before the first write so a backup failure cannot leave a
        // partially repaired multi-install GameData set.
        var backups = new List<string>(damagedPaths.Length);
        foreach (string path in damagedPaths)
        {
            string backupPath = path + "." + Guid.NewGuid().ToString("N") + ".bak";
            File.Copy(path, backupPath, overwrite: false);
            backups.Add(backupPath);
        }

        foreach ((string path, AssetFile target, _) in prepared)
        {
            foreach (AssetType type in changedTypes)
                target.CopyImageFrom(source, type);
            target.Save(path);
        }

        return new AssetFileRepairResult(
            prepared.Count,
            damagedPaths.Length,
            Cancelled: false,
            backups);
    }
}
