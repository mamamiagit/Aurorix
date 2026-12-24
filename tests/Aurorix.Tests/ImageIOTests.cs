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
    public void LoadBitmapFromBytes_RejectsNullInput()
    {
        Assert.Throws<ArgumentNullException>(() => ImageIO.LoadBitmap((byte[])null!));
    }
}
