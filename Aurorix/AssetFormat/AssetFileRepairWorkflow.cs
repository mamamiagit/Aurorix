namespace Aurorix.AssetFormat;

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
        Func<IReadOnlyList<string>, bool> confirmRepair,
        Action<string, string>? promoteFile = null)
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

        // Build every replacement before changing any destination. A later write or
        // promotion failure must not leave only some matching game installs updated.
        var stagedPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rollbackPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var promotedPaths = new List<string>(prepared.Count);
        var backups = new List<string>(damagedPaths.Length);
        bool rollbackFailed = false;
        Action<string, string> promote = promoteFile ??
            ((sourcePath, destinationPath) => File.Move(sourcePath, destinationPath, overwrite: true));

        try
        {
            foreach (var item in prepared)
            {
                foreach (AssetType type in changedTypes)
                    item.Asset.CopyImageFrom(source, type);

                string stagedPath = item.Path + "." + Guid.NewGuid().ToString("N") + ".stage";
                // Track the path before writing so a failed/partial Save is still cleaned up.
                stagedPaths.Add(item.Path, stagedPath);
                item.Asset.Save(stagedPath);
            }

            // Keep the existing user-visible .bak files for damaged assets. These are
            // durable recovery copies, separate from temporary rollback snapshots.
            foreach (string path in damagedPaths)
            {
                string backupPath = path + "." + Guid.NewGuid().ToString("N") + ".bak";
                try
                {
                    File.Copy(path, backupPath, overwrite: false);
                    backups.Add(backupPath);
                }
                catch
                {
                    // File.Copy can leave a partial destination when interrupted.
                    try { File.Delete(backupPath); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (System.Security.SecurityException) { }
                    throw;
                }
            }

            // Snapshot every existing destination, not just damaged ones, so a later
            // promotion failure can restore all earlier installs byte-for-byte.
            foreach (var item in prepared)
            {
                if (!File.Exists(item.Path))
                    continue;

                string rollbackPath = item.Path + "." + Guid.NewGuid().ToString("N") + ".rollback";
                // Track before copying so partial snapshots are removed on failure.
                rollbackPaths.Add(item.Path, rollbackPath);
                File.Copy(item.Path, rollbackPath, overwrite: false);
            }

            // Keep each install's first original for the user, before anything is replaced.
            foreach (var item in prepared)
                AssetFile.KeepOriginal(item.Path);

            foreach (var item in prepared)
            {
                promote(stagedPaths[item.Path], item.Path);
                stagedPaths.Remove(item.Path);
                promotedPaths.Add(item.Path);
            }

            return new AssetFileRepairResult(
                prepared.Count,
                damagedPaths.Length,
                Cancelled: false,
                backups);
        }
        catch (Exception saveException)
        {
            var rollbackErrors = new List<Exception>();
            for (int index = promotedPaths.Count - 1; index >= 0; index--)
            {
                string path = promotedPaths[index];
                try
                {
                    if (rollbackPaths.TryGetValue(path, out string? rollbackPath))
                    {
                        promote(rollbackPath, path);
                        rollbackPaths.Remove(path);
                    }
                    else if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                }
                catch (Exception rollbackException)
                {
                    rollbackFailed = true;
                    string? recoveryPath = rollbackPaths.GetValueOrDefault(path);
                    string recoveryMessage = recoveryPath is null
                        ? $"Could not remove newly created destination '{path}' during rollback. It may need manual cleanup."
                        : $"Could not restore '{path}'. The original file remains available at '{recoveryPath}'.";
                    rollbackErrors.Add(new IOException(recoveryMessage, rollbackException));
                }
            }

            if (rollbackErrors.Count > 0)
            {
                rollbackErrors.Insert(0, saveException);
                throw new IOException(
                    "The multi-install artwork save failed, and one or more destinations could not be rolled back. Review the rollback details and any retained recovery-file paths.",
                    new AggregateException(rollbackErrors));
            }

            throw;
        }
        finally
        {
            foreach (string stagedPath in stagedPaths.Values)
            {
                try { File.Delete(stagedPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (System.Security.SecurityException) { }
            }

            if (!rollbackFailed)
            {
                foreach (string rollbackPath in rollbackPaths.Values)
                {
                    try { File.Delete(rollbackPath); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (System.Security.SecurityException) { }
                }
            }
        }
    }
}
