using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Forms;
using AuroraAssetTool.Forms;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class ScreenshotBatchProgressFormTests
{
    [Fact]
    public void ProgressDialog_ReportsCountsProgressFailuresAndCompletion()
    {
        RunOnSta(() =>
        {
            using var form = new ScreenshotBatchProgressForm(
                new[]
                {
                    new ScreenshotBatchGame("41560817", "Modern Warfare 2"),
                    new ScreenshotBatchGame("545408A7", "Grand Theft Auto V"),
                },
                darkMode: false);

            form.Show();
            Application.DoEvents();

            var overallStatus = Assert.IsType<Label>(
                form.Controls.Find("BatchOverallStatus", true).Single());
            var overallProgress = Assert.IsType<ProgressBar>(
                form.Controls.Find("BatchOverallProgress", true).Single());
            var gameProgress = Assert.IsType<ProgressBar>(
                form.Controls.Find("BatchGameProgress_41560817", true).Single());
            var screenshotCount = Assert.IsType<Label>(
                form.Controls.Find("BatchGameScreenshotCount_41560817", true).Single());
            var gameStage = Assert.IsType<Label>(
                form.Controls.Find("BatchGameStage_41560817", true).Single());
            var failedCount = Assert.IsType<Label>(
                form.Controls.Find("BatchGameScreenshotCount_545408A7", true).Single());

            form.StartGame("41560817");
            form.Report(new ScreenshotBatchProgressUpdate(
                "41560817",
                "Formatting screenshots",
                72,
                7,
                10,
                "Formatting screenshots 7/10"));
            Application.DoEvents();

            Assert.Equal(72, gameProgress.Value);
            Assert.Equal("Formatting screenshots 7/10", screenshotCount.Text);
            Assert.Equal("Formatting screenshots 7/10", gameStage.Text);

            form.MarkGameComplete("41560817", "Saved and verified 10 screenshots.");
            form.StartGame("545408A7");
            form.Report(new ScreenshotBatchProgressUpdate(
                "545408A7",
                "Downloading screenshots",
                35,
                3,
                8,
                "Downloaded screenshots 3/8"));
            form.MarkGameFailed("545408A7", "Provider did not return valid screenshots.");
            form.SetBatchProgress(2, 2);
            form.CompleteBatch(
                "Batch finished: 1 downloaded, 0 already complete, 1 failed.",
                cancelled: false,
                new[] { "Grand Theft Auto V: provider returned invalid data." });
            Application.DoEvents();

            Assert.Equal("Batch complete", overallStatus.Text);
            Assert.Equal(100, overallProgress.Value);
            Assert.Equal("Failed or cancelled", failedCount.Text);
            Assert.Equal("Close", Assert.IsType<Button>(
                form.Controls.Find("BatchCancelOrClose", true).Single()).Text);
            Assert.Contains(
                "Grand Theft Auto V: provider returned invalid data.",
                form.AccessibleDescription);

            form.Close();
        });
    }

    [Fact]
    public void ProgressDialog_CancelButtonRaisesOneRequestAndWaitsForBatchCompletion()
    {
        RunOnSta(() =>
        {
            using var form = new ScreenshotBatchProgressForm(
                new[] { new ScreenshotBatchGame("41560817", "Modern Warfare 2") },
                darkMode: true);
            int cancellationRequests = 0;
            form.CancellationRequested += (_, _) => cancellationRequests++;

            form.Show();
            Application.DoEvents();

            var cancelButton = Assert.IsType<Button>(
                form.Controls.Find("BatchCancelOrClose", true).Single());

            cancelButton.PerformClick();
            Application.DoEvents();

            Assert.Equal(1, cancellationRequests);
            Assert.Equal("Cancelling...", cancelButton.Text);
            Assert.False(cancelButton.Enabled);
            Assert.False(form.IsDisposed);

            form.MarkGameFailed("41560817", "Cancelled.");
            form.CompleteBatch(
                "Batch screenshot download cancelled: 0 downloaded, 0 already complete, 0 failed, 1 cancelled, 0 not started.",
                cancelled: true,
                Array.Empty<string>());
            Application.DoEvents();

            Assert.Equal(1, cancellationRequests);
            Assert.Equal("Batch cancelled", Assert.IsType<Label>(
                form.Controls.Find("BatchOverallStatus", true).Single()).Text);
            Assert.Equal("Close", cancelButton.Text);
            Assert.True(cancelButton.Enabled);
            form.Close();
        });
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)),
            "Screenshot batch progress dialog test timed out.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
