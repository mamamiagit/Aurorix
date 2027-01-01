using System.Drawing;
using System.Drawing.Imaging;
using Aurorix.Forms;
using Xunit;

namespace Aurorix.UiTests;

public sealed class IconContactSheetTests
{
    [Fact]
    public void Writes_the_complete_vector_icon_contact_sheet()
    {
        RunOnSta(() =>
        {
            string workspace = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") ?? Directory.GetCurrentDirectory();
            string outputDirectory = Path.Combine(workspace, "TestResults");
            Directory.CreateDirectory(outputDirectory);
            string outputPath = Path.Combine(outputDirectory, "Aurorix-icon-contact-sheet.png");

            using var sheet = AurorixIcons.CreateContactSheet();
            sheet.Save(outputPath, ImageFormat.Png);

            Assert.True(File.Exists(outputPath));
            Assert.Equal(22, AurorixIcons.All.Count);
        });
    }

    [Fact]
    public void Theme_palette_uses_white_black_and_configurable_accent()
    {
        Assert.Equal(Color.White, AurorixThemeColors.DefaultIcon(darkMode: true));
        Assert.Equal(Color.Black, AurorixThemeColors.DefaultIcon(darkMode: false));
        Assert.Equal(ColorTranslator.FromHtml(AppSettings.DefaultAccentColorHex), AurorixThemeColors.SelectedIcon);
    }

    [Fact]
    public void Artwork_preview_geometry_contains_and_centers_without_stretching()
    {
        RectangleF wide = ArtworkPreviewLayout.CalculateContainBounds(
            new Size(1600, 900), new Rectangle(0, 0, 400, 400));
        Assert.Equal(400f, wide.Width, 2);
        Assert.Equal(225f, wide.Height, 2);
        Assert.Equal(87.5f, wide.Top, 2);
        Assert.Equal(0f, wide.Left, 2);

        RectangleF tall = ArtworkPreviewLayout.CalculateContainBounds(
            new Size(300, 600), new Rectangle(0, 0, 800, 400));
        Assert.Equal(200f, tall.Width, 2);
        Assert.Equal(400f, tall.Height, 2);
        Assert.Equal(300f, tall.Left, 2);
        Assert.Equal(0f, tall.Top, 2);
    }

    [Fact]
    public void Database_icon_visible_pixels_are_centered_without_distorting_the_glyph()
    {
        using Bitmap bitmap = AurorixIcons.CreateBitmap(
            AurorixIcon.Database, 20, AurorixThemeColors.DefaultIcon(darkMode: true));

        int left = bitmap.Width;
        int top = bitmap.Height;
        int right = -1;
        int bottom = -1;
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
        {
            if (bitmap.GetPixel(x, y).A <= 12)
                continue;

            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x);
            bottom = Math.Max(bottom, y);
        }

        Assert.True(right >= left && bottom >= top, "The Database glyph must contain visible pixels.");
        float visibleCenterX = (left + right) / 2f;
        float visibleCenterY = (top + bottom) / 2f;
        Assert.InRange(Math.Abs(visibleCenterX - (bitmap.Width - 1) / 2f), 0f, 1f);
        Assert.InRange(Math.Abs(visibleCenterY - (bitmap.Height - 1) / 2f), 0f, 1f);
    }

    [Fact]
    public void Renders_regular_icons_and_filled_active_icons()
    {
        RunOnSta(() =>
        {
            foreach (AurorixIcon icon in AurorixIcons.All)
            {
                using Bitmap light = AurorixIcons.CreateBitmap(icon, 16, AurorixThemeColors.DefaultIcon(darkMode: false));
                using Bitmap dark = AurorixIcons.CreateBitmap(icon, 16, AurorixThemeColors.DefaultIcon(darkMode: true));
                Assert.True(HasForegroundColor(light, Color.Black), $"The light-mode {icon} icon was not black.");
                Assert.True(HasForegroundColor(dark, Color.White), $"The dark-mode {icon} icon was not white.");
                AssertTransparentBackground(light);
                AssertTransparentBackground(dark);
            }

            AurorixIcon[] activeIcons =
            {
                AurorixIcon.GameLibrary, AurorixIcon.Database, AurorixIcon.Folder,
                AurorixIcon.CoverArt, AurorixIcon.Screenshot, AurorixIcon.Preview,
                AurorixIcon.Download, AurorixIcon.Refresh
            };

            foreach (AurorixIcon icon in activeIcons)
            {
                using Bitmap bitmap = AurorixIcons.CreateBitmap(
                    icon, 16, AurorixThemeColors.SelectedIcon, filled: true);
                Assert.True(HasForegroundColor(bitmap, AurorixThemeColors.AccentColor),
                    $"The selected {icon} icon did not use the configured accent color.");
                AssertTransparentBackground(bitmap);
            }
        });
    }

    private static void AssertTransparentBackground(Bitmap bitmap)
    {
        Assert.Equal(0, bitmap.GetPixel(0, 0).A);
        Assert.Equal(0, bitmap.GetPixel(bitmap.Width - 1, 0).A);
        Assert.Equal(0, bitmap.GetPixel(0, bitmap.Height - 1).A);
        Assert.Equal(0, bitmap.GetPixel(bitmap.Width - 1, bitmap.Height - 1).A);
    }

    private static bool HasForegroundColor(Bitmap bitmap, Color expected)
    {
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
        {
            Color pixel = bitmap.GetPixel(x, y);
            if (pixel.A > 0 && pixel.R == expected.R && pixel.G == expected.G && pixel.B == expected.B)
                return true;
        }

        return false;
    }

    private static bool HasVisiblePixels(Bitmap bitmap)
    {
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
            if (bitmap.GetPixel(x, y).A > 0)
                return true;

        return false;
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Vector icon rendering did not finish within 30 seconds.");
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
