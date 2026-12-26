using System.Drawing;
using System.Drawing.Imaging;
using AuroraAssetTool.Forms;
using Xunit;

namespace Aurorix.UiTests;

public sealed class IconContactSheetTests
{
    [Fact]
    public void Writes_the_complete_fluent_icon_contact_sheet()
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
            Assert.Equal(18, AurorixIcons.All.Count);
        });
    }

    [Fact]
    public void Renders_regular_icons_and_filled_active_icons()
    {
        RunOnSta(() =>
        {
            foreach (AurorixIcon icon in AurorixIcons.All)
            {
                using Bitmap bitmap = AurorixIcons.CreateBitmap(icon, 16, Color.FromArgb(50, 60, 70));
                Assert.True(HasVisiblePixels(bitmap), $"The regular {icon} icon rendered blank.");
                AssertTransparentBackground(bitmap, icon, "regular");
            }

            AurorixIcon[] activeIcons =
            {
                AurorixIcon.GameLibrary, AurorixIcon.Database, AurorixIcon.Folder,
                AurorixIcon.CoverArt, AurorixIcon.Screenshot, AurorixIcon.Preview,
                AurorixIcon.Download, AurorixIcon.Refresh
            };

            foreach (AurorixIcon icon in activeIcons)
            {
                using Bitmap bitmap = AurorixIcons.CreateBitmap(icon, 16, Color.FromArgb(0, 91, 158), filled: true);
                Assert.True(HasVisiblePixels(bitmap), $"The filled {icon} icon rendered blank.");
                AssertTransparentBackground(bitmap, icon, "filled");
            }
        });
    }

    private static void AssertTransparentBackground(Bitmap bitmap, AurorixIcon icon, string variant)
    {
        Assert.Equal(0, bitmap.GetPixel(0, 0).A);
        Assert.Equal(0, bitmap.GetPixel(bitmap.Width - 1, 0).A);
        Assert.Equal(0, bitmap.GetPixel(0, bitmap.Height - 1).A);
        Assert.Equal(0, bitmap.GetPixel(bitmap.Width - 1, bitmap.Height - 1).A);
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
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Fluent icon rendering did not finish within 30 seconds.");
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
