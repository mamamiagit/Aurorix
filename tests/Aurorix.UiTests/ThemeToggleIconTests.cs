using System.Drawing;
using System.Reflection;
using AuroraAssetTool;
using AuroraAssetTool.Forms;
using Xunit;

namespace Aurorix.UiTests;

public sealed class ThemeToggleIconTests
{
    [Fact]
    public void LightThemeMoonCutoutRemainsTransparent()
    {
        using var form = new MainForm(new AppSettings());
        SetDarkMode(form, false);

        using Bitmap bitmap = CreateThemeToggleBitmap(form);

        // The overlapping ellipse must reveal the transparent toolbar surface, not paint
        // a second background-colored shape over the moon.
        Assert.Equal(0, bitmap.GetPixel(10, 10).A);
        Assert.True(bitmap.GetPixel(3, 10).A > 0);
    }

    [Fact]
    public void DarkThemeSunRemainsVisible()
    {
        using var form = new MainForm(new AppSettings());
        SetDarkMode(form, true);

        using Bitmap bitmap = CreateThemeToggleBitmap(form);

        Assert.True(bitmap.GetPixel(10, 10).A > 0);
    }

    private static void SetDarkMode(MainForm form, bool enabled)
    {
        FieldInfo field = typeof(MainForm).GetField(
            "_darkMode",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Theme state field was not found.");
        field.SetValue(form, enabled);
    }

    private static Bitmap CreateThemeToggleBitmap(MainForm form)
    {
        MethodInfo method = typeof(MainForm).GetMethod(
            "CreateThemeToggleBitmap",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Theme toggle bitmap factory was not found.");
        return (Bitmap)(method.Invoke(form, null)
            ?? throw new InvalidOperationException("Theme toggle bitmap factory returned no image."));
    }
}
