using System.Drawing;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using AuroraAssetTool.Forms;
using Xunit;

namespace RustRewrite.Tests;

public sealed class MainFormImageLifetimeTests
{
    [Fact]
    public void ReplacingPreviewImage_DisposesPreviousBitmapAndKeepsNewBitmap()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var preview = new PictureBox();
                var previous = new Bitmap(2, 2);
                var replacement = new Bitmap(3, 3);
                preview.Image = previous;

                SetPreviewImage(preview, replacement);

                Assert.Same(replacement, preview.Image);
                Assert.Throws<ArgumentException>(() => previous.GetPixel(0, 0));
                Assert.Equal(3, replacement.Width);

                SetPreviewImage(preview, null);
                Assert.Null(preview.Image);
                Assert.Throws<ArgumentException>(() => replacement.GetPixel(0, 0));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Preview image lifetime test timed out.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void SetPreviewImage(PictureBox preview, Image? image)
    {
        var method = typeof(MainForm).GetMethod(
            "SetPreviewImage", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        method!.Invoke(null, new object?[] { preview, image });
    }
}
