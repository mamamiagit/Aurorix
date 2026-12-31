using System.Drawing;
using System.Buffers.Binary;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class AssetFilePersistenceTests : IDisposable
{
    private readonly string _assetPath =
        Path.Combine(Path.GetTempPath(), $"aurorix-asset-{Guid.NewGuid():N}.asset");

    public void Dispose()
    {
        try
        {
            if (File.Exists(_assetPath))
                File.Delete(_assetPath);

            string directory = Path.GetDirectoryName(_assetPath)!;
            string fileName = Path.GetFileName(_assetPath);
            foreach (string temporaryPath in Directory.GetFiles(directory, fileName + ".*.tmp"))
                File.Delete(temporaryPath);
        }
        catch
        {
            // Best-effort cleanup for the temporary asset file.
        }
    }

    [Fact]
    public void SaveAndLoad_UncompressedImage_RoundTripsPixelsAndPaddedRows()
    {
        using var source = new Bitmap(3, 2);
        source.SetPixel(0, 0, Color.Red);
        source.SetPixel(1, 0, Color.Lime);
        source.SetPixel(2, 0, Color.Blue);
        source.SetPixel(0, 1, Color.Yellow);
        source.SetPixel(1, 1, Color.Magenta);
        source.SetPixel(2, 1, Color.Cyan);

        var asset = AssetFile.CreateNew();
        asset.ReplaceImage(AssetType.Boxart, source, useCompression: false);
        asset.Save(_assetPath);

        var loaded = AssetFile.Load(_assetPath);
        using var decoded = loaded.GetImage(AssetType.Boxart);

        Assert.NotNull(decoded);
        for (int y = 0; y < source.Height; y++)
        for (int x = 0; x < source.Width; x++)
            Assert.Equal(source.GetPixel(x, y).ToArgb(), decoded!.GetPixel(x, y).ToArgb());
    }

    [Fact]
    public void SaveAndLoad_AllTwentyScreenshotSlots_RoundTripsEveryImage()
    {
        var asset = AssetFile.CreateNew();
        var expectedColors = new Color[20];

        for (int index = 0; index < 20; index++)
        {
            expectedColors[index] = Color.FromArgb(255, 20 + index, 80 + index, 140 + index);
            using var source = new Bitmap(32, 32);
            using (Graphics graphics = Graphics.FromImage(source))
                graphics.Clear(expectedColors[index]);

            AssetType slot = (AssetType)(1u << (5 + index));
            asset.ReplaceImage(slot, source, useCompression: false);
        }

        asset.Save(_assetPath);
        var reopened = AssetFile.Load(_assetPath);

        Assert.False(reopened.HadDamage);
        for (int index = 0; index < 20; index++)
        {
            AssetType slot = (AssetType)(1u << (5 + index));
            Assert.True(reopened.HasImage(slot), $"Screenshot {index + 1} was missing after reopening the asset.");

            using var decoded = reopened.GetImage(slot);
            Assert.NotNull(decoded);
            Assert.Equal(expectedColors[index].ToArgb(), decoded!.GetPixel(16, 16).ToArgb());
        }
    }

    [Fact]
    public void CompactScreenshots_PacksSparseSlotsInOrderAndPreservesImages()
    {
        var asset = AssetFile.CreateNew();
        using var first = new Bitmap(16, 16);
        using var second = new Bitmap(16, 16);
        using (Graphics graphics = Graphics.FromImage(first))
            graphics.Clear(Color.Crimson);
        using (Graphics graphics = Graphics.FromImage(second))
            graphics.Clear(Color.CornflowerBlue);

        asset.ReplaceImage((AssetType)(1u << 12), first, useCompression: false);  // Screenshot 8
        asset.ReplaceImage((AssetType)(1u << 22), second, useCompression: false); // Screenshot 18
        asset.CompactScreenshots();
        asset.Save(_assetPath);

        var reopened = AssetFile.Load(_assetPath);
        using var compactedFirst = reopened.GetImage((AssetType)(1u << 5));
        using var compactedSecond = reopened.GetImage((AssetType)(1u << 6));

        Assert.NotNull(compactedFirst);
        Assert.NotNull(compactedSecond);
        Assert.Equal(Color.Crimson.ToArgb(), compactedFirst!.GetPixel(8, 8).ToArgb());
        Assert.Equal(Color.CornflowerBlue.ToArgb(), compactedSecond!.GetPixel(8, 8).ToArgb());
        Assert.False(reopened.HasImage((AssetType)(1u << 12)));
        Assert.False(reopened.HasImage((AssetType)(1u << 22)));
    }

    [Fact]
    public void CopyImageFrom_AndMoveScreenshot_PreserveUncompressedTextureSwizzle()
    {
        string path = Path.Combine(Path.GetTempPath(), $"aurorix-swizzle-copy-{Guid.NewGuid():N}.asset");
        using var sourceImage = new Bitmap(3, 2);
        sourceImage.SetPixel(0, 0, Color.FromArgb(0x80, 0x11, 0x22, 0x33));
        var source = AssetFile.CreateNew();
        source.ReplaceImage((AssetType)(1u << 5), sourceImage, useCompression: false);

        var target = AssetFile.CreateNew();
        target.CopyImageFrom(source, (AssetType)(1u << 5));
        target.MoveScreenshot(1, 2);
        target.Save(path);

        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            const int screenshot2EntryOffset = 0x14 + 6 * 0x40;
            uint textureFetchConstant = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(screenshot2EntryOffset + 0x28, 4));
            uint textureFormatAndEndian = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(screenshot2EntryOffset + 0x2C, 4));
            uint textureDimensions = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(screenshot2EntryOffset + 0x30, 4));
            uint swizzle = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(screenshot2EntryOffset + 0x34, 4));

            Assert.Equal((2u << 22) | 2u, textureFetchConstant); // 64-texel pitch, texture fetch constant type 2.
            Assert.Equal(((uint)TextureEndian.Endian8In32 << 6) | (uint)TextureFormat.Rgba8, textureFormatAndEndian);
            Assert.Equal((1u << 13) | 2u, textureDimensions); // 3x2 texture, stored as value minus one.
            Assert.Equal(AssetPackEntry.BgraSwizzle, swizzle);

            uint imageDataIndex = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(screenshot2EntryOffset, 4));
            Assert.Equal(new byte[] { 0x80, 0x11, 0x22, 0x33 }, bytes.AsSpan(2048 + (int)imageDataIndex, 4).ToArray());

            var reopened = AssetFile.Load(path);
            Assert.False(reopened.HasImage((AssetType)(1u << 5)));
            using Bitmap? decoded = reopened.GetImage((AssetType)(1u << 6));
            Assert.NotNull(decoded);
            Assert.Equal(Color.FromArgb(0x80, 0x11, 0x22, 0x33).ToArgb(), decoded!.GetPixel(0, 0).ToArgb());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void CopyImageFrom_ReplacesOnlyRequestedSlot_AndKeepsFollowingImageDataValid()
    {
        using var oldBoxart = new Bitmap(2, 2);
        oldBoxart.SetPixel(0, 0, Color.Red);
        using var banner = new Bitmap(1, 1);
        banner.SetPixel(0, 0, Color.Lime);
        using var newBoxart = new Bitmap(3, 1);
        newBoxart.SetPixel(0, 0, Color.Blue);

        var target = AssetFile.CreateNew();
        target.ReplaceImage(AssetType.Boxart, oldBoxart, useCompression: false);
        target.ReplaceImage(AssetType.Banner, banner, useCompression: false);

        var source = AssetFile.CreateNew();
        source.ReplaceImage(AssetType.Boxart, newBoxart, useCompression: false);

        target.CopyImageFrom(source, AssetType.Boxart);
        target.Save(_assetPath);

        var loaded = AssetFile.Load(_assetPath);
        using var copiedBoxart = loaded.GetImage(AssetType.Boxart);
        using var preservedBanner = loaded.GetImage(AssetType.Banner);

        Assert.NotNull(copiedBoxart);
        Assert.NotNull(preservedBanner);
        Assert.Equal(Color.Blue.ToArgb(), copiedBoxart!.GetPixel(0, 0).ToArgb());
        Assert.Equal(Color.Lime.ToArgb(), preservedBanner!.GetPixel(0, 0).ToArgb());
    }

    [Fact]
    public void Save_WhenDestinationIsLocked_PreservesOriginalAndRemovesTemporaryFile()
    {
        var initial = AssetFile.CreateNew();
        initial.Save(_assetPath);
        byte[] originalBytes = File.ReadAllBytes(_assetPath);

        var updated = AssetFile.Load(_assetPath);
        using var replacement = new Bitmap(2, 2);
        replacement.SetPixel(0, 0, Color.OrangeRed);
        updated.ReplaceImage(AssetType.Icon, replacement, useCompression: false);

        using (var lockedFile = new FileStream(
            _assetPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Exception? saveError = Record.Exception(() => updated.Save(_assetPath));
            Assert.NotNull(saveError);
            Assert.True(
                saveError is IOException or UnauthorizedAccessException,
                $"Expected a file-system access error, got {saveError.GetType().Name}.");
        }

        Assert.Equal(originalBytes, File.ReadAllBytes(_assetPath));
        string directory = Path.GetDirectoryName(_assetPath)!;
        string fileName = Path.GetFileName(_assetPath);
        Assert.Empty(Directory.GetFiles(directory, fileName + ".*.tmp"));
    }

    [Fact]
    public void Save_WhenTemporaryWriteIsInterrupted_PreservesOriginalAndRemovesTemporaryFile()
    {
        var initial = AssetFile.CreateNew();
        initial.Save(_assetPath);
        byte[] originalBytes = File.ReadAllBytes(_assetPath);
        var updated = AssetFile.Load(_assetPath);

        var error = Assert.Throws<IOException>(() => updated.Save(_assetPath, temporaryPath =>
        {
            File.WriteAllBytes(temporaryPath, new byte[] { 0x52, 0x58, 0x45 });
            throw new IOException("Simulated interrupted write.");
        }));

        Assert.Contains("interrupted", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(originalBytes, File.ReadAllBytes(_assetPath));
        string directory = Path.GetDirectoryName(_assetPath)!;
        string fileName = Path.GetFileName(_assetPath);
        Assert.Empty(Directory.GetFiles(directory, fileName + ".*.tmp"));
    }

    [Fact]
    public void Save_WhenPromotionIsDenied_PreservesOriginalAndRemovesTemporaryFile()
    {
        var initial = AssetFile.CreateNew();
        initial.Save(_assetPath);
        byte[] originalBytes = File.ReadAllBytes(_assetPath);
        var updated = AssetFile.Load(_assetPath);

        var error = Assert.Throws<UnauthorizedAccessException>(() =>
            updated.Save(
                _assetPath,
                temporaryPath => File.WriteAllBytes(temporaryPath, new byte[] { 0x52, 0x58, 0x45 }),
                (_, _) => throw new UnauthorizedAccessException("Simulated destination permission denial.")));

        Assert.Contains("permission denial", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(originalBytes, File.ReadAllBytes(_assetPath));
        string directory = Path.GetDirectoryName(_assetPath)!;
        string fileName = Path.GetFileName(_assetPath);
        Assert.Empty(Directory.GetFiles(directory, fileName + ".*.tmp"));
    }

    [Fact]
    public void Save_WhenDestinationDirectoryIsUnavailable_PreservesExistingDirectoryAndCleansTemporaryFile()
    {
        string destinationDirectory = Path.Combine(
            Path.GetTempPath(), $"aurorix-asset-destination-{Guid.NewGuid():N}");
        Directory.CreateDirectory(destinationDirectory);

        try
        {
            var asset = AssetFile.CreateNew();
            Exception? error = Record.Exception(() => asset.Save(destinationDirectory));

            Assert.NotNull(error);
            Assert.True(error is IOException or UnauthorizedAccessException,
                $"Expected a destination access error, got {error.GetType().Name}.");
            Assert.True(Directory.Exists(destinationDirectory));
            Assert.Empty(Directory.GetFiles(
                Path.GetDirectoryName(destinationDirectory)!,
                Path.GetFileName(destinationDirectory) + ".*.tmp"));
        }
        finally
        {
            if (Directory.Exists(destinationDirectory))
                Directory.Delete(destinationDirectory, recursive: true);
        }
    }

    [Fact]
    public void Save_WhenChildProcessTerminatesBeforePromotion_PreservesOriginalAndLeavesUnpromotedTemporaryFile()
    {
        var original = AssetFile.CreateNew();
        original.Save(_assetPath);
        byte[] originalBytes = File.ReadAllBytes(_assetPath);

        int exitCode = CrashHarnessRunner.Run("--crash-asset-write", _assetPath);

        Assert.NotEqual(0, exitCode);
        Assert.Equal(originalBytes, File.ReadAllBytes(_assetPath));

        string directory = Path.GetDirectoryName(_assetPath)!;
        string fileName = Path.GetFileName(_assetPath);
        string temporaryPath = Assert.Single(Directory.GetFiles(directory, fileName + ".*.tmp"));
        Assert.Equal(
            new byte[] { 0x41, 0x55, 0x52, 0x4F, 0x52, 0x49, 0x58 },
            File.ReadAllBytes(temporaryPath));

        File.SetLastWriteTimeUtc(temporaryPath, DateTime.UtcNow.AddDays(-8));

        var reopened = AssetFile.Load(_assetPath);
        Assert.False(reopened.HadDamage);
        Assert.Empty(Directory.GetFiles(directory, fileName + ".*.tmp"));
    }

    [Fact]
    public void Load_DoesNotDeleteRecentlyWrittenTemporaryFile()
    {
        var asset = AssetFile.CreateNew();
        asset.Save(_assetPath);

        string temporaryPath = _assetPath + $".{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(temporaryPath, new byte[] { 0x41, 0x55, 0x52, 0x4F });

        var loaded = AssetFile.Load(_assetPath);

        Assert.False(loaded.HadDamage);
        Assert.True(File.Exists(temporaryPath));
    }

    [Fact]
    public void LoadOrCreate_RejectsUnsupportedVersionWithoutTreatingFileAsDamage()
    {
        byte[] header = new byte[2048];
        header[0] = 0x52;
        header[1] = 0x58;
        header[2] = 0x45;
        header[3] = 0x41;
        header[7] = 0x02;
        File.WriteAllBytes(_assetPath, header);

        bool wasDamaged = false;
        Assert.Throws<NotSupportedException>(() =>
            AssetFile.LoadOrCreate(_assetPath, out wasDamaged));

        Assert.False(wasDamaged);
        using var verifyStream = File.OpenRead(_assetPath);
        byte[] actualHeader = new byte[2048];
        verifyStream.ReadExactly(actualHeader);
        Assert.Equal(header, actualHeader);
        Assert.Equal(2048L, verifyStream.Length);
    }

    [Fact]
    public void LoadOrCreate_RejectsOversizedImageDataLengthWithoutTreatingFileAsDamage()
    {
        byte[] header = new byte[2048];
        header[0] = 0x52;
        header[1] = 0x58;
        header[2] = 0x45;
        header[3] = 0x41;
        header[7] = 0x01;
        BinaryPrimitives.WriteUInt32BigEndian(
            header.AsSpan(8, 4), (uint)AssetFile.MaxImageDataLength + 1);
        using (var stream = new FileStream(_assetPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            // Create a sparse file with a physically oversized payload. The reader must reject
            // the header before trying to allocate or read that payload.
            stream.SetLength(2048L + AssetFile.MaxImageDataLength + 1);
            stream.Write(header);
        }

        bool wasDamaged = true;
        Assert.Throws<NotSupportedException>(() => AssetFile.LoadOrCreate(_assetPath, out wasDamaged));

        Assert.False(wasDamaged);
        using var verifyStream = File.OpenRead(_assetPath);
        byte[] actualHeader = new byte[2048];
        verifyStream.ReadExactly(actualHeader);
        Assert.Equal(header, actualHeader);
        Assert.Equal(2048L + AssetFile.MaxImageDataLength + 1, verifyStream.Length);
    }

    [Fact]
    public void Load_AcceptsImageDataExactlyAtTheMaximumLength()
    {
        byte[] header = new byte[2048];
        header[0] = 0x52;
        header[1] = 0x58;
        header[2] = 0x45;
        header[3] = 0x41;
        header[7] = 0x01;
        BinaryPrimitives.WriteUInt32BigEndian(
            header.AsSpan(8, 4), (uint)AssetFile.MaxImageDataLength);

        // SetLength creates a sparse file, avoiding a 512 MiB test fixture on disk.
        using (var stream = new FileStream(_assetPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.SetLength(2048L + AssetFile.MaxImageDataLength);
            stream.Position = 0;
            stream.Write(header);
        }

        var loaded = AssetFile.Load(_assetPath);

        Assert.False(loaded.HadDamage);
    }

    [Fact]
    public void LoadOrCreatePreservingExisting_RejectsDamagedFileWithoutChangingIt()
    {
        byte[] original = new byte[2048];
        File.WriteAllBytes(_assetPath, original);

        var exception = Assert.Throws<InvalidDataException>(() =>
            AssetFile.LoadOrCreatePreservingExisting(_assetPath));

        Assert.Contains("unrelated artwork could be lost", exception.Message);
        Assert.Equal(original, File.ReadAllBytes(_assetPath));
    }

    [Fact]
    public void LoadOrCreatePreservingExisting_CreatesMissingFileInMemory()
    {
        var asset = AssetFile.LoadOrCreatePreservingExisting(_assetPath);

        Assert.False(File.Exists(_assetPath));
        Assert.False(asset.HasImage(AssetType.Icon));
    }

    [Fact]
    public void AssetSlots_RejectCombinedFlags()
    {
        var asset = AssetFile.CreateNew();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            asset.HasImage(AssetType.Icon | AssetType.Banner));
    }

    [Fact]
    public void LoadAndSave_PreservesOpaqueHeaderAndSlotBytes()
    {
        byte[] original = CreateOpaqueAssetFixture(populatedSlots: 1);
        File.WriteAllBytes(_assetPath, original);

        var loaded = AssetFile.Load(_assetPath);
        loaded.Save(_assetPath);

        Assert.Equal(original, File.ReadAllBytes(_assetPath));
    }

    [Fact]
    public void ReplaceImage_PreservesOtherSlotsOpaqueHeaderBytesAndReservedHeader()
    {
        byte[] original = CreateOpaqueAssetFixture(populatedSlots: 2);
        File.WriteAllBytes(_assetPath, original);

        var asset = AssetFile.Load(_assetPath);
        using var replacement = new Bitmap(1, 1);
        replacement.SetPixel(0, 0, Color.Crimson);
        asset.ReplaceImage(AssetType.Icon, replacement, useCompression: false);
        asset.Save(_assetPath);

        byte[] saved = File.ReadAllBytes(_assetPath);
        const int bannerEntryOffset = 0x14 + AssetPackEntry.EntrySize;
        const int reservedHeaderOffset = 0x14 + 25 * AssetPackEntry.EntrySize;

        // The banner's data offset is expected to move when the icon is replaced. Its
        // extendedInfo and complete texture header must otherwise remain byte-for-byte intact.
        Assert.Equal(
            original.AsSpan(bannerEntryOffset + 4, AssetPackEntry.EntrySize - 4).ToArray(),
            saved.AsSpan(bannerEntryOffset + 4, AssetPackEntry.EntrySize - 4).ToArray());
        Assert.Equal(
            original.AsSpan(reservedHeaderOffset, 2048 - reservedHeaderOffset).ToArray(),
            saved.AsSpan(reservedHeaderOffset, 2048 - reservedHeaderOffset).ToArray());
        uint relocatedBannerOffset = BinaryPrimitives.ReadUInt32BigEndian(saved.AsSpan(bannerEntryOffset, 4));
        Assert.Equal(8192u, relocatedBannerOffset);
        Assert.Equal(original[2048 + 1], saved[2048 + (int)relocatedBannerOffset]);
    }

    private static byte[] CreateOpaqueAssetFixture(int populatedSlots)
    {
        const int headerSize = 2048;
        const int packArrayOffset = 0x14;
        byte[] bytes = new byte[headerSize + populatedSlots];

        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0, 4), 0x52584541);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4, 4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8, 4), (uint)populatedSlots);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12, 4), (uint)((1 << populatedSlots) - 1) | 0x80000000u);

        for (int slot = 0; slot < populatedSlots; slot++)
        {
            int entryOffset = packArrayOffset + slot * AssetPackEntry.EntrySize;
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(entryOffset, 4), (uint)slot);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(entryOffset + 4, 4), 1);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(entryOffset + 8, 4), 0xA1B2C300u + (uint)slot);

            int textureHeaderOffset = entryOffset + 12;
            for (int i = 0; i < 52; i++)
                bytes[textureHeaderOffset + i] = (byte)(0x30 + slot * 53 + i);

            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(textureHeaderOffset, 4), 3);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(textureHeaderOffset + 4, 4), 1);
            // Mark the texture as stacked so the fixture can carry opaque, nonstandard
            // descriptor fields without asking the image decoder to interpret them.
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(textureHeaderOffset + 32, 4), 0x0000043F);
            bytes[headerSize + slot] = (byte)(0xD0 + slot);
        }

        int reservedHeaderOffset = packArrayOffset + 25 * AssetPackEntry.EntrySize;
        for (int i = reservedHeaderOffset; i < headerSize; i++)
            bytes[i] = (byte)(i * 13 + 7);

        return bytes;
    }
}
