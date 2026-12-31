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


    [Theory]
    [InlineData("title_id\\twrong_column\\ttitle_name\\n", true)]
    [InlineData("title_id\\tmedia_id\\twrong_name\\n", false)]
    [InlineData("title_id\\txbe_md5\\ttitle_name\\textra\\n", true)]
    public void LoadFromStreams_RejectsUnexpectedHeaders(
        string originalXboxHeader,
        bool invalidOriginalXboxHeader)
    {
        using var originalXbox = CreateStream(
            invalidOriginalXboxHeader
                ? originalXboxHeader
                : "title_id\\txbe_md5\\ttitle_name\\n");
        using var xbox360 = CreateStream(
            invalidOriginalXboxHeader
                ? "title_id\\tmedia_id\\ttitle_name\\n"
                : originalXboxHeader);

        Assert.Throws<InvalidDataException>(() =>
            OfflineGameNameCatalog.LoadFromStreams(originalXbox, xbox360));
    }

    [Fact]
    public void LoadFromStreams_SkipsMalformedRowsAndKeepsValidTitles()
    {
        using var originalXbox = CreateStream(
            "title_id\\txbe_md5\\ttitle_name\\n" +
            "12345678\\t\\tValid Original Xbox Title\\n" +
            "not-an-id\\t\\tInvalid ID\\n" +
            "87654321\\t\\t   \\n" +
            "ABCDEF0\\t\\tShort ID\\n" +
            "ABCDEF12\\t\\tValid Second Title\\n" +
            "1234567\\t\\tMissing final column\\n");
        using var xbox360 = CreateStream(
            "title_id\\tmedia_id\\ttitle_name\\n" +
            "87654321\\t\\tValid Xbox 360 Title\\n" +
            "malformed row\\n" +
            "ABCDEF34\\t\\tAnother Valid Title\\n");

        IReadOnlyDictionary<string, OfflineGameTitle> catalog =
            OfflineGameNameCatalog.LoadFromStreams(originalXbox, xbox360);

        Assert.Equal(3, catalog.Count);
        Assert.Equal("Valid Original Xbox Title", catalog["12345678"].Name);
        Assert.True(catalog["12345678"].IsOriginalXbox);
        Assert.Equal("Valid Second Title", catalog["ABCDEF12"].Name);
        Assert.Equal("Valid Xbox 360 Title", catalog["87654321"].Name);
        Assert.False(catalog["87654321"].IsOriginalXbox);
        Assert.Equal("Another Valid Title", catalog["ABCDEF34"].Name);
        Assert.False(catalog["ABCDEF34"].IsOriginalXbox);
    }

    private static MemoryStream CreateStream(string content) =>
        new(Encoding.UTF8.GetBytes(content));
}
