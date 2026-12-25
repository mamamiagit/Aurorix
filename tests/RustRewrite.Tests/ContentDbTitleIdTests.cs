using AuroraAssetTool.AssetFormat;
using Xunit;

namespace RustRewrite.Tests;

public sealed class ContentDbTitleIdTests
{
    [Fact]
    public void HexTitleIdToDecimal_ConvertsEightDigitHexValue()
    {
        Assert.Equal(0x4D5307E6L, ContentDbUpdater.HexTitleIdToDecimal("4D5307E6"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("4D5307E")]
    [InlineData("4D5307E60")]
    [InlineData("GG5307E6")]
    [InlineData("../....")]
    [InlineData(" 4D5307E6")]
    public void HexTitleIdToDecimal_RejectsMalformedValues(string titleId)
    {
        Assert.Throws<ArgumentException>(() => ContentDbUpdater.HexTitleIdToDecimal(titleId));
    }
}
