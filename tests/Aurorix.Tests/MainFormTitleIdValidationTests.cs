using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using AuroraAssetTool;
using AuroraAssetTool.AssetFormat;
using AuroraAssetTool.Forms;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class MainFormTitleIdValidationTests
{
    [Fact]
    public void FindGameDataRootPath_RecognizesAuroraUsbFolderLayout()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string expected = Path.Combine(root.FullName, "Apps", "Aurora", "Data", "GameData");
            Directory.CreateDirectory(expected);

            var method = typeof(MainForm).GetMethod(
                "FindGameDataRootPath",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(method);

            string? actual = Assert.IsType<string>(method!.Invoke(null, new object[] { new[] { root.FullName } }));
            Assert.Equal(expected, actual);
        }
        finally
        {
            if (Directory.Exists(root.FullName))
                root.Delete(recursive: true);
        }
    }

    [Fact]
    public void TitleIdFieldMatchesSharedInputMetrics_AndUseCoverUsesXboxGreenHoverStates()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new MainForm(new AppSettings());
                var gameDataBox = (TextBox)typeof(MainForm)
                    .GetField("_gameDataPathBox", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(form)!;
                var titleIdBox = (TextBox)typeof(MainForm)
                    .GetField("_titleIdBox", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(form)!;
                var useCoverButton = (Button)typeof(MainForm)
                    .GetField("_useThisCoverButton", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(form)!;
                var downloadAllArtworkButton = (Button)typeof(MainForm)
                    .GetField("_downloadAllArtworkButton", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(form)!;

                using var groupBox = new ThemedGroupBox();
                Assert.Equal(new Padding(10, groupBox.Font.Height + 5, 10, 8), groupBox.Padding);
                Assert.Equal(new Padding(4, 6, 4, 6), groupBox.Margin);

                Assert.Equal(gameDataBox.Font, titleIdBox.Font);
                Assert.Equal(gameDataBox.Height, titleIdBox.Height);
                Assert.Equal(gameDataBox.Margin, titleIdBox.Margin);
                Assert.Equal(HorizontalAlignment.Left, titleIdBox.TextAlign);
                Assert.Equal(AurorixThemeColors.Xbox360Green, useCoverButton.FlatAppearance.BorderColor);
                Assert.Equal(AurorixThemeColors.Xbox360Green, downloadAllArtworkButton.FlatAppearance.BorderColor);
                Assert.Equal(AurorixThemeColors.SelectedSurface(darkMode: false),
                    useCoverButton.FlatAppearance.MouseOverBackColor);

                typeof(MainForm).GetField("_darkMode", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .SetValue(form, true);
                typeof(MainForm).GetMethod("ApplyTheme", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(form, null);

                Assert.Equal(AurorixThemeColors.Xbox360Green, useCoverButton.FlatAppearance.BorderColor);
                Assert.Equal(AurorixThemeColors.Xbox360Green, downloadAllArtworkButton.FlatAppearance.BorderColor);
                Assert.Equal(AurorixThemeColors.SelectedSurface(darkMode: true),
                    useCoverButton.FlatAppearance.MouseOverBackColor);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "The shared input/theme test timed out.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void FindFirstPopulatedScreenshotIndex_SkipsEmptySlots()
    {
        var asset = AssetFile.CreateNew();
        using var screenshot = new Bitmap(16, 16);
        using (Graphics graphics = Graphics.FromImage(screenshot))
            graphics.Clear(Color.CornflowerBlue);
        asset.ReplaceImage((AssetType)(1u << 12), screenshot, useCompression: false);

        var method = typeof(MainForm).GetMethod(
            "FindFirstPopulatedScreenshotIndex",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        int index = Assert.IsType<int>(method!.Invoke(null, new object[] { asset }));
        Assert.Equal(7, index);
    }

    [Fact]
    public void AppendScreenshotImages_PreservesExistingScreenshotAndAppendsNewImage()
    {
        var asset = AssetFile.CreateNew();
        using var existing = new Bitmap(16, 16);
        using (Graphics graphics = Graphics.FromImage(existing))
            graphics.Clear(Color.Crimson);
        asset.ReplaceImage((AssetType)(1u << 12), existing, useCompression: false);

        byte[] png;
        using (var downloaded = new Bitmap(16, 16))
        using (var stream = new MemoryStream())
        {
            using (Graphics graphics = Graphics.FromImage(downloaded))
                graphics.Clear(Color.CornflowerBlue);
            downloaded.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            png = stream.ToArray();
        }

        var method = typeof(MainForm).GetMethod(
            "AppendScreenshotImages",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        int count = Assert.IsType<int>(method!.Invoke(null, new object[] { asset, new[] { png }, false }));
        Assert.Equal(2, count);

        using var first = asset.GetImage((AssetType)(1u << 5));
        using var second = asset.GetImage((AssetType)(1u << 6));
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(Color.Crimson.ToArgb(), first!.GetPixel(8, 8).ToArgb());
        Assert.Equal(Color.CornflowerBlue.ToArgb(), second!.GetPixel(8, 8).ToArgb());
    }

    [Fact]
    public void AppendPreparedScreenshotImages_CopiesEncodedImagesWithoutChangingPixels()
    {
        var prepared = AssetFile.CreateNew();
        using var first = new Bitmap(16, 16);
        using var second = new Bitmap(16, 16);
        using (Graphics graphics = Graphics.FromImage(first))
            graphics.Clear(Color.DarkOrange);
        using (Graphics graphics = Graphics.FromImage(second))
            graphics.Clear(Color.MediumPurple);
        prepared.ReplaceImage((AssetType)(1u << 5), first, useCompression: false);
        prepared.ReplaceImage((AssetType)(1u << 6), second, useCompression: false);

        var target = AssetFile.CreateNew();
        using var existing = new Bitmap(16, 16);
        using (Graphics graphics = Graphics.FromImage(existing))
            graphics.Clear(Color.ForestGreen);
        target.ReplaceImage((AssetType)(1u << 5), existing, useCompression: false);

        var method = typeof(MainForm).GetMethod(
            "AppendPreparedScreenshotImages",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        int count = Assert.IsType<int>(method!.Invoke(null, new object[] { target, prepared, 2 }));
        Assert.Equal(3, count);

        using var preserved = target.GetImage((AssetType)(1u << 5));
        using var copiedFirst = target.GetImage((AssetType)(1u << 6));
        using var copiedSecond = target.GetImage((AssetType)(1u << 7));
        Assert.NotNull(preserved);
        Assert.NotNull(copiedFirst);
        Assert.NotNull(copiedSecond);
        Assert.Equal(Color.ForestGreen.ToArgb(), preserved!.GetPixel(8, 8).ToArgb());
        Assert.Equal(Color.DarkOrange.ToArgb(), copiedFirst!.GetPixel(8, 8).ToArgb());
        Assert.Equal(Color.MediumPurple.ToArgb(), copiedSecond!.GetPixel(8, 8).ToArgb());
    }

    [Fact]
    public void FindAllGameFolders_RejectsNonHexTitleIdsBeforeUsingThemAsPaths()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var gameData = Directory.CreateTempSubdirectory();
            try
            {
                using var form = new MainForm(new AppSettings());

                var gameDataBox = (TextBox)typeof(MainForm)
                    .GetField("_gameDataPathBox", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(form)!;
                var titleIdBox = (TextBox)typeof(MainForm)
                    .GetField("_titleIdBox", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(form)!;
                gameDataBox.Text = gameData.FullName;
                titleIdBox.Text = "../../..";

                var method = typeof(MainForm).GetMethod(
                    "FindAllGameFolders",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(method);

                object?[] arguments = { null };
                var folders = Assert.IsType<List<string>>(method!.Invoke(form, arguments));

                Assert.Empty(folders);
                Assert.Contains("hex", Assert.IsType<string>(arguments[0]).ToLowerInvariant());
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                if (Directory.Exists(gameData.FullName))
                    gameData.Delete(recursive: true);
            }
        });

        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Title ID validation test timed out.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
