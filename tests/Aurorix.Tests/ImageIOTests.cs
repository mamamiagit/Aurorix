using System.Drawing;
using System.Drawing.Imaging;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class ImageIOTests
{
    [Fact]
    public void LoadBitmapFromBytes_ReturnsImageIndependentOfSourceStream()
    {
        byte[] imageBytes;
        using (var source = new Bitmap(8, 6, PixelFormat.Format32bppArgb))
        using (var graphics = Graphics.FromImage(source))
        using (var stream = new MemoryStream())
        {
            graphics.Clear(Color.FromArgb(255, 40, 120, 200));
            source.Save(stream, ImageFormat.Png);
            imageBytes = stream.ToArray();
        }

        using var decoded = ImageIO.LoadBitmap(imageBytes);

        Assert.Equal(8, decoded.Width);
        Assert.Equal(6, decoded.Height);
        Assert.Equal(Color.FromArgb(255, 40, 120, 200).ToArgb(), decoded.GetPixel(4, 3).ToArgb());

        using var output = new MemoryStream();
        decoded.Save(output, ImageFormat.Png);
        Assert.True(output.Length > 0);
    }

    [Fact]
    public void ValidateDimensions_RejectsExcessivePixelCounts()
    {
        var method = typeof(ImageIO).GetMethod(
            "ValidateDimensions",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);

        var invocation = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
            method!.Invoke(null, new object[] { 8192, 4097, "test image" }));

        Assert.IsType<InvalidDataException>(invocation.InnerException);
        Assert.Contains("pixel safety limit", invocation.InnerException!.Message.ToLowerInvariant());
    }

    [Fact]
    public void ValidateEncodedSize_RejectsFilesOverTheByteLimit()
    {
        var method = typeof(ImageIO).GetMethod(
            "ValidateEncodedSize",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);

        var invocation = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
            method!.Invoke(null, new object[] { 128L * 1024 * 1024 + 1, "test image" }));

        Assert.IsType<InvalidDataException>(invocation.InnerException);
        Assert.Contains("byte safety limit", invocation.InnerException!.Message.ToLowerInvariant());
    }

    [Fact]
    public void LoadBitmapFromBytes_RejectsNullInput()
    {
        Assert.Throws<ArgumentNullException>(() => ImageIO.LoadBitmap((byte[])null!));
    }

    [Theory]
    [InlineData(8193, 1)]
    [InlineData(1, 8193)]
    public void LoadBitmapFromBytes_RejectsDimensionsBeyondAssetFormatLimit(int width, int height)
    {
        byte[] imageBytes = CreatePng(width, height);
        Assert.Throws<InvalidDataException>(() => ImageIO.LoadBitmap(imageBytes));
    }

    [Theory]
    [InlineData(8193, 1)]
    [InlineData(1, 8193)]
    public void LoadBitmapFromPath_RejectsDimensionsBeforeFullDecode(int width, int height)
    {
        string path = Path.Combine(Path.GetTempPath(), $"aurorix-image-{Guid.NewGuid():N}.png");
        try
        {
            File.WriteAllBytes(path, CreatePng(width, height));
            Assert.Throws<InvalidDataException>(() => ImageIO.LoadBitmap(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static byte[] CreatePng(int width, int height)
    {
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}
