using AuroraAssetTool.Forms;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class GameSelectorOfflineUpdateTests
{
    [Fact]
    public void Imported_names_rebuild_platform_groups_and_preserve_existing_selection()
    {
        var current = new[]
        {
            new MainForm.GameEntry("11111111", "Old Xbox 360 Name (11111111)", ArtworkPlatform.Xbox360),
            new MainForm.GameEntry("22222222", "Old Original Xbox Name (22222222)", ArtworkPlatform.OriginalXbox),
            new MainForm.GameEntry("33333333", "Unresolved Game (33333333)", ArtworkPlatform.Xbox360),
        };
        var importedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["11111111"] = "Updated Original Xbox Name",
            ["22222222"] = "Updated Xbox 360 Name",
        };
        var importedPlatforms = new Dictionary<string, bool?>(StringComparer.OrdinalIgnoreCase)
        {
            ["11111111"] = true,
            ["22222222"] = false,
        };

        MainForm.GameEntry[] updated = MainForm.UpdateGameEntriesFromOfflineLists(
            current,
            titleId => importedNames.GetValueOrDefault(titleId),
            titleId => importedPlatforms.GetValueOrDefault(titleId),
            out int updatedCount);

        Assert.Equal(2, updatedCount);
        Assert.Equal(ArtworkPlatform.OriginalXbox, updated.Single(entry => entry.TitleId == "11111111").Platform);
        Assert.Equal(ArtworkPlatform.Xbox360, updated.Single(entry => entry.TitleId == "22222222").Platform);
        Assert.Equal("Unresolved Game (33333333)", updated.Single(entry => entry.TitleId == "33333333").DisplayName);
        Assert.Equal(ArtworkPlatform.Xbox360, updated.Single(entry => entry.TitleId == "33333333").Platform);

        // The selected title is tracked by Title ID, not by the old ComboBox item instance.
        const string selectedTitleId = "11111111";
        MainForm.GameEntry restoredSelection = Assert.Single(updated.Where(entry =>
            entry.TitleId.Equals(selectedTitleId, StringComparison.OrdinalIgnoreCase)));

        object[] selectorItems = MainForm.BuildGameSelectorItems(updated);
        Assert.Collection(selectorItems,
            item => Assert.Equal("Xbox 360 Games", Assert.IsType<GameSelectorGroupHeader>(item).DisplayName),
            item => Assert.Equal("Updated Xbox 360 Name (22222222)", Assert.IsType<MainForm.GameEntry>(item).DisplayName),
            item => Assert.Equal("Unresolved Game (33333333)", Assert.IsType<MainForm.GameEntry>(item).DisplayName),
            item => Assert.Equal("Original Xbox Games", Assert.IsType<GameSelectorGroupHeader>(item).DisplayName),
            item => Assert.Equal("Updated Original Xbox Name (11111111)", Assert.IsType<MainForm.GameEntry>(item).DisplayName));

        Assert.Equal(selectedTitleId, restoredSelection.TitleId);
    }

    [Fact]
    public void Reimporting_unchanged_names_does_not_rebuild_the_selector()
    {
        var current = new[]
        {
            new MainForm.GameEntry("11111111", "Existing Xbox 360 Name (11111111)", ArtworkPlatform.Xbox360),
        };

        MainForm.GameEntry[] updated = MainForm.UpdateGameEntriesFromOfflineLists(
            current,
            _ => "Existing Xbox 360 Name",
            _ => false,
            out int updatedCount);

        Assert.Equal(0, updatedCount);
        Assert.Same(current[0], Assert.Single(updated));
    }
}
