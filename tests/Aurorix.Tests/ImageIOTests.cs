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
        Assert.True(decoded.GetPixel(4, 3).A > 0);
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
