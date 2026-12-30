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

    [Fact]
    public void GetImage_LegacyUncompressedIdentitySwizzle_RemainsReadable()
    {
        const int width = 3;
        const int height = 2;
        const int strideTexels = 32;
        string path = Path.Combine(Path.GetTempPath(), $"aurorix-legacy-rgba-{Guid.NewGuid():N}.asset");
        Color[,] pixels =
        {
            { Color.FromArgb(0x80, 0x11, 0x22, 0x33), Color.FromArgb(0x90, 0x44, 0x55, 0x66), Color.FromArgb(0xA0, 0x77, 0x88, 0x99) },
            { Color.FromArgb(0xB0, 0x12, 0x34, 0x56), Color.FromArgb(0xC0, 0x65, 0x43, 0x21), Color.FromArgb(0xD0, 0xAB, 0xCD, 0xEF) },
        };

        try
        {
            using var image = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                image.SetPixel(x, y, pixels[y, x]);

            var asset = AssetFile.CreateNew();
            asset.ReplaceImage(AssetType.Icon, image, useCompression: false);
            asset.Save(path);

            byte[] bytes = File.ReadAllBytes(path);
            byte[] legacyPixels = new byte[strideTexels * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    Color color = pixels[y, x];
                    int offset = (y * strideTexels + x) * 4;
                    legacyPixels[offset] = color.R;
                    legacyPixels[offset + 1] = color.G;
                    legacyPixels[offset + 2] = color.B;
                    legacyPixels[offset + 3] = color.A;
                }

                int lastPixelOffset = (y * strideTexels + width - 1) * 4;
                for (int x = width; x < strideTexels; x++)
                    Buffer.BlockCopy(legacyPixels, lastPixelOffset, legacyPixels, (y * strideTexels + x) * 4, 4);
            }

            // Rebuild the texture descriptor and payload as written by older Aurorix builds:
            // RGBA8, no endian swap, identity swizzle, and 32-texel row pitch.
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8, 4), (uint)legacyPixels.Length);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x18, 4), (uint)legacyPixels.Length);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x3C, 4), (1u << 22) | 2u);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x40, 4), (uint)TextureFormat.Rgba8);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x48, 4), AssetPackEntry.IdentitySwizzle);

            Array.Resize(ref bytes, 2048 + legacyPixels.Length);
            Buffer.BlockCopy(legacyPixels, 0, bytes, 2048, legacyPixels.Length);
            File.WriteAllBytes(path, bytes);

            using Bitmap? decoded = AssetFile.Load(path).GetImage(AssetType.Icon);
            Assert.NotNull(decoded);
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                Assert.Equal(pixels[y, x].ToArgb(), decoded!.GetPixel(x, y).ToArgb());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ReplaceImage_Uncompressed_UsesAlignedRowsAndPaddedSurfaceForLargeCover()
    {
        const int width = 900;
        const int height = 600;
        const int rowStrideTexels = 960;
        const int paddedHeight = 608;
        string path = Path.Combine(Path.GetTempPath(), $"aurorix-aligned-cover-{Guid.NewGuid():N}.asset");
        Color firstPixel = Color.FromArgb(0x80, 0x11, 0x22, 0x33);
        Color rowOnePixel = Color.FromArgb(0xA0, 0x44, 0x55, 0x66);
        Color bottomRightPixel = Color.FromArgb(0xC0, 0x12, 0x34, 0x56);
        try
        {
            using var image = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (Graphics graphics = Graphics.FromImage(image))
                graphics.Clear(Color.Black);
            image.SetPixel(0, 0, firstPixel);
            image.SetPixel(0, 1, rowOnePixel);
            image.SetPixel(width - 1, height - 1, bottomRightPixel);

            var asset = AssetFile.CreateNew();
            asset.ReplaceImage(AssetType.Icon, image, useCompression: false);
            asset.Save(path);

            byte[] bytes = File.ReadAllBytes(path);
            uint Word(int offset) => BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0x14 + offset, 4));
            uint imageLength = Word(0x04);
            Assert.Equal((uint)(rowStrideTexels * paddedHeight * 4), imageLength);
            Assert.Equal(2048L + imageLength, new FileInfo(path).Length);
            Assert.Equal(30u, Word(0x28) >> 22); // 960 texels / 32 per pitch unit
            Assert.Equal(0x86u, Word(0x2C)); // 8_8_8_8, 8-in-32
            Assert.Equal(0x0C14u, Word(0x34)); // A8R8G8B8 channel swizzle

            int rowOneOffset = 2048 + rowStrideTexels * 4;
            Assert.Equal(
                new byte[] { 0xA0, 0x44, 0x55, 0x66 },
                bytes.AsSpan(rowOneOffset, 4).ToArray());
            int bottomRightOffset = 2048 + ((height - 1) * rowStrideTexels + width - 1) * 4;
            Assert.Equal(
                new byte[] { 0xC0, 0x12, 0x34, 0x56 },
                bytes.AsSpan(bottomRightOffset, 4).ToArray());
            Assert.Equal(
                bytes.AsSpan(bottomRightOffset, 4).ToArray(),
                bytes.AsSpan(bottomRightOffset + 4, 4).ToArray()); // row padding replicates edge pixel

            using Bitmap? decoded = AssetFile.Load(path).GetImage(AssetType.Icon);
            Assert.NotNull(decoded);
            Assert.Equal(firstPixel.ToArgb(), decoded!.GetPixel(0, 0).ToArgb());
            Assert.Equal(rowOnePixel.ToArgb(), decoded.GetPixel(0, 1).ToArgb());
            Assert.Equal(bottomRightPixel.ToArgb(), decoded.GetPixel(width - 1, height - 1).ToArgb());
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
