using System.Drawing;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class AssetFilePersistenceTests : IDisposable
{
    private readonly string _assetPath =
        Path.Combine(Path.GetTempPath(), $"aurorix-asset-{Guid.NewGuid():N}.asset");

    public void Dispose()
    {
        try
        {
            if (File.Exists(_assetPath))
                File.Delete(_assetPath);
        }
        catch
        {
            // Best-effort cleanup for the temporary asset file.
        }
    }

    [Fact]
    public void SaveAndLoad_UncompressedImage_RoundTripsPixelsAndPaddedRows()
    {
        using var source = new Bitmap(3, 2);
        source.SetPixel(0, 0, Color.Red);
        source.SetPixel(1, 0, Color.Lime);
        source.SetPixel(2, 0, Color.Blue);
        source.SetPixel(0, 1, Color.Yellow);
        source.SetPixel(1, 1, Color.Magenta);
        source.SetPixel(2, 1, Color.Cyan);

        var asset = AssetFile.CreateNew();
        asset.ReplaceImage(AssetType.Boxart, source, useCompression: false);
        asset.Save(_assetPath);

        var loaded = AssetFile.Load(_assetPath);
        using var decoded = loaded.GetImage(AssetType.Boxart);

        Assert.NotNull(decoded);
        for (int y = 0; y < source.Height; y++)
        for (int x = 0; x < source.Width; x++)
            Assert.Equal(source.GetPixel(x, y).ToArgb(), decoded!.GetPixel(x, y).ToArgb());
    }

    [Fact]
    public void AssetSlots_RejectCombinedFlags()
    {
        var asset = AssetFile.CreateNew();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            asset.HasImage(AssetType.Icon | AssetType.Banner));
    }
}
