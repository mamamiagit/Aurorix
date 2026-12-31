using System.Drawing;
using Aurorix;
using Aurorix.Forms;
using Xunit;

namespace Aurorix.UiTests;

public sealed class ThemeCustomizationTests
{
    [Fact]
    public void AccentColor_UpdatesSelectedIconAndHighlightPalette()
    {
        Color original = AurorixThemeColors.AccentColor;
        try
        {
            Color custom = Color.FromArgb(38, 112, 198);
            AurorixThemeColors.AccentColor = custom;

            Assert.Equal(custom, AurorixThemeColors.SelectedIcon);
            Assert.Equal(custom, AurorixThemeColors.Xbox360Green);
            Assert.Equal(Color.FromArgb(43, 43, 48), AurorixThemeColors.SelectedSurface(darkMode: true));
        }
        finally
        {
            AurorixThemeColors.AccentColor = original;
        }
    }

    [Fact]
    public void SelectionSurfaceRemainsNeutralWhenAccentChanges()
    {
        Color original = AurorixThemeColors.AccentColor;
        try
        {
            AurorixThemeColors.AccentColor = Color.Magenta;
            Assert.Equal(Color.FromArgb(43, 43, 48), AurorixThemeColors.SelectedSurface(darkMode: true));
            Assert.Equal(Color.FromArgb(232, 235, 239), AurorixThemeColors.SelectedSurface(darkMode: false));
        }
        finally
        {
            AurorixThemeColors.AccentColor = original;
        }
    }

    [Fact]
    public void InvalidSavedAccentFallsBackToDefaultXboxGreen()
    {
        Assert.Equal(Color.FromArgb(16, 124, 16), AppSettings.ParseAccentColor("not-a-color"));
        Assert.Equal(Color.FromArgb(16, 124, 16), AppSettings.ParseAccentColor(null));
    }
}
