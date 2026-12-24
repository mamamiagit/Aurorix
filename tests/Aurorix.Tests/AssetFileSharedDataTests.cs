using System.Drawing;
using System.Drawing.Imaging;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace Aurorix.Tests;

public sealed class AssetFileSharedDataTests
{
    [Fact]
    public void ReplaceImage_PreservesOtherSlotsThatAliasTheOriginalImageData()
    {
        string path = CreateAliasedAsset();
        try
        {
            var asset = AssetFile.Load(path);
            using var replacement = CreateSolidBitmap(Color.LimeGreen);
            asset.ReplaceImage(AssetType.Icon, replacement, useCompression: false);
            asset.Save(path);

            var saved = AssetFile.Load(path);
            using Bitmap? icon = saved.GetImage(AssetType.Icon);
            using Bitmap? banner = saved.GetImage(AssetType.Banner);

            AssertColor(icon, Color.LimeGreen);
            AssertColor(banner, Color.OrangeRed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void CopyImageFrom_PreservesOtherSlotsThatAliasTheOriginalImageData()
    {
        string path = CreateAliasedAsset();
        try
        {
            var target = AssetFile.Load(path);
            var source = AssetFile.CreateNew();
            using var replacement = CreateSolidBitmap(Color.DodgerBlue);
            source.ReplaceImage(AssetType.Icon, replacement, useCompression: false);

            target.CopyImageFrom(source, AssetType.Icon);
            target.Save(path);

            var saved = AssetFile.Load(path);
            using Bitmap? icon = saved.GetImage(AssetType.Icon);
            using Bitmap? banner = saved.GetImage(AssetType.Banner);

            AssertColor(icon, Color.DodgerBlue);
            AssertColor(banner, Color.OrangeRed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static string CreateAliasedAsset()
    {
        string path = Path.Combine(Path.GetTempPath(), $"aurorix-aliased-{Guid.NewGuid():N}.asset");
        var asset = AssetFile.CreateNew();
        using (var original = CreateSolidBitmap(Color.OrangeRed))
            asset.ReplaceImage(AssetType.Icon, original, useCompression: false);
        asset.Save(path);

        // Model a valid asset where Icon and Banner reference the same encoded image bytes.
        byte[] bytes = File.ReadAllBytes(path);
        const int packArrayOffset = 0x14;
        const int entrySize = 0x40;
        Array.Copy(bytes, packArrayOffset, bytes, packArrayOffset + entrySize, entrySize);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static Bitmap CreateSolidBitmap(Color color)
    {
        var bitmap = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.Clear(color);
        return bitmap;
    }

    private static void AssertColor(Bitmap? bitmap, Color expected)
    {
        Assert.NotNull(bitmap);
        Assert.Equal(expected.ToArgb(), bitmap!.GetPixel(16, 16).ToArgb());
    }
}
