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
}
