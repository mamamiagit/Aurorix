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
}
