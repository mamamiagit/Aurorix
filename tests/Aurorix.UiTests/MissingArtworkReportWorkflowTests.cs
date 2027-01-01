using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using Aurorix.AssetFormat;
using Aurorix.Forms;
using Xunit;

namespace Aurorix.UiTests;

public sealed class MissingArtworkReportWorkflowTests
{
    [Fact]
    public void Fetch_checked_processes_only_checked_items()
    {
        Exception? failure = null;
        var fetched = new List<string>();
        var thread = new Thread(() =>
        {
            try
            {
                var items = new[]
                {
                    new MissingArtworkReportItem("12345678", "Fixture Game One", new[] { AssetType.Boxart }),
                    new MissingArtworkReportItem("87654321", "Fixture Game Two", new[] { AssetType.Icon }),
                };
                using var form = new MissingArtworkReportForm(
                    items,
                    darkMode: true,
                    Color.FromArgb(146, 200, 62),
                    (item, _) =>
                    {
                        fetched.Add(item.TitleId);
                        return Task.FromResult("Cover: saved to 1 folder(s)");
                    });

                form.Shown += async (_, _) =>
                {
                    try
                    {
                        ListView list = GetField<ListView>(form, "_items");
                        list.Items[0].Checked = true;
                        GetField<Button>(form, "_fetchSelectedButton").PerformClick();
                        bool finished = await WaitUntilAsync(
                            () => GetField<Label>(form, "_status").Text.StartsWith("Fetch finished", StringComparison.Ordinal) &&
                                  GetField<Button>(form, "_fetchSelectedButton").Enabled,
                            TimeSpan.FromSeconds(5));
                        Assert.True(finished, "The checked-item fetch did not finish.");
                        Assert.Equal(new[] { "12345678" }, fetched);
                        Assert.Equal("Cover: saved to 1 folder(s)", list.Items[0].SubItems[3].Text);
                        Assert.Equal("Not fetched", list.Items[1].SubItems[3].Text);
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }
                    finally
                    {
                        form.Close();
                    }
                };
                form.ShowDialog();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Missing Artwork Report UI test timed out.");
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void Fetch_all_processes_every_report_item()
    {
        Exception? failure = null;
        var fetched = new List<string>();
        var thread = new Thread(() =>
        {
            try
            {
                var items = new[]
                {
                    new MissingArtworkReportItem("12345678", "Fixture Game One", new[] { AssetType.Background }),
                    new MissingArtworkReportItem("87654321", "Fixture Game Two", new[] { AssetType.Icon }),
                };
                using var form = new MissingArtworkReportForm(
                    items,
                    darkMode: false,
                    Color.FromArgb(146, 200, 62),
                    (item, _) =>
                    {
                        fetched.Add(item.TitleId);
                        return Task.FromResult("No provider result");
                    });

                form.Shown += async (_, _) =>
                {
                    try
                    {
                        GetField<Button>(form, "_fetchAllButton").PerformClick();
                        bool finished = await WaitUntilAsync(
                            () => GetField<Label>(form, "_status").Text.StartsWith("Fetch finished", StringComparison.Ordinal) &&
                                  GetField<Button>(form, "_fetchSelectedButton").Enabled,
                            TimeSpan.FromSeconds(5));
                        Assert.True(finished, "The fetch-all operation did not finish.");
                        Assert.Equal(new[] { "12345678", "87654321" }, fetched);
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }
                    finally
                    {
                        form.Close();
                    }
                };
                form.ShowDialog();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Missing Artwork Report UI test timed out.");
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static T GetField<T>(object instance, string name) where T : class =>
        (T)(instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(instance) ?? throw new InvalidOperationException($"Field '{name}' was not found."));

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return true;
            await Task.Delay(15);
        }
        return condition();
    }
}
