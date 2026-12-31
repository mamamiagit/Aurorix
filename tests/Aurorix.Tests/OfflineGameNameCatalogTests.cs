using System.Text;
using AuroraAssetTool.Forms;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class OfflineGameNameCatalogTests
{
    [Fact]
    public void EmbeddedLists_ResolveKnownGamesAndTheirPlatforms()
    {
        Assert.True(OfflineGameNameCatalog.TryGet("4541000D", out OfflineGameTitle? originalXbox));
        Assert.NotNull(originalXbox);
        Assert.Equal("007: Agent Under Fire", originalXbox!.Name);
        Assert.True(originalXbox.IsOriginalXbox);

        Assert.True(OfflineGameNameCatalog.TryGet("415608D8", out OfflineGameTitle? xbox360));
        Assert.NotNull(xbox360);
        Assert.Equal("007 Legends", xbox360!.Name);
        Assert.False(xbox360.IsOriginalXbox);

        Assert.True(OfflineGameNameCatalog.Count > 4_000);
    }

    [Fact]
    public void ResolveDisplayName_ImportedNameTakesPriorityOverBundledFallback()
    {
        Assert.Equal("Imported Name", OfflineGameNameCatalog.ResolveDisplayName(" Imported Name ", "Bundled Name"));
        Assert.Equal("Bundled Name", OfflineGameNameCatalog.ResolveDisplayName(null, " Bundled Name "));
        Assert.Equal("Bundled Name", OfflineGameNameCatalog.ResolveDisplayName("  ", "Bundled Name"));
        Assert.Null(OfflineGameNameCatalog.ResolveDisplayName(null, null));
    }

    [Fact]
    public void ResolveIsOriginalXbox_ImportedClassificationTakesPriorityOverBundledFallback()
    {
        Assert.False(OfflineGameNameCatalog.ResolveIsOriginalXbox(false, true));
        Assert.True(OfflineGameNameCatalog.ResolveIsOriginalXbox(true, false));
        Assert.True(OfflineGameNameCatalog.ResolveIsOriginalXbox(null, true));
        Assert.False(OfflineGameNameCatalog.ResolveIsOriginalXbox(null, null));
    }

    [Fact]
    public void DuplicateTitleRows_ChooseTheMostFrequentName()
    {
        using var originalXbox = CreateStream(
            "title_id\txbe_md5\ttitle_name\n" +
            "12345678\t11111111111111111111111111111111\tRegional Name\n" +
            "12345678\t22222222222222222222222222222222\tEnglish Name\n" +
            "12345678\t33333333333333333333333333333333\tEnglish Name\n");
        using var xbox360 = CreateStream(
            "title_id\tmedia_id\ttitle_name\n" +
            "87654321\t12345678\tXbox 360 Name\n");

        IReadOnlyDictionary<string, OfflineGameTitle> catalog =
            OfflineGameNameCatalog.LoadFromStreams(originalXbox, xbox360);

        Assert.Equal("English Name", catalog["12345678"].Name);
        Assert.True(catalog["12345678"].IsOriginalXbox);
        Assert.Equal("Xbox 360 Name", catalog["87654321"].Name);
        Assert.False(catalog["87654321"].IsOriginalXbox);
    }

    [Fact]
    public void DuplicateTitleRows_WithEqualFrequencyKeepTheFirstListedName()
    {
        using var originalXbox = CreateStream(
            "title_id\txbe_md5\ttitle_name\n" +
            "12345678\t11111111111111111111111111111111\tFirst Listed Name\n" +
            "12345678\t22222222222222222222222222222222\tSecond Listed Name\n");
        using var xbox360 = CreateStream("title_id\tmedia_id\ttitle_name\n");

        IReadOnlyDictionary<string, OfflineGameTitle> catalog =
            OfflineGameNameCatalog.LoadFromStreams(originalXbox, xbox360);

        Assert.Equal("First Listed Name", catalog["12345678"].Name);
    }

    [Fact]
    public void TitleIdsAppearingInBothPlatformLists_AreRejected()
    {
        using var originalXbox = CreateStream(
            "title_id\txbe_md5\ttitle_name\n" +
            "12345678\t11111111111111111111111111111111\tOriginal Xbox Name\n");
        using var xbox360 = CreateStream(
            "title_id\tmedia_id\ttitle_name\n" +
            "12345678\t12345678\tXbox 360 Name\n");

        Assert.Throws<InvalidDataException>(() =>
            OfflineGameNameCatalog.LoadFromStreams(originalXbox, xbox360));
    }

    [Fact]
    public void TryGet_RejectsInvalidAndUnknownTitleIds()
    {
        Assert.False(OfflineGameNameCatalog.TryGet("../12345", out _));
        Assert.False(OfflineGameNameCatalog.TryGet("FFFFFFFF", out _));
    }

    private static MemoryStream CreateStream(string content) =>
        new(Encoding.UTF8.GetBytes(content));
}
