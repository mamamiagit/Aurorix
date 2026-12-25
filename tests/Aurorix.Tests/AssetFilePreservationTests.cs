using System.Drawing;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace Aurorix.Tests;

public sealed class AssetFilePreservationTests : IDisposable
{
    private readonly string _assetPath = Path.Combine(Path.GetTempPath(), $"aurorix-preserve-{Guid.NewGuid():N}.asset");

    [Fact]
    public void LoadOrCreatePreservingExisting_RejectsDamagedFileWithoutChangingIt()
    {
        byte[] original = new byte[2048];
        File.WriteAllBytes(_assetPath, original);

        var exception = Assert.Throws<InvalidDataException>(() =>
            AssetFile.LoadOrCreatePreservingExisting(_assetPath));

        Assert.Contains("unrelated artwork could be lost", exception.Message);
        Assert.Equal(original, File.ReadAllBytes(_assetPath));
    }

    [Fact]
    public void LoadOrCreatePreservingExisting_CreatesMissingFileInMemory()
    {
        var asset = AssetFile.LoadOrCreatePreservingExisting(_assetPath);

        Assert.False(File.Exists(_assetPath));
        Assert.False(asset.HasImage(AssetType.Icon));
    }

    [Fact]
    public void CopyImageFrom_ReplacesOnlyRequestedSlotAndPreservesOtherArtwork()
    {
        string sourcePath = Path.Combine(Path.GetTempPath(), $"aurorix-source-{Guid.NewGuid():N}.asset");
        try
        {
            using var originalBanner = new Bitmap(2, 2);
            originalBanner.SetPixel(0, 0, Color.Lime);
            using var newBoxart = new Bitmap(2, 2);
            newBoxart.SetPixel(0, 0, Color.Blue);

            var target = AssetFile.CreateNew();
            target.ReplaceImage(AssetType.Banner, originalBanner, useCompression: false);
            var source = AssetFile.CreateNew();
            source.ReplaceImage(AssetType.Boxart, newBoxart, useCompression: false);
            source.Save(sourcePath);

            target.CopyImageFrom(source, AssetType.Boxart);
            target.Save(_assetPath);

            var loaded = AssetFile.Load(_assetPath);
            using var copiedBoxart = loaded.GetImage(AssetType.Boxart);
            using var preservedBanner = loaded.GetImage(AssetType.Banner);

            Assert.NotNull(copiedBoxart);
            Assert.NotNull(preservedBanner);
            Assert.Equal(Color.Blue.ToArgb(), copiedBoxart!.GetPixel(0, 0).ToArgb());
            Assert.Equal(Color.Lime.ToArgb(), preservedBanner!.GetPixel(0, 0).ToArgb());
        }
        finally
        {
            if (File.Exists(sourcePath)) File.Delete(sourcePath);
        }
    }

    public void Dispose()
    {
        if (File.Exists(_assetPath)) File.Delete(_assetPath);
    }
}
