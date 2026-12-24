using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class Bc3ColorQualityTests
{
    [Fact]
    public void EncodeDecode_PrincipalColorGradient_KeepsMeanSquaredRgbErrorLow()
    {
        byte[][] colors =
        {
            new byte[] { 179, 255, 97 },
            new byte[] { 255, 201, 134 },
            new byte[] { 255, 203, 129 },
            new byte[] { 245, 225, 115 },
            new byte[] { 188, 247, 105 },
            new byte[] { 221, 234, 110 },
            new byte[] { 169, 255, 99 },
            new byte[] { 255, 205, 129 },
            new byte[] { 255, 210, 128 },
            new byte[] { 178, 255, 98 },
            new byte[] { 255, 193, 133 },
            new byte[] { 218, 236, 112 },
            new byte[] { 195, 240, 103 },
            new byte[] { 238, 222, 112 },
            new byte[] { 189, 250, 104 },
            new byte[] { 226, 233, 114 }
        };

        byte[] rgba = new byte[16 * 4];
        for (int i = 0; i < colors.Length; i++)
        {
            rgba[i * 4] = colors[i][0];
            rgba[i * 4 + 1] = colors[i][1];
            rgba[i * 4 + 2] = colors[i][2];
            rgba[i * 4 + 3] = 255;
        }

        byte[] encoded = Bc3Codec.Encode(rgba, 4, 4, out _, out _);
        byte[] decoded = Bc3Codec.Decode(encoded, 4, 4);

        long totalSquaredError = 0;
        for (int i = 0; i < colors.Length; i++)
        {
            for (int channel = 0; channel < 3; channel++)
            {
                int difference = colors[i][channel] - decoded[i * 4 + channel];
                totalSquaredError += difference * difference;
            }
        }

        double meanSquaredError = totalSquaredError / (double)(colors.Length * 3);
        Assert.True(meanSquaredError <= 400,
            $"Expected mean squared RGB error <= 400, got {meanSquaredError:F2}.");
    }

    [Fact]
    public void EncodeDecode_PrincipalAxisSearchesAllChannelsWhenLargestVarianceSeedIsOrthogonal()
    {
        byte[] rgba = new byte[16 * 4];
        int pixel = 0;
        foreach (byte red in new byte[] { 88, 168 })
        foreach (byte greenBlue in new byte[] { 98, 158 })
        for (int repeat = 0; repeat < 4; repeat++)
        {
            rgba[pixel * 4] = red;
            rgba[pixel * 4 + 1] = greenBlue;
            rgba[pixel * 4 + 2] = greenBlue;
            rgba[pixel * 4 + 3] = 255;
            pixel++;
        }

        byte[] encoded = Bc3Codec.Encode(rgba, 4, 4, out _, out _);
        byte[] decoded = Bc3Codec.Decode(encoded, 4, 4);

        long totalSquaredError = 0;
        for (int i = 0; i < 16; i++)
        {
            for (int channel = 0; channel < 3; channel++)
            {
                int difference = rgba[i * 4 + channel] - decoded[i * 4 + channel];
                totalSquaredError += difference * difference;
            }
        }

        double meanSquaredError = totalSquaredError / 48.0;
        Assert.True(meanSquaredError <= 1100,
            $"Expected mean squared RGB error <= 1100 for correlated green/blue variation, got {meanSquaredError:F2}.");
    }

    [Fact]
    public void EncodeDecode_SolidColor_PreservesColorWithinRgb565Precision()
    {
        const byte red = 40;
        const byte green = 120;
        const byte blue = 210;
        byte[] rgba = new byte[16 * 4];

        for (int i = 0; i < 16; i++)
        {
            rgba[i * 4] = red;
            rgba[i * 4 + 1] = green;
            rgba[i * 4 + 2] = blue;
            rgba[i * 4 + 3] = 255;
        }

        byte[] encoded = Bc3Codec.Encode(rgba, 4, 4, out _, out _);
        byte[] decoded = Bc3Codec.Decode(encoded, 4, 4);

        Assert.Equal(16, encoded.Length);
        for (int i = 0; i < 16; i++)
        {
            Assert.InRange(Math.Abs(decoded[i * 4] - red), 0, 4);
            Assert.InRange(Math.Abs(decoded[i * 4 + 1] - green), 0, 4);
            Assert.InRange(Math.Abs(decoded[i * 4 + 2] - blue), 0, 7);
            Assert.Equal(255, decoded[i * 4 + 3]);
        }
    }
}
