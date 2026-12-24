using AuroraAssetTool.AssetFormat;
using Xunit;

namespace Aurorix.Tests;

public sealed class AssetFilePreservationTests : IDisposable
{
    private readonly string _assetPath = Path.Combine(Path.GetTempPath(), $"aurorix-preserve-{Guid.NewGuid():N}.asset");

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

    public void Dispose()
    {
        if (File.Exists(_assetPath)) File.Delete(_assetPath);
    }
}
