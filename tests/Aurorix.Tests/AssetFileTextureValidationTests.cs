using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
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

    [Fact]
    public void ReplaceImage_Uncompressed_StoresA8R8G8B8AndReadsItBack()
    {
        string path = Path.Combine(Path.GetTempPath(), $"aurorix-argb-{Guid.NewGuid():N}.asset");
        try
        {
            Color color = Color.FromArgb(0x80, 0x11, 0x22, 0x33);
            var asset = AssetFile.CreateNew();
            using (var icon = CreateExactSolidBitmap(color))
                asset.ReplaceImage(AssetType.Icon, icon, useCompression: false);
            asset.Save(path);

            byte[] bytes = File.ReadAllBytes(path);
            uint Word(int offset) => BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0x14 + offset, 4));
            Assert.Equal(0x86u, Word(0x2C)); // 8_8_8_8, 8-in-32
            Assert.Equal(0x0C14u, Word(0x34)); // BGRA swizzle
            Assert.Equal(2u, Word(0x28) >> 22); // 64-texel rows
            Assert.Equal(64u * 32 * 4, Word(0x04));
            Assert.Equal(new byte[] { 0x80, 0x11, 0x22, 0x33 }, bytes.AsSpan(2048, 4).ToArray());

            using Bitmap? loaded = AssetFile.Load(path).GetImage(AssetType.Icon);
            Assert.Equal(color.ToArgb(), loaded!.GetPixel(0, 0).ToArgb());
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

    private static Bitmap CreateExactSolidBitmap(Color color)
    {
        var bitmap = new Bitmap(1, 1, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(
            new Rectangle(0, 0, 1, 1),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            // Write straight BGRA bytes. Graphics.Clear can round translucent channel values
            // through GDI+ premultiplication, making the test fixture itself lossy.
            Marshal.Copy(new byte[] { color.B, color.G, color.R, color.A }, 0, data.Scan0, 4);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return bitmap;
    }

    private static Bitmap CreateSolidBitmap(Color color)
    {
        var bitmap = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.Clear(color);
        return bitmap;
    }
}
