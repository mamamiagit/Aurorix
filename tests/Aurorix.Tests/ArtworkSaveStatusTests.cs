using AuroraAssetTool.AssetFormat;
using Xunit;

namespace Aurorix.Tests;

public sealed class ArtworkSaveStatusTests
{
    [Theory]
    [InlineData("Icon", 0, "No matching GameData folders were saved. Icon was not written.")]
    [InlineData("Banner", 1, "Banner saved.")]
    [InlineData("Screenshot", 3, "Screenshot saved to 3 matching folders.")]
    public void Format_ReportsTheActualSaveResult(string slotName, int savedCount, string expected)
    {
        Assert.Equal(expected, ArtworkSaveStatus.Format(slotName, savedCount));
    }

    [Fact]
    public void Format_RejectsNegativeSaveCounts()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ArtworkSaveStatus.Format("Icon", -1));
    }
}
