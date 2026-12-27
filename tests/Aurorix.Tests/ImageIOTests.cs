using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace Aurorix.Tests;

public sealed class ImageIOTests
{
    [Fact]
    public void LoadBitmapFromBytes_DetachesDecodedImageFromSourceStream()
    {
        byte[] imageBytes = CreatePng(8, 6);

        using var decoded = ImageIO.LoadBitmap(imageBytes);

        Assert.Equal(8, decoded.Width);
        Assert.Equal(6, decoded.Height);
        Assert.Equal(Color.FromArgb(255, 40, 120, 200).ToArgb(), decoded.GetPixel(4, 3).ToArgb());
    }

    [Fact]
    public void LoadBitmapFromBytes_PreservesSemiTransparentColorChannels()
    {
        using var source = new Bitmap(2, 1, PixelFormat.Format32bppArgb);
        source.SetPixel(0, 0, Color.FromArgb(97, 30, 120, 220));
        source.SetPixel(1, 0, Color.FromArgb(181, 210, 45, 75));
        using var stream = new MemoryStream();
        source.Save(stream, ImageFormat.Png);

        using var decoded = ImageIO.LoadBitmap(stream.ToArray());

        Assert.Equal(source.GetPixel(0, 0).ToArgb(), decoded.GetPixel(0, 0).ToArgb());
        Assert.Equal(source.GetPixel(1, 0).ToArgb(), decoded.GetPixel(1, 0).ToArgb());
    }

    [Theory]
    [InlineData(8193, 1, "unsupported dimensions")]
    [InlineData(8192, 4097, "pixel safety limit")]
    public void LoadBitmapFromBytes_RejectsForgedDimensionsBeforeDecoding(
        int width, int height, string expectedMessage)
    {
        // The PNG remains tiny. Only its IHDR dimensions are changed, simulating a compressed
        // image whose header claims an enormous decoded bitmap.
        byte[] imageBytes = CreatePngWithDeclaredDimensions(width, height);

        var exception = Assert.Throws<InvalidDataException>(() => ImageIO.LoadBitmap(imageBytes));

        Assert.Contains(expectedMessage, exception.Message.ToLowerInvariant());
    }

    [Theory]
    [InlineData(8193, 1)]
    [InlineData(8192, 4097)]
    public void LoadBitmapFromPath_RejectsForgedDimensionsBeforeFullDecode(int width, int height)
    {
        string path = Path.Combine(Path.GetTempPath(), $"aurorix-image-{Guid.NewGuid():N}.png");
        try
        {
            File.WriteAllBytes(path, CreatePngWithDeclaredDimensions(width, height));

            var exception = Assert.Throws<InvalidDataException>(() => ImageIO.LoadBitmap(path));
            Assert.Contains("image", exception.Message.ToLowerInvariant());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void LoadBitmapFromBytes_RejectsMalformedImageData()
    {
        Assert.Throws<InvalidDataException>(() => ImageIO.LoadBitmap(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
    }

    [Fact]
    public void LoadBitmapFromPath_RejectsOversizedEncodedFileBeforeReading()
    {
        string path = Path.Combine(Path.GetTempPath(), $"aurorix-image-{Guid.NewGuid():N}.png");
        try
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.SetLength(128L * 1024 * 1024 + 1);

            var exception = Assert.Throws<InvalidDataException>(() => ImageIO.LoadBitmap(path));
            Assert.Contains("byte safety limit", exception.Message.ToLowerInvariant());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static byte[] CreatePngWithDeclaredDimensions(int width, int height)
    {
        byte[] png = CreatePng(1, 1);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(20, 4), (uint)height);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29, 4), ComputePngCrc(png.AsSpan(12, 17)));
        return png;
    }

    private static uint ComputePngCrc(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    private static byte[] CreatePng(int width, int height)
    {
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
            graphics.Clear(Color.FromArgb(255, 40, 120, 200));
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}
