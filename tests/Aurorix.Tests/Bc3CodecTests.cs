using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class Bc3CodecTests
{
    [Fact]
    public void Encode_OneBlock_ReturnsSixteenBytes()
    {
        byte[] rgba = CreateSolidImage(4, 4, 120, 80, 40, 255);

        byte[] encoded = Bc3Codec.Encode(rgba, 4, 4, out int paddedWidth, out int paddedHeight);

        Assert.Equal(4, paddedWidth);
        Assert.Equal(4, paddedHeight);
        Assert.Equal(16, encoded.Length);
    }

    [Fact]
    public void EncodeDecode_SolidColor_PreservesColorWithinRgb565Precision()
    {
        const byte red = 173;
        const byte green = 91;
        const byte blue = 218;
        byte[] rgba = CreateSolidImage(4, 4, red, green, blue, 255);

        byte[] encoded = Bc3Codec.Encode(rgba, 4, 4, out _, out _);
        byte[] decoded = Bc3Codec.Decode(encoded, 4, 4);

        for (int i = 0; i < decoded.Length; i += 4)
        {
            Assert.InRange(Math.Abs(decoded[i] - red), 0, 8);
            Assert.InRange(Math.Abs(decoded[i + 1] - green), 0, 4);
            Assert.InRange(Math.Abs(decoded[i + 2] - blue), 0, 8);
            Assert.Equal(255, decoded[i + 3]);
        }
    }

    [Fact]
    public void EncodeDecode_AlphaGradient_UsesFullAlphaRange()
    {
        byte[] rgba = new byte[4 * 4 * 4];
        for (int i = 0; i < 16; i++)
        {
            rgba[i * 4] = 100;
            rgba[i * 4 + 1] = 120;
            rgba[i * 4 + 2] = 140;
            rgba[i * 4 + 3] = (byte)(i * 17);
        }

        byte[] encoded = Bc3Codec.Encode(rgba, 4, 4, out _, out _);
        byte[] decoded = Bc3Codec.Decode(encoded, 4, 4);

        Assert.Equal(0, decoded.MinAlpha());
        Assert.Equal(255, decoded.MaxAlpha());
        for (int i = 0; i < 16; i++)
            Assert.InRange(Math.Abs(decoded[i * 4 + 3] - rgba[i * 4 + 3]), 0, 18);
    }

    [Fact]
    public void EncodeDecode_ExplicitStride_PreservesRowsAndCropsPadding()
    {
        const int width = 5;
        const int height = 5;
        const int stride = 8;
        byte[] rgba = new byte[width * height * 4];

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int offset = (y * width + x) * 4;
            rgba[offset] = (byte)(x * 40);
            rgba[offset + 1] = (byte)(y * 40);
            rgba[offset + 2] = 90;
            rgba[offset + 3] = 255;
        }

        byte[] encoded = Bc3Codec.Encode(rgba, width, height, out int paddedWidth, out int paddedHeight, stride);
        byte[] decoded = Bc3Codec.Decode(encoded, width, height, stride);

        Assert.Equal(stride, paddedWidth);
        Assert.Equal(8, paddedHeight);
        Assert.Equal(width * height * 4, decoded.Length);
        Assert.InRange(Math.Abs(decoded[((4 * width) + 4) * 4] - rgba[((4 * width) + 4) * 4]), 0, 8);
    }

    [Fact]
    public void Encode_RejectsNullRgbaBuffer()
    {
        Assert.Throws<ArgumentNullException>(() =>
            Bc3Codec.Encode(null!, 4, 4, out _, out _));
    }

    [Fact]
    public void Decode_RejectsNullBc3Buffer()
    {
        Assert.Throws<ArgumentNullException>(() => Bc3Codec.Decode(null!, 4, 4));
    }

    [Fact]
    public void Encode_RejectsNonPositiveDimensions()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Bc3Codec.Encode(Array.Empty<byte>(), 0, 4, out _, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Bc3Codec.Encode(Array.Empty<byte>(), 4, -1, out _, out _));
    }

    [Fact]
    public void Decode_RejectsNonPositiveDimensions()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Bc3Codec.Decode(Array.Empty<byte>(), 4, 0));
    }

    [Fact]
    public void Encode_RejectsIncorrectRgbaBufferLength()
    {
        Assert.Throws<ArgumentException>(() =>
            Bc3Codec.Encode(new byte[63], 4, 4, out _, out _));
    }

    [Fact]
    public void Decode_RejectsTruncatedBc3Block()
    {
        Assert.Throws<ArgumentException>(() => Bc3Codec.Decode(new byte[15], 4, 4));
    }

    [Fact]
    public void EncodeAndDecode_RejectInvalidStride()
    {
        byte[] rgba = new byte[4 * 4 * 4];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Bc3Codec.Encode(rgba, 4, 4, out _, out _, strideTexels: 3));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Bc3Codec.Decode(new byte[16], 4, 4, strideTexels: 3));
    }

    [Fact]
    public void EncodeAndDecode_RejectNonBlockAlignedStride()
    {
        byte[] rgba = new byte[4 * 4 * 4];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Bc3Codec.Encode(rgba, 4, 4, out _, out _, strideTexels: 6));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Bc3Codec.Decode(new byte[32], 4, 4, strideTexels: 6));
    }

    [Fact]
    public void EncodeAndDecode_RejectDimensionsBeyondAssetFormatLimit()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Bc3Codec.Encode(Array.Empty<byte>(), 8193, 1, out _, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Bc3Codec.Decode(Array.Empty<byte>(), 1, 8193));
    }

    [Fact]
    public void EncodeAndDecode_RejectPaddedStrideBeyondAssetFormatLimit()
    {
        byte[] rgba = new byte[4 * 4 * 4];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Bc3Codec.Encode(rgba, 4, 4, out _, out _, strideTexels: 8196));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Bc3Codec.Decode(new byte[8196 / 4 * 4 / 4 * 16], 4, 4, strideTexels: 8196));
    }

    private static byte[] CreateSolidImage(int width, int height, byte red, byte green, byte blue, byte alpha)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = red;
            pixels[i + 1] = green;
            pixels[i + 2] = blue;
            pixels[i + 3] = alpha;
        }

        return pixels;
    }
}

internal static class Bc3TestPixelExtensions
{
    public static byte MinAlpha(this byte[] rgba)
    {
        byte min = 255;
        for (int i = 3; i < rgba.Length; i += 4)
            min = Math.Min(min, rgba[i]);
        return min;
    }

    public static byte MaxAlpha(this byte[] rgba)
    {
        byte max = 0;
        for (int i = 3; i < rgba.Length; i += 4)
            max = Math.Max(max, rgba[i]);
        return max;
    }
}
