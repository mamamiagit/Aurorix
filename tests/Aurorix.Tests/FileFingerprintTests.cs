using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class FileFingerprintTests
{
    [Fact]
    public void Compute_ReturnsNullForMissingFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"aurorix-missing-{Guid.NewGuid():N}.asset");
        Assert.Null(FileFingerprint.Compute(path));
    }

    [Fact]
    public void Compute_IsStableForUnchangedFileAndChangesWhenContentChanges()
    {
        string path = Path.Combine(Path.GetTempPath(), $"aurorix-fingerprint-{Guid.NewGuid():N}.asset");
        try
        {
            File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
            string first = FileFingerprint.Compute(path)!;
            Assert.Equal(first, FileFingerprint.Compute(path));

            File.WriteAllBytes(path, new byte[] { 1, 2, 4 });
            string second = FileFingerprint.Compute(path)!;
            Assert.NotEqual(first, second);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
