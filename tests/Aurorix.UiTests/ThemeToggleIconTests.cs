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
            Assert.NotEqual(Color.FromArgb(43, 68, 32), AurorixThemeColors.SelectedSurface(darkMode: true));
        }
        finally
        {
            AurorixThemeColors.AccentColor = original;
        }
    }

    [Fact]
    public void InvalidSavedAccentFallsBackToDefaultXboxGreen()
    {
        Assert.Equal(Color.FromArgb(141, 198, 63), AppSettings.ParseAccentColor("not-a-color"));
        Assert.Equal(Color.FromArgb(141, 198, 63), AppSettings.ParseAccentColor(null));
    }
}
