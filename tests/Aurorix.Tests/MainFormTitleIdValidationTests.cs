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
    public void TitleIdFieldMatchesSharedInputMetrics_AndArtworkDownloadButtonStaysNeutral()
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
                // A disabled action stays neutral. Once enabled, the contextual cover action
                // keeps its green accent while the general download action remains neutral.
                Assert.Equal(Color.FromArgb(194, 199, 205), useCoverButton.FlatAppearance.BorderColor);
                Assert.Equal(Color.FromArgb(194, 199, 205), downloadAllArtworkButton.FlatAppearance.BorderColor);
                Assert.Equal(SystemColors.Control, downloadAllArtworkButton.BackColor);
                Assert.Equal(Color.FromArgb(235, 237, 239),
                    downloadAllArtworkButton.FlatAppearance.MouseOverBackColor);
                Assert.Equal(AurorixThemeColors.SelectedSurface(darkMode: false),
                    useCoverButton.FlatAppearance.MouseOverBackColor);

                useCoverButton.Enabled = true;
                Assert.Equal(AurorixThemeColors.Xbox360Green, useCoverButton.FlatAppearance.BorderColor);

                var successState = typeof(MainForm).GetField(
                    "_downloadAllArtworkSucceeded", BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(successState);
                successState!.SetValue(form, true);
                typeof(MainForm).GetMethod("ApplyTheme", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(form, null);
                Assert.Equal(AurorixThemeColors.Xbox360Green, downloadAllArtworkButton.FlatAppearance.BorderColor);
                Assert.Equal(Color.FromArgb(226, 240, 211), downloadAllArtworkButton.BackColor);

                successState.SetValue(form, false);
                typeof(MainForm).GetMethod("ApplyTheme", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(form, null);
                Assert.Equal(Color.FromArgb(194, 199, 205), downloadAllArtworkButton.FlatAppearance.BorderColor);

                typeof(MainForm).GetField("_darkMode", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .SetValue(form, true);
                typeof(MainForm).GetMethod("ApplyTheme", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(form, null);

                Assert.Equal(AurorixThemeColors.Xbox360Green, useCoverButton.FlatAppearance.BorderColor);
                Assert.Equal(Color.FromArgb(58, 58, 64), downloadAllArtworkButton.FlatAppearance.BorderColor);
                Assert.Equal(Color.FromArgb(16, 16, 18), downloadAllArtworkButton.BackColor);
                Assert.Equal(Color.FromArgb(38, 38, 42),
                    downloadAllArtworkButton.FlatAppearance.MouseOverBackColor);
                Assert.Equal(AurorixThemeColors.SelectedSurface(darkMode: true),
                    useCoverButton.FlatAppearance.MouseOverBackColor);

                successState.SetValue(form, true);
                typeof(MainForm).GetMethod("ApplyTheme", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(form, null);
                Assert.Equal(AurorixThemeColors.Xbox360Green, downloadAllArtworkButton.FlatAppearance.BorderColor);
                Assert.Equal(Color.FromArgb(43, 68, 32), downloadAllArtworkButton.BackColor);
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
    public void TitleBarTheme_TracksOnlyTheAurorixDarkModeToggle()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new MainForm(new AppSettings { DarkMode = false });
                _ = form.Handle;

                var applyTheme = typeof(MainForm).GetMethod(
                    "ApplyTheme", BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(applyTheme);

                var darkModeField = typeof(MainForm).GetField(
                    "_darkMode", BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(darkModeField);

                darkModeField!.SetValue(form, true);
                applyTheme!.Invoke(form, null);

                darkModeField.SetValue(form, false);
                applyTheme.Invoke(form, null);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Title bar theme test timed out.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void BatchScreenshotAction_IsAvailableInOnlineAssetsTabOnly()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new MainForm(new AppSettings());
                var tabs = (TabControl)typeof(MainForm)
                    .GetField("_tabs", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(form)!;
                var screenshotTab = tabs.TabPages.Cast<TabPage>()
                    .Single(page => page.Text == "Screenshots");
                Assert.Empty(screenshotTab.Controls.Find("BatchDownloadAllScreenshots", true));

                var onlineTab = tabs.TabPages.Cast<TabPage>()
                    .Single(page => page.Text == "Online Assets");
                Assert.NotEmpty(onlineTab.Controls.Find("BatchDownloadAllScreenshots", true));

            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Batch screenshot UI test timed out.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void GetGameTitleIds_ReturnsUniqueSortedValidTitleIds()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "415608CB_00000010"));
            Directory.CreateDirectory(Path.Combine(root, "415608CB_00000011"));
            Directory.CreateDirectory(Path.Combine(root, "545408A7_00000001"));
            Directory.CreateDirectory(Path.Combine(root, "not-a-title-id_00000001"));
            Directory.CreateDirectory(Path.Combine(root, "1234567_00000001"));

            var method = typeof(MainForm).GetMethod(
                "GetGameTitleIds",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(method);

            var titleIds = Assert.IsType<List<string>>(method!.Invoke(null, new object[] { root }));

            Assert.Equal(new[] { "415608CB", "545408A7" }, titleIds);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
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

        object merge = method!.Invoke(null, new object[]
        {
            target,
            prepared,
            new[] { (SourcePixels: "orange", AssetPixels: "orange"), (SourcePixels: "purple", AssetPixels: "purple") },
        })!;
        Type mergeType = merge.GetType();
        Assert.Equal(3, mergeType.GetProperty("TotalCount")!.GetValue(merge));
        Assert.Equal(2, mergeType.GetProperty("AddedCount")!.GetValue(merge));
        Assert.Equal(0, mergeType.GetProperty("DuplicateCount")!.GetValue(merge));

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
    public void AppendPreparedScreenshotImages_SkipsImagesAlreadySavedOnRetry()
    {
        var target = AssetFile.CreateNew();
        var prepared = AssetFile.CreateNew();
        using var first = new Bitmap(16, 16);
        using var second = new Bitmap(16, 16);
        using var third = new Bitmap(16, 16);
        using (Graphics graphics = Graphics.FromImage(first))
            graphics.Clear(Color.Crimson);
        using (Graphics graphics = Graphics.FromImage(second))
            graphics.Clear(Color.CornflowerBlue);
        using (Graphics graphics = Graphics.FromImage(third))
            graphics.Clear(Color.Goldenrod);

        for (int index = 0; index < 3; index++)
        {
            Bitmap image = index switch { 0 => first, 1 => second, _ => third };
            AssetType slot = (AssetType)(1u << (5 + index));
            target.ReplaceImage(slot, image);
            prepared.ReplaceImage(slot, image);
        }

        var fingerprintMethod = typeof(MainForm).GetMethod(
            "ComputeScreenshotFingerprint",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(fingerprintMethod);
        string Fingerprint(Bitmap image) =>
            Assert.IsType<string>(fingerprintMethod!.Invoke(null, new object[] { image }));

        var preparedFingerprints = new List<(string SourcePixels, string AssetPixels)>();
        for (int index = 0; index < 3; index++)
        {
            Bitmap source = index switch { 0 => first, 1 => second, _ => third };
            AssetType slot = (AssetType)(1u << (5 + index));
            using var encoded = prepared.GetImage(slot);
            Assert.NotNull(encoded);
            preparedFingerprints.Add((Fingerprint(source), Fingerprint(encoded!)));
        }

        var appendMethod = typeof(MainForm).GetMethod(
            "AppendPreparedScreenshotImages",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(appendMethod);
        object result = appendMethod!.Invoke(
            null,
            new object[] { target, prepared, preparedFingerprints })!;

        Type resultType = result.GetType();
        Assert.Equal(3, resultType.GetProperty("TotalCount")!.GetValue(result));
        Assert.Equal(0, resultType.GetProperty("AddedCount")!.GetValue(result));
        Assert.Equal(3, resultType.GetProperty("DuplicateCount")!.GetValue(result));

        for (int index = 0; index < 3; index++)
        {
            using var saved = target.GetImage((AssetType)(1u << (5 + index)));
            Assert.NotNull(saved);
        }
        using var fourth = target.GetImage((AssetType)(1u << 8));
        Assert.Null(fourth);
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
