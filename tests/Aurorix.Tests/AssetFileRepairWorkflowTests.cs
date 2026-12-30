using System.Drawing;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class AssetFileRepairWorkflowTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"aurorix-repair-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void SaveImagesToFolders_WhenRepairConfirmed_BackupsOriginalAndWritesReplacement()
    {
        string folder = Path.Combine(_root, "GameData");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "GC12345678.asset");

        var damaged = AssetFile.CreateNew();
        using (var oldImage = new Bitmap(8, 8))
        {
            using Graphics graphics = Graphics.FromImage(oldImage);
            graphics.Clear(Color.DarkOrange);
            damaged.ReplaceImage(AssetType.Banner, oldImage, useCompression: false);
        }
        damaged.Save(path);
        using (var truncate = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
            truncate.SetLength(2048);
        byte[] originalBytes = File.ReadAllBytes(path);

        var replacement = AssetFile.CreateNew();
        using (var image = new Bitmap(4, 4))
        {
            using Graphics graphics = Graphics.FromImage(image);
            graphics.Clear(Color.DodgerBlue);
            replacement.ReplaceImage(AssetType.Boxart, image, useCompression: false);
        }

        IReadOnlyList<string>? promptedPaths = null;
        AssetFileRepairResult result = AssetFileRepairWorkflow.SaveImagesToFolders(
            replacement,
            "GC12345678.asset",
            new[] { folder },
            new[] { AssetType.Boxart },
            paths =>
            {
                promptedPaths = paths;
                return true;
            });

        Assert.False(result.Cancelled);
        Assert.Equal(1, result.SavedCount);
        Assert.Equal(1, result.RepairedCount);
        Assert.Equal(new[] { path }, promptedPaths);
        string backupPath = Assert.Single(result.BackupPaths);
        Assert.True(File.Exists(backupPath));
        Assert.Equal(originalBytes, File.ReadAllBytes(backupPath));

        var reopened = AssetFile.Load(path);
        Assert.False(reopened.HadDamage);
        Assert.True(reopened.HasImage(AssetType.Boxart));
        Assert.False(reopened.HasImage(AssetType.Banner));
        using var savedImage = reopened.GetImage(AssetType.Boxart);
        Assert.NotNull(savedImage);
        Assert.Equal(Color.DodgerBlue.ToArgb(), savedImage!.GetPixel(2, 2).ToArgb());
    }

    [Fact]
    public void SaveImagesToFolders_WhenRepairDeclined_LeavesOriginalBytesUntouched()
    {
        string folder = Path.Combine(_root, "GameData");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "GC12345678.asset");

        var damaged = AssetFile.CreateNew();
        using (var image = new Bitmap(8, 8))
            damaged.ReplaceImage(AssetType.Boxart, image, useCompression: false);
        damaged.Save(path);
        using (var truncate = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
            truncate.SetLength(2048);
        byte[] originalBytes = File.ReadAllBytes(path);

        var replacement = AssetFile.CreateNew();
        using (var image = new Bitmap(4, 4))
            replacement.ReplaceImage(AssetType.Boxart, image, useCompression: false);

        bool confirmationRequested = false;
        AssetFileRepairResult result = AssetFileRepairWorkflow.SaveImagesToFolders(
            replacement,
            "GC12345678.asset",
            new[] { folder },
            new[] { AssetType.Boxart },
            _ =>
            {
                confirmationRequested = true;
                return false;
            });

        Assert.True(confirmationRequested);
        Assert.True(result.Cancelled);
        Assert.Equal(0, result.SavedCount);
        Assert.Empty(result.BackupPaths);
        Assert.Equal(originalBytes, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(folder, "*.bak"));
    }

    [Fact]
    public void SaveImagesToFolders_WhenMultipleInstallsNeedRepair_BackupsEveryOriginalBeforeSavingAllCopies()
    {
        string firstFolder = Path.Combine(_root, "FirstGameData");
        string secondFolder = Path.Combine(_root, "SecondGameData");
        Directory.CreateDirectory(firstFolder);
        Directory.CreateDirectory(secondFolder);
        string firstPath = Path.Combine(firstFolder, "GC12345678.asset");
        string secondPath = Path.Combine(secondFolder, "GC12345678.asset");

        static byte[] CreateDamagedAsset(string path, Color color)
        {
            var asset = AssetFile.CreateNew();
            using (var image = new Bitmap(8, 8))
            {
                using Graphics graphics = Graphics.FromImage(image);
                graphics.Clear(color);
                asset.ReplaceImage(AssetType.Banner, image, useCompression: false);
            }

            asset.Save(path);
            using (var truncate = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
                truncate.SetLength(2048);
            return File.ReadAllBytes(path);
        }

        byte[] firstOriginal = CreateDamagedAsset(firstPath, Color.DarkOrange);
        byte[] secondOriginal = CreateDamagedAsset(secondPath, Color.MediumPurple);

        var replacement = AssetFile.CreateNew();
        using (var image = new Bitmap(4, 4))
        {
            using Graphics graphics = Graphics.FromImage(image);
            graphics.Clear(Color.DodgerBlue);
            replacement.ReplaceImage(AssetType.Boxart, image, useCompression: false);
        }

        AssetFileRepairResult result = AssetFileRepairWorkflow.SaveImagesToFolders(
            replacement,
            "GC12345678.asset",
            new[] { firstFolder, secondFolder },
            new[] { AssetType.Boxart },
            _ => true);

        Assert.False(result.Cancelled);
        Assert.Equal(2, result.SavedCount);
        Assert.Equal(2, result.RepairedCount);
        Assert.Equal(2, result.BackupPaths.Count);
        Assert.Contains(firstOriginal, bytes => result.BackupPaths.Any(path =>
            string.Equals(path, firstPath + Path.GetFileName(path)[firstPath.Length..], StringComparison.Ordinal)));
        Assert.Contains(firstOriginal, original => result.BackupPaths.Any(path =>
            File.ReadAllBytes(path).SequenceEqual(original)));
        Assert.Contains(secondOriginal, original => result.BackupPaths.Any(path =>
            File.ReadAllBytes(path).SequenceEqual(original)));

        foreach (string path in new[] { firstPath, secondPath })
        {
            var reopened = AssetFile.Load(path);
            Assert.False(reopened.HadDamage);
            Assert.True(reopened.HasImage(AssetType.Boxart));
            using var savedImage = reopened.GetImage(AssetType.Boxart);
            Assert.NotNull(savedImage);
            Assert.Equal(Color.DodgerBlue.ToArgb(), savedImage!.GetPixel(2, 2).ToArgb());
        }
    }

}
