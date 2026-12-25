using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class Bc3AlphaDecodeTests
{
    [Fact]
    public void Decode_SixAlphaMode_UsesInterpolatedValuesAndExplicitEndpoints()
    {
        byte[] block = new byte[16];
        block[0] = 20;
        block[1] = 220;

        // Alpha indices 2 through 7 exercise all six entries unique to six-alpha mode.
        ulong indices = 0;
        for (int i = 0; i < 6; i++)
            indices |= (ulong)(i + 2) << (i * 3);

        for (int i = 0; i < 6; i++)
            block[2 + i] = (byte)(indices >> (i * 8));

        byte[] decoded = Bc3Codec.Decode(block, 4, 4);

        byte[] expected = { 60, 100, 140, 180, 0, 255 };
        for (int i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], decoded[i * 4 + 3]);
    }
}
