using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace Aurorix.Tests;

public sealed class AssetFileTextureValidationTests
{
    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    public void Load_DropsTruncatedTextureSlotAndPreservesOtherSlots(uint declaredLength)
    {
        string path = CreateAssetWithIconAndBanner();
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            const int iconEntryOffset = 0x14;
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(iconEntryOffset + 4, 4), declaredLength);
            File.WriteAllBytes(path, bytes);

            var loaded = AssetFile.Load(path);

            Assert.True(loaded.HadDamage);
            Assert.False(loaded.HasImage(AssetType.Icon));
            Assert.True(loaded.HasImage(AssetType.Banner));
            using Bitmap? banner = loaded.GetImage(AssetType.Banner);
            Assert.NotNull(banner);
            Assert.Equal(Color.CornflowerBlue.ToArgb(), banner!.GetPixel(16, 16).ToArgb());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void GetImage_RejectsUnknownTextureFormatsInsteadOfTreatingThemAsRgba8()
    {
        string path = CreateAssetWithIconAndBanner();
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            const int iconTextureFormatOffset = 0x14 + 0x0C + 0x20;
            uint constant1 = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(iconTextureFormatOffset, 4));
            BinaryPrimitives.WriteUInt32BigEndian(
                bytes.AsSpan(iconTextureFormatOffset, 4),
                (constant1 & ~0x3Fu) | 0x1Fu);
            File.WriteAllBytes(path, bytes);

            var loaded = AssetFile.Load(path);

            Assert.True(loaded.HasImage(AssetType.Icon));
            Assert.Throws<NotSupportedException>(() => loaded.GetImage(AssetType.Icon));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static string CreateAssetWithIconAndBanner()
    {
        string path = Path.Combine(Path.GetTempPath(), $"aurorix-texture-validation-{Guid.NewGuid():N}.asset");
        var asset = AssetFile.CreateNew();
        using (var icon = CreateSolidBitmap(Color.OrangeRed))
            asset.ReplaceImage(AssetType.Icon, icon, useCompression: false);
        using (var banner = CreateSolidBitmap(Color.CornflowerBlue))
            asset.ReplaceImage(AssetType.Banner, banner, useCompression: false);
        asset.Save(path);
        return path;
    }

    private static Bitmap CreateSolidBitmap(Color color)
    {
        var bitmap = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.Clear(color);
        return bitmap;
    }
}
