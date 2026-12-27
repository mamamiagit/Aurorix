using System.Threading.Tasks;

namespace AuroraAssetTool.AssetFormat;

/// <summary>
/// A minimal, self-contained BC3 (DXT5) encoder/decoder. Written from scratch so this project
/// has zero external NuGet dependencies for image compression - no third-party API to drift
/// out from under us. Its encoder uses principal-axis endpoint selection with nearest-palette
/// assignment rather than exhaustive search. It produces valid, spec-compliant BC3 data that
/// any BC3 decoder (including the Xbox 360's GPU) can read.
/// </summary>
public static class Bc3Codec
{
    private const int MaxDimension = 8192;
    /// <summary>
    /// Compresses RGBA8 pixel data (top-left origin, row-major, 4 bytes/pixel) into BC3.
    /// Width/height are padded up to a multiple of 4 internally (BC3 works in 4x4 blocks);
    /// the returned byte count reflects the padded dimensions.
    /// <paramref name="strideTexels"/> optionally overrides the padded row width (must be a
    /// multiple of 4, and &gt;= width) - used to pad each row out to the GPU's declared texture
    /// pitch (see AssetFile.ComputeStorageStride) rather than just the nearest 4-texel block
    /// boundary, so the stored bytes actually match the row stride the header promises.
    /// </summary>
    public static byte[] Encode(byte[] rgba, int width, int height, out int paddedWidth, out int paddedHeight, int? strideTexels = null)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        var dimensions = ValidateDimensions(width, height, strideTexels);
        paddedWidth = dimensions.PaddedWidth;
        paddedHeight = dimensions.PaddedHeight;
        int expectedRgbaLength = dimensions.RgbaLength;
        if (rgba.Length != expectedRgbaLength)
            throw new ArgumentException(
                $"RGBA input must contain exactly {expectedRgbaLength} bytes for a {width}x{height} image.",
                nameof(rgba));

        byte[] padded = PadToBlockSize(rgba, width, height, paddedWidth, paddedHeight);

        int blocksX = paddedWidth / 4;
        int blocksY = paddedHeight / 4;
        int workingPaddedWidth = paddedWidth;
        byte[] output = new byte[blocksX * blocksY * 16]; // 16 bytes per BC3 block

        void EncodeBlockRow(int by)
        {
            // Each worker owns its scratch block and writes to a disjoint output row.
            var block = new (byte r, byte g, byte b, byte a)[16];
            for (int bx = 0; bx < blocksX; bx++)
            {
                ReadBlock(padded, workingPaddedWidth, bx * 4, by * 4, block);

                int outOffset = (by * blocksX + bx) * 16;
                EncodeAlphaBlock(block, output, outOffset);
                EncodeColorBlock(block, output, outOffset + 8);
            }
        }

        // Avoid scheduling overhead for small artwork. Larger screenshots use multiple cores,
        // while each block follows the same deterministic BC3 encoding path.
        if ((long)blocksX * blocksY >= 1024 && Environment.ProcessorCount > 1)
        {
            Parallel.For(
                0,
                blocksY,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 8),
                },
                EncodeBlockRow);
        }
        else
        {
            for (int by = 0; by < blocksY; by++)
                EncodeBlockRow(by);
        }

        return output;
    }

    /// <summary>
    /// Decompresses BC3 data back to RGBA8 pixel data at the requested (unpadded) dimensions.
    /// <paramref name="strideTexels"/> must match whatever value was passed to Encode when this
    /// data was written (see AssetFile.ComputeStorageStride) - otherwise every row after the
    /// first is read starting at the wrong byte offset, producing diagonal shearing.
    /// </summary>
    public static byte[] Decode(byte[] bc3Data, int width, int height, int? strideTexels = null)
    {
        ArgumentNullException.ThrowIfNull(bc3Data);
        var dimensions = ValidateDimensions(width, height, strideTexels);
        int paddedWidth = dimensions.PaddedWidth;
        int paddedHeight = dimensions.PaddedHeight;
        int blocksX = paddedWidth / 4;
        int blocksY = paddedHeight / 4;
        int requiredBc3Length;
        try
        {
            requiredBc3Length = checked(blocksX * blocksY * 16);
        }
        catch (OverflowException)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "The requested BC3 image dimensions are too large.");
        }

        if (bc3Data.Length < requiredBc3Length)
            throw new ArgumentException(
                $"BC3 input is truncated. Expected at least {requiredBc3Length} bytes, found {bc3Data.Length}.",
                nameof(bc3Data));

        byte[] padded = new byte[checked(paddedWidth * paddedHeight * 4)];
        var block = new (byte r, byte g, byte b, byte a)[16];

        for (int by = 0; by < blocksY; by++)
        {
            for (int bx = 0; bx < blocksX; bx++)
            {
                int inOffset = (by * blocksX + bx) * 16;
                DecodeAlphaBlock(bc3Data, inOffset, block);
                DecodeColorBlock(bc3Data, inOffset + 8, block);
                WriteBlock(padded, paddedWidth, bx * 4, by * 4, block);
            }
        }

        if (paddedWidth == width && paddedHeight == height)
            return padded;

        // Crop back down to the requested size
        byte[] result = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            Buffer.BlockCopy(padded, (y * paddedWidth) * 4, result, (y * width) * 4, width * 4);
        return result;
    }

    private static (int PaddedWidth, int PaddedHeight, int RgbaLength) ValidateDimensions(
        int width, int height, int? strideTexels)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Image width must be positive.");
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height), "Image height must be positive.");
        if (width > MaxDimension)
            throw new ArgumentOutOfRangeException(nameof(width), $"Image width cannot exceed {MaxDimension} pixels.");
        if (height > MaxDimension)
            throw new ArgumentOutOfRangeException(nameof(height), $"Image height cannot exceed {MaxDimension} pixels.");

        try
        {
            int minimumPaddedWidth = checked((width + 3) / 4 * 4);
            int paddedWidth = strideTexels ?? minimumPaddedWidth;
            int paddedHeight = checked((height + 3) / 4 * 4);
            if (paddedWidth > MaxDimension || paddedHeight > MaxDimension)
                throw new ArgumentOutOfRangeException(
                    nameof(strideTexels), $"Padded image dimensions cannot exceed {MaxDimension} pixels.");
            if (paddedWidth < width || paddedWidth % 4 != 0)
                throw new ArgumentOutOfRangeException(
                    nameof(strideTexels), "Stride must be a multiple of four texels and at least the image width.");

            int rgbaLength = checked(width * height * 4);
            _ = checked(paddedWidth * paddedHeight * 4);
            return (paddedWidth, paddedHeight, rgbaLength);
        }
        catch (OverflowException)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "The requested image dimensions are too large.");
        }
    }

    // --- block helpers ---

    private static byte[] PadToBlockSize(byte[] rgba, int width, int height, int paddedWidth, int paddedHeight)
    {
        if (width == paddedWidth && height == paddedHeight) return rgba;

        byte[] result = new byte[paddedWidth * paddedHeight * 4];
        for (int y = 0; y < paddedHeight; y++)
        {
            int srcY = Math.Min(y, height - 1);
            for (int x = 0; x < paddedWidth; x++)
            {
                int srcX = Math.Min(x, width - 1);
                int srcIdx = (srcY * width + srcX) * 4;
                int dstIdx = (y * paddedWidth + x) * 4;
                result[dstIdx + 0] = rgba[srcIdx + 0];
                result[dstIdx + 1] = rgba[srcIdx + 1];
                result[dstIdx + 2] = rgba[srcIdx + 2];
                result[dstIdx + 3] = rgba[srcIdx + 3];
            }
        }
        return result;
    }

    private static void ReadBlock(byte[] rgba, int stride, int x0, int y0, (byte r, byte g, byte b, byte a)[] block)
    {
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                int idx = ((y0 + y) * stride + (x0 + x)) * 4;
                block[y * 4 + x] = (rgba[idx], rgba[idx + 1], rgba[idx + 2], rgba[idx + 3]);
            }
        }
    }

    private static void WriteBlock(byte[] rgba, int stride, int x0, int y0, (byte r, byte g, byte b, byte a)[] block)
    {
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                int idx = ((y0 + y) * stride + (x0 + x)) * 4;
                var (r, g, b, a) = block[y * 4 + x];
                rgba[idx] = r; rgba[idx + 1] = g; rgba[idx + 2] = b; rgba[idx + 3] = a;
            }
        }
    }

    // --- alpha channel: 8 bytes, interpolated 8-value palette ---

    private static void EncodeAlphaBlock((byte r, byte g, byte b, byte a)[] block, byte[] output, int offset)
    {
        byte a0 = 0, a1 = 255;
        foreach (var p in block) { if (p.a > a0) a0 = p.a; if (p.a < a1) a1 = p.a; }

        output[offset] = a0;
        output[offset + 1] = a1;

        Span<byte> palette = stackalloc byte[8];
        palette[0] = a0;
        palette[1] = a1;
        for (int i = 1; i <= 6; i++)
            palette[1 + i] = (byte)(((7 - i) * a0 + i * a1) / 7);

        ulong indices = 0;
        for (int i = 0; i < 16; i++)
        {
            byte value = block[i].a;
            int best = 0;
            int bestDist = int.MaxValue;
            for (int p = 0; p < 8; p++)
            {
                int dist = Math.Abs(value - palette[p]);
                if (dist < bestDist) { bestDist = dist; best = p; }
            }
            indices |= (ulong)best << (i * 3);
        }

        for (int i = 0; i < 6; i++)
            output[offset + 2 + i] = (byte)(indices >> (i * 8));
    }

    private static void DecodeAlphaBlock(byte[] data, int offset, (byte r, byte g, byte b, byte a)[] block)
    {
        byte a0 = data[offset];
        byte a1 = data[offset + 1];

        Span<byte> palette = stackalloc byte[8];
        palette[0] = a0;
        palette[1] = a1;

        if (a0 > a1)
        {
            // Eight-alpha mode: six interpolated values between the endpoints.
            for (int i = 1; i <= 6; i++)
                palette[1 + i] = (byte)(((7 - i) * a0 + i * a1) / 7);
        }
        else
        {
            // Six-alpha mode: four interpolated values plus explicit 0 and 255 entries.
            for (int i = 1; i <= 4; i++)
                palette[1 + i] = (byte)(((5 - i) * a0 + i * a1) / 5);

            palette[6] = 0;
            palette[7] = 255;
        }

        ulong indices = 0;
        for (int i = 0; i < 6; i++)
            indices |= (ulong)data[offset + 2 + i] << (i * 8);

        for (int i = 0; i < 16; i++)
        {
            int idx = (int)((indices >> (i * 3)) & 0x7);
            block[i].a = palette[idx];
        }
    }

    // --- color channel: 8 bytes, RGB565 endpoints + interpolated 4-value palette ---

    private static ushort ToRgb565(byte r, byte g, byte b) =>
        (ushort)(((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3));

    private static (byte r, byte g, byte b) FromRgb565(ushort c)
    {
        int r5 = (c >> 11) & 0x1F;
        int g6 = (c >> 5) & 0x3F;
        int b5 = c & 0x1F;
        byte r = (byte)((r5 << 3) | (r5 >> 2));
        byte g = (byte)((g6 << 2) | (g6 >> 4));
        byte b = (byte)((b5 << 3) | (b5 >> 2));
        return (r, g, b);
    }

    private static void EncodeColorBlock((byte r, byte g, byte b, byte a)[] block, byte[] output, int offset)
    {
        // Select endpoints along the block's principal color axis. Luminance-only
        // extrema can miss the dominant color variation when RGB channels move in
        // different directions (for example, a yellow-green gradient).
        double meanR = 0, meanG = 0, meanB = 0;
        foreach (var p in block)
        {
            meanR += p.r;
            meanG += p.g;
            meanB += p.b;
        }

        meanR /= 16;
        meanG /= 16;
        meanB /= 16;

        double rr = 0, rg = 0, rb = 0, gg = 0, gb = 0, bb = 0;
        foreach (var p in block)
        {
            double r = p.r - meanR;
            double g = p.g - meanG;
            double b = p.b - meanB;
            rr += r * r;
            rg += r * g;
            rb += r * b;
            gg += g * g;
            gb += g * b;
            bb += b * b;
        }

        // A single seed can be orthogonal to the true principal axis even when
        // its channel has the largest individual variance. Try all three basis
        // vectors and keep the converged direction with the largest Rayleigh quotient.
        double axisR = 1, axisG = 0, axisB = 0;
        double bestEigenvalue = double.NegativeInfinity;
        for (int seed = 0; seed < 3; seed++)
        {
            double candidateR = seed == 0 ? 1 : 0;
            double candidateG = seed == 1 ? 1 : 0;
            double candidateB = seed == 2 ? 1 : 0;

            for (int iteration = 0; iteration < 12; iteration++)
            {
                double nextR = rr * candidateR + rg * candidateG + rb * candidateB;
                double nextG = rg * candidateR + gg * candidateG + gb * candidateB;
                double nextB = rb * candidateR + gb * candidateG + bb * candidateB;
                double length = Math.Sqrt(nextR * nextR + nextG * nextG + nextB * nextB);
                if (length < 1e-12)
                    break;

                candidateR = nextR / length;
                candidateG = nextG / length;
                candidateB = nextB / length;
            }

            double eigenvalue =
                candidateR * (rr * candidateR + rg * candidateG + rb * candidateB) +
                candidateG * (rg * candidateR + gg * candidateG + gb * candidateB) +
                candidateB * (rb * candidateR + gb * candidateG + bb * candidateB);
            if (eigenvalue > bestEigenvalue)
            {
                bestEigenvalue = eigenvalue;
                axisR = candidateR;
                axisG = candidateG;
                axisB = candidateB;
            }
        }

        double minProjection = double.PositiveInfinity;
        double maxProjection = double.NegativeInfinity;
        (byte r, byte g, byte b) cMin = (0, 0, 0), cMax = (0, 0, 0);
        foreach (var p in block)
        {
            double projection = (p.r - meanR) * axisR
                + (p.g - meanG) * axisG
                + (p.b - meanB) * axisB;
            if (projection < minProjection)
            {
                minProjection = projection;
                cMin = (p.r, p.g, p.b);
            }
            if (projection > maxProjection)
            {
                maxProjection = projection;
                cMax = (p.r, p.g, p.b);
            }
        }

        ushort c0 = ToRgb565(cMax.r, cMax.g, cMax.b);
        ushort c1 = ToRgb565(cMin.r, cMin.g, cMin.b);

        // BC3 color blocks always use 4-color interpolation, whatever the endpoint order (the
        // "c0 > c1" rule only applies to DXT1). Keep c0 >= c1 anyway so any reader treats the
        // block the same way - but by SWAPPING the two endpoints, never by altering one. The
        // old code nudged/overwrote an endpoint whenever c0 < c1, which threw away the real
        // second color of the block (e.g. bright green next to dark red came out all green).
        // Indices are computed below from the final endpoints, so a swap needs no remapping.
        if (c0 < c1) (c0, c1) = (c1, c0);

        output[offset] = (byte)(c0 & 0xFF);
        output[offset + 1] = (byte)(c0 >> 8);
        output[offset + 2] = (byte)(c1 & 0xFF);
        output[offset + 3] = (byte)(c1 >> 8);

        var (r0, g0, b0) = FromRgb565(c0);
        var (r1, g1, b1) = FromRgb565(c1);
        var palette = new (int r, int g, int b)[4];
        palette[0] = (r0, g0, b0);
        palette[1] = (r1, g1, b1);
        palette[2] = ((2 * r0 + r1) / 3, (2 * g0 + g1) / 3, (2 * b0 + b1) / 3);
        palette[3] = ((r0 + 2 * r1) / 3, (g0 + 2 * g1) / 3, (b0 + 2 * b1) / 3);

        uint indices = 0;
        for (int i = 0; i < 16; i++)
        {
            var p = block[i];
            int best = 0, bestDist = int.MaxValue;
            for (int k = 0; k < 4; k++)
            {
                int dr = p.r - palette[k].r, dg = p.g - palette[k].g, db = p.b - palette[k].b;
                int dist = dr * dr + dg * dg + db * db;
                if (dist < bestDist) { bestDist = dist; best = k; }
            }
            indices |= (uint)best << (i * 2);
        }

        output[offset + 4] = (byte)(indices & 0xFF);
        output[offset + 5] = (byte)((indices >> 8) & 0xFF);
        output[offset + 6] = (byte)((indices >> 16) & 0xFF);
        output[offset + 7] = (byte)((indices >> 24) & 0xFF);
    }

    private static void DecodeColorBlock(byte[] data, int offset, (byte r, byte g, byte b, byte a)[] block)
    {
        ushort c0 = (ushort)(data[offset] | (data[offset + 1] << 8));
        ushort c1 = (ushort)(data[offset + 2] | (data[offset + 3] << 8));

        var (r0, g0, b0) = FromRgb565(c0);
        var (r1, g1, b1) = FromRgb565(c1);
        var palette = new (byte r, byte g, byte b)[4];
        palette[0] = (r0, g0, b0);
        palette[1] = (r1, g1, b1);
        palette[2] = ((byte)((2 * r0 + r1) / 3), (byte)((2 * g0 + g1) / 3), (byte)((2 * b0 + b1) / 3));
        palette[3] = ((byte)((r0 + 2 * r1) / 3), (byte)((g0 + 2 * g1) / 3), (byte)((b0 + 2 * b1) / 3));

        uint indices = (uint)(data[offset + 4] | (data[offset + 5] << 8) | (data[offset + 6] << 16) | (data[offset + 7] << 24));

        for (int i = 0; i < 16; i++)
        {
            int idx = (int)((indices >> (i * 2)) & 0x3);
            var (r, g, b) = palette[idx];
            block[i].r = r; block[i].g = g; block[i].b = b;
        }
    }
}
