using System.Drawing;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using AuroraAssetTool;
using AuroraAssetTool.Forms;
using Xunit;

namespace Aurorix.UiTests;

public sealed class MainFormStabilityWorkflowTests
{
    [Fact]
    public void Repeated_resizing_tab_navigation_and_theme_changes_keep_the_main_form_usable()
    {
        Exception? failure = null;
        string settingsDirectory = Path.Combine(
            Path.GetTempPath(), "Aurorix Stability Settings", Guid.NewGuid().ToString("N"));
        bool previousUiTestMode = AppSettings.IsUiTestMode;
        string? previousSettingsDirectory = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_SETTINGS_DIRECTORY");
        AppSettings.IsUiTestMode = true;
        Environment.SetEnvironmentVariable("AURORIX_UI_TEST_SETTINGS_DIRECTORY", settingsDirectory);

        var thread = new Thread(() =>
        {
            try
            {
                using var form = new MainForm(new AppSettings());
                form.Shown += (_, _) =>
                {
                    try
                    {
                        var tabs = GetPrivateField<TabControl>(form, "_tabs");
                        var themeButton = GetPrivateField<ToolStripButton>(form, "_themeToggleButton");

                        Size[] sizes =
                        {
                            new(920, 700),
                            new(1280, 820),
                            new(1000, 720),
                            new(820, 580),
                            new(1440, 900),
                            new(920, 700),
                        };

                        for (int cycle = 0; cycle < 4; cycle++)
                        {
                            foreach (Size size in sizes)
                            {
                                form.Size = size;
                                form.PerformLayout();
                                Application.DoEvents();
                                Assert.True(form.Width >= form.MinimumSize.Width);
                                Assert.True(form.Height >= form.MinimumSize.Height);

                                for (int index = 0; index < tabs.TabPages.Count; index++)
                                {
                                    tabs.SelectedIndex = index;
                                    form.PerformLayout();
                                    Application.DoEvents();
                                    Assert.Equal(index, tabs.SelectedIndex);
                                    Assert.NotNull(tabs.SelectedTab);
                                }
                            }

                            themeButton.PerformClick();
                            Application.DoEvents();
                            themeButton.PerformClick();
                            Application.DoEvents();
                        }

                        Assert.False(form.IsDisposed);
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

                Application.Run(form);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        })
        {
            IsBackground = true,
            Name = "Aurorix repeated navigation and resize stability test",
        };

        try
        {
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromMinutes(2)),
                "Repeated resizing and tab navigation did not finish within two minutes.");

            if (failure is not null)
                ExceptionDispatchInfo.Capture(failure).Throw();
        }
        finally
        {
            Environment.SetEnvironmentVariable("AURORIX_UI_TEST_SETTINGS_DIRECTORY", previousSettingsDirectory);
            AppSettings.IsUiTestMode = previousUiTestMode;
            try
            {
                if (Directory.Exists(settingsDirectory))
                    Directory.Delete(settingsDirectory, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static T GetPrivateField<T>(object instance, string name) where T : class =>
        (T)(instance.GetType().GetField(
            name,
            BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(instance)
            ?? throw new InvalidOperationException($"Field '{name}' was not found."));
}
