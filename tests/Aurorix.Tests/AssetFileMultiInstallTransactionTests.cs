using System.Drawing;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class AssetFileMultiInstallTransactionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"aurorix-multi-install-{Guid.NewGuid():N}");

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
    public void SaveImagesToFolders_WhenLaterInstallCannotBePromoted_RestoresEarlierInstallByteForByte()
    {
        string firstFolder = Path.Combine(_root, "FirstGameData");
        string secondFolder = Path.Combine(_root, "SecondGameData");
        Directory.CreateDirectory(firstFolder);
        Directory.CreateDirectory(secondFolder);
        string firstPath = Path.Combine(firstFolder, "GC12345678.asset");
        string secondPath = Path.Combine(secondFolder, "GC12345678.asset");

        static void CreateAsset(string path, Color color)
        {
            var asset = AssetFile.CreateNew();
            using var image = new Bitmap(8, 8);
            using (Graphics graphics = Graphics.FromImage(image))
                graphics.Clear(color);
            asset.ReplaceImage(AssetType.Boxart, image, useCompression: false);
            asset.Save(path);
        }

        CreateAsset(firstPath, Color.DarkOrange);
        CreateAsset(secondPath, Color.MediumPurple);
        byte[] firstOriginal = File.ReadAllBytes(firstPath);
        byte[] secondOriginal = File.ReadAllBytes(secondPath);

        var replacement = AssetFile.CreateNew();
        using (var image = new Bitmap(4, 4))
        {
            using Graphics graphics = Graphics.FromImage(image);
            graphics.Clear(Color.DodgerBlue);
            replacement.ReplaceImage(AssetType.Boxart, image, useCompression: false);
        }

        // Allow reads for preflight and rollback snapshots, but deny delete/write sharing
        // so promotion of the second destination fails after the first one has been replaced.
        using var lockedDestination = new FileStream(
            secondPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);

        Exception promotionFailure = Assert.ThrowsAny<Exception>(() =>
            AssetFileRepairWorkflow.SaveImagesToFolders(
                replacement,
                "GC12345678.asset",
                new[] { firstFolder, secondFolder },
                new[] { AssetType.Boxart },
                _ => true));
        Assert.True(promotionFailure is IOException or UnauthorizedAccessException,
            $"Expected a filesystem promotion failure, got {promotionFailure.GetType().Name}.");

        Assert.Equal(firstOriginal, File.ReadAllBytes(firstPath));
        Assert.Equal(secondOriginal, File.ReadAllBytes(secondPath));
        Assert.Empty(Directory.GetFiles(firstFolder, "*.stage"));
        Assert.Empty(Directory.GetFiles(firstFolder, "*.rollback"));
        Assert.Empty(Directory.GetFiles(secondFolder, "*.stage"));
        Assert.Empty(Directory.GetFiles(secondFolder, "*.rollback"));
    }


    [Fact]
    public void SaveImagesToFolders_WhenLaterInstallFails_RemovesEarlierDestinationThatDidNotPreviouslyExist()
    {
        string firstFolder = Path.Combine(_root, "FirstGameData");
        string secondFolder = Path.Combine(_root, "SecondGameData");
        Directory.CreateDirectory(firstFolder);
        Directory.CreateDirectory(secondFolder);
        string firstPath = Path.Combine(firstFolder, "GC12345678.asset");
        string secondPath = Path.Combine(secondFolder, "GC12345678.asset");

        static void CreateAsset(string path, Color color)
        {
            var asset = AssetFile.CreateNew();
            using var image = new Bitmap(8, 8);
            using (Graphics graphics = Graphics.FromImage(image))
                graphics.Clear(color);
            asset.ReplaceImage(AssetType.Boxart, image, useCompression: false);
            asset.Save(path);
        }

        CreateAsset(secondPath, Color.MediumPurple);
        byte[] secondOriginal = File.ReadAllBytes(secondPath);

        var replacement = AssetFile.CreateNew();
        using (var image = new Bitmap(4, 4))
        {
            using Graphics graphics = Graphics.FromImage(image);
            graphics.Clear(Color.DodgerBlue);
            replacement.ReplaceImage(AssetType.Boxart, image, useCompression: false);
        }

        using var lockedDestination = new FileStream(
            secondPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);

        Exception failure = Assert.ThrowsAny<Exception>(() =>
            AssetFileRepairWorkflow.SaveImagesToFolders(
                replacement,
                "GC12345678.asset",
                new[] { firstFolder, secondFolder },
                new[] { AssetType.Boxart },
                _ => true));

        Assert.True(failure is IOException or UnauthorizedAccessException,
            $"Expected a filesystem promotion failure, got {failure.GetType().Name}.");
        Assert.False(File.Exists(firstPath));
        Assert.Equal(secondOriginal, File.ReadAllBytes(secondPath));
        Assert.Empty(Directory.GetFiles(firstFolder, "*.stage"));
        Assert.Empty(Directory.GetFiles(firstFolder, "*.rollback"));
        Assert.Empty(Directory.GetFiles(secondFolder, "*.stage"));
        Assert.Empty(Directory.GetFiles(secondFolder, "*.rollback"));
    }

    [Fact]
    public void SaveImagesToFolders_WhenRollbackCannotDeleteNewDestination_ReportsManualCleanupPath()
    {
        string firstFolder = Path.Combine(_root, "FirstGameData");
        string secondFolder = Path.Combine(_root, "SecondGameData");
        Directory.CreateDirectory(firstFolder);
        Directory.CreateDirectory(secondFolder);
        string firstPath = Path.Combine(firstFolder, "GC12345678.asset");
        string secondPath = Path.Combine(secondFolder, "GC12345678.asset");

        static void CreateAsset(string path, Color color)
        {
            var asset = AssetFile.CreateNew();
            using var image = new Bitmap(8, 8);
            using (Graphics graphics = Graphics.FromImage(image))
                graphics.Clear(color);
            asset.ReplaceImage(AssetType.Boxart, image, useCompression: false);
            asset.Save(path);
        }

        CreateAsset(secondPath, Color.MediumPurple);
        byte[] secondOriginal = File.ReadAllBytes(secondPath);

        var replacement = AssetFile.CreateNew();
        using (var image = new Bitmap(4, 4))
        {
            using Graphics graphics = Graphics.FromImage(image);
            graphics.Clear(Color.DodgerBlue);
            replacement.ReplaceImage(AssetType.Boxart, image, useCompression: false);
        }

        FileStream? lockedCreatedDestination = null;
        try
        {
            void Promote(string sourcePath, string destinationPath)
            {
                if (destinationPath.Equals(secondPath, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Injected later-install promotion failure.");

                File.Move(sourcePath, destinationPath, overwrite: true);
                if (destinationPath.Equals(firstPath, StringComparison.OrdinalIgnoreCase))
                {
                    // The first destination did not exist before this save. Prevent
                    // rollback from deleting the newly promoted file.
                    lockedCreatedDestination = new FileStream(
                        firstPath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read);
                }
            }

            IOException failure = Assert.Throws<IOException>(() =>
                AssetFileRepairWorkflow.SaveImagesToFolders(
                    replacement,
                    "GC12345678.asset",
                    new[] { firstFolder, secondFolder },
                    new[] { AssetType.Boxart },
                    _ => true,
                    Promote));

            string details = failure.ToString();
            Assert.Contains("newly created destination", details, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(firstPath, details, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("manual cleanup", details, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(firstPath));
            Assert.Equal(secondOriginal, File.ReadAllBytes(secondPath));
        }
        finally
        {
            lockedCreatedDestination?.Dispose();
        }
    }

    [Fact]
    public void SaveImagesToFolders_WhenRollbackAlsoFails_RetainsOriginalRecoverySnapshotAndReportsItsPath()
    {
        string firstFolder = Path.Combine(_root, "FirstGameData");
        string secondFolder = Path.Combine(_root, "SecondGameData");
        Directory.CreateDirectory(firstFolder);
        Directory.CreateDirectory(secondFolder);
        string firstPath = Path.Combine(firstFolder, "GC12345678.asset");
        string secondPath = Path.Combine(secondFolder, "GC12345678.asset");

        static void CreateAsset(string path, Color color)
        {
            var asset = AssetFile.CreateNew();
            using var image = new Bitmap(8, 8);
            using (Graphics graphics = Graphics.FromImage(image))
                graphics.Clear(color);
            asset.ReplaceImage(AssetType.Boxart, image, useCompression: false);
            asset.Save(path);
        }

        CreateAsset(firstPath, Color.DarkOrange);
        CreateAsset(secondPath, Color.MediumPurple);
        byte[] firstOriginal = File.ReadAllBytes(firstPath);
        byte[] secondOriginal = File.ReadAllBytes(secondPath);

        var replacement = AssetFile.CreateNew();
        using (var image = new Bitmap(4, 4))
        {
            using Graphics graphics = Graphics.FromImage(image);
            graphics.Clear(Color.DodgerBlue);
            replacement.ReplaceImage(AssetType.Boxart, image, useCompression: false);
        }

        int firstDestinationPromotions = 0;
        void Promote(string sourcePath, string destinationPath)
        {
            if (destinationPath.Equals(firstPath, StringComparison.OrdinalIgnoreCase))
            {
                firstDestinationPromotions++;
                if (firstDestinationPromotions == 2)
                    throw new IOException("Injected rollback failure.");
            }

            if (destinationPath.Equals(secondPath, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Injected later-install promotion failure.");

            File.Move(sourcePath, destinationPath, overwrite: true);
        }

        IOException failure = Assert.Throws<IOException>(() =>
            AssetFileRepairWorkflow.SaveImagesToFolders(
                replacement,
                "GC12345678.asset",
                new[] { firstFolder, secondFolder },
                new[] { AssetType.Boxart },
                _ => true,
                Promote));

        string recoveryPath = Assert.Single(Directory.GetFiles(firstFolder, "*.rollback"));
        Assert.Equal(firstOriginal, File.ReadAllBytes(recoveryPath));
        Assert.Contains(recoveryPath, failure.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.False(firstOriginal.SequenceEqual(File.ReadAllBytes(firstPath)));
        Assert.Equal(secondOriginal, File.ReadAllBytes(secondPath));
        Assert.Empty(Directory.GetFiles(firstFolder, "*.stage"));
        Assert.Empty(Directory.GetFiles(secondFolder, "*.stage"));
    }

}
