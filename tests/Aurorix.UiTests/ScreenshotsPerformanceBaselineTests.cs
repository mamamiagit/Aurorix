using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Aurorix;
using Aurorix.AssetFormat;
using Aurorix.Forms;
using Xunit;

namespace Aurorix.UiTests;

public sealed class ScreenshotsPerformanceBaselineTests
{
    [Fact]
    public void Screenshot_tab_navigation_records_repeatable_resource_and_latency_metrics()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunBaseline(); }
            catch (Exception ex) { failure = ex; }
        })
        {
            IsBackground = true,
            Name = "Aurorix screenshot performance baseline",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "Screenshot performance baseline did not finish.");
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunBaseline()
    {
        string root = Path.Combine(Path.GetTempPath(), "AurorixScreenshotPerf", Guid.NewGuid().ToString("N"));
        string gameData = Path.Combine(root, "GameData");
        string gameFolder = Path.Combine(gameData, "12345678_ABCDEF12");
        Directory.CreateDirectory(gameFolder);

        bool previousUiTestMode = AppSettings.IsUiTestMode;
        string? previousSkipMetadata = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA");
        string? previousAppData = Environment.GetEnvironmentVariable("APPDATA");
        string? previousLocalAppData = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_LOCAL_APP_DATA_DIRECTORY");
        Directory.CreateDirectory(Path.Combine(root, "AppData"));
        Directory.CreateDirectory(Path.Combine(root, "LocalAppData"));
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(root, "AppData"));
        Environment.SetEnvironmentVariable("AURORIX_UI_TEST_LOCAL_APP_DATA_DIRECTORY", Path.Combine(root, "LocalAppData"));
        AppSettings.IsUiTestMode = true;
        Environment.SetEnvironmentVariable("AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA", "1");

        try
        {
            var asset = AssetFile.CreateNew();
            for (int index = 0; index < 20; index++)
            {
                using var bitmap = new Bitmap(320, 180);
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Color.FromArgb(255, (index * 31) % 255, (index * 67) % 255, (index * 97) % 255));
                    using var brush = new SolidBrush(Color.FromArgb(255, 255 - (index * 7) % 255, 255 - (index * 11) % 255, 255 - (index * 13) % 255));
                    graphics.FillRectangle(brush, index * 7, index * 3, 80, 60);
                }
                asset.ReplaceImage((AssetType)(1u << (5 + index)), bitmap, useCompression: true);
            }

            string assetPath = Path.Combine(gameFolder, "SS12345678.asset");
            asset.Save(assetPath);

            var startupTimer = Stopwatch.StartNew();
            using var form = new MainForm(new AppSettings());
            GetField<TextBox>(form, "_gameDataPathBox").Text = gameData;
            form.Show();
            Application.DoEvents();
            startupTimer.Stop();

            TabControl tabs = GetField<TabControl>(form, "_tabs");
            Button scanButton = GetField<Button>(form, "_scanGamesButton");
            TabPage gameDataTab = FindContainingTabPage(scanButton);
            tabs.SelectedTab = gameDataTab;
            ComboBox gameSelector = GetField<ComboBox>(form, "_gameSelector");
            TextBox titleIdInput = GetField<TextBox>(form, "_titleIdBox");
            var scanTimer = Stopwatch.StartNew();
            scanButton.PerformClick();
            bool scanCompleted = WaitUntil(
                () => gameSelector.Items.Count == 1 &&
                      titleIdInput.Text.Equals("12345678", StringComparison.OrdinalIgnoreCase),
                TimeSpan.FromSeconds(15));
            scanTimer.Stop();
            Assert.True(scanCompleted, "The fixture GameData scan did not complete.");

            TabPage screenshotTab = tabs.TabPages.Cast<TabPage>().Single(page => page.Text == "Screenshots");
            TabPage otherTab = tabs.TabPages.Cast<TabPage>().First(page => page.Text != "Screenshots");
            ComboBox selector = GetField<ComboBox>(form, "_screenshotSelector");
            var coldTimer = Stopwatch.StartNew();
            tabs.SelectedTab = screenshotTab;
            Application.DoEvents();
            if (typeof(MainForm).GetField("_loadedScreenshotsFile", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.GetValue(form) is not AssetFile)
            {
                MethodInfo load = typeof(MainForm).GetMethod("LoadScreenshotsAsset", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("LoadScreenshotsAsset was not found.");
                object?[] coldLoadArguments = load.GetParameters().Length == 2
                    ? new object?[] { true, false }
                    : new object?[] { true };
                load.Invoke(form, coldLoadArguments);
            }
            Application.DoEvents();
            coldTimer.Stop();

            Assert.NotNull(GetField<PictureBox>(form, "_screenshotPreview").Image);
            selector.SelectedIndex = 7;
            Application.DoEvents();

            using Process process = Process.GetCurrentProcess();
            ResourceSnapshot before = Capture(process);
            var cycleTimes = new List<double>(30);
            for (int cycle = 0; cycle < 30; cycle++)
            {
                tabs.SelectedTab = otherTab;
                var timer = Stopwatch.StartNew();
                tabs.SelectedTab = screenshotTab;
                Application.DoEvents();
                timer.Stop();
                cycleTimes.Add(timer.Elapsed.TotalMilliseconds);
            }
            ResourceSnapshot after = Capture(process);

            double[] ordered = cycleTimes.OrderBy(value => value).ToArray();
            var report = new
            {
                commit = Environment.GetEnvironmentVariable("GITHUB_SHA"),
                os = Environment.OSVersion.ToString(),
                runtime = Environment.Version.ToString(),
                installedRamMiB = TryGetInstalledMemoryMiB(),
                scenario = "1 GameData title; 20 BC3 screenshots at 320x180; 30 cached tab navigation cycles; selected slot 8",
                startupMilliseconds = Math.Round(startupTimer.Elapsed.TotalMilliseconds, 2),
                gameDataScanMilliseconds = Math.Round(scanTimer.Elapsed.TotalMilliseconds, 2),
                assetBytes = new FileInfo(assetPath).Length,
                coldLoadMilliseconds = Math.Round(coldTimer.Elapsed.TotalMilliseconds, 2),
                cachedNavigationMedianMilliseconds = Math.Round(ordered[ordered.Length / 2], 2),
                cachedNavigationP95Milliseconds = Math.Round(ordered[(int)Math.Ceiling(ordered.Length * 0.95) - 1], 2),
                cycles = cycleTimes.Count,
                selectedScreenshotIndexAfterCycles = selector.SelectedIndex,
                workingSetBeforeMiB = Math.Round(before.WorkingSetBytes / 1048576d, 2),
                workingSetAfterMiB = Math.Round(after.WorkingSetBytes / 1048576d, 2),
                privateBytesBeforeMiB = Math.Round(before.PrivateBytes / 1048576d, 2),
                privateBytesAfterMiB = Math.Round(after.PrivateBytes / 1048576d, 2),
                managedHeapBeforeMiB = Math.Round(before.ManagedHeapBytes / 1048576d, 2),
                managedHeapAfterMiB = Math.Round(after.ManagedHeapBytes / 1048576d, 2),
                gdiObjectsBefore = before.GdiObjects,
                gdiObjectsAfter = after.GdiObjects,
                userObjectsBefore = before.UserObjects,
                userObjectsAfter = after.UserObjects
            };
            string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
            Console.WriteLine("AURORIX_PERFORMANCE_BASELINE " + json);
            string? resultsDirectory = Environment.GetEnvironmentVariable("AURORIX_TEST_RESULTS_DIR");
            if (!string.IsNullOrWhiteSpace(resultsDirectory))
            {
                Directory.CreateDirectory(resultsDirectory);
                File.WriteAllText(
                    Path.Combine(resultsDirectory, "screenshot-performance-baseline.json"),
                    json);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA", previousSkipMetadata);
            Environment.SetEnvironmentVariable("APPDATA", previousAppData);
            Environment.SetEnvironmentVariable("AURORIX_UI_TEST_LOCAL_APP_DATA_DIRECTORY", previousLocalAppData);
            AppSettings.IsUiTestMode = previousUiTestMode;
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static TabPage FindContainingTabPage(Control control)
    {
        for (Control? current = control; current is not null; current = current.Parent)
        {
            if (current is TabPage page)
                return page;
        }

        throw new InvalidOperationException("The GameData scan button is not hosted in a tab page.");
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            if (condition())
                return true;
            Thread.Sleep(10);
        }

        Application.DoEvents();
        return condition();
    }

    private static ResourceSnapshot Capture(Process process)
    {
        process.Refresh();
        return new ResourceSnapshot(
            process.WorkingSet64,
            process.PrivateMemorySize64,
            GC.GetTotalMemory(forceFullCollection: false),
            GetGuiResources(process.Handle, 0),
            GetGuiResources(process.Handle, 1));
    }

    private static long? TryGetInstalledMemoryMiB() =>
        GetPhysicallyInstalledSystemMemory(out ulong memoryKiB)
            ? (long)(memoryKiB / 1024)
            : null;

    private static T GetField<T>(object instance, string name) where T : class =>
        (T)(instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(instance) ?? throw new InvalidOperationException($"Field '{name}' was not found."));

    private sealed record ResourceSnapshot(
        long WorkingSetBytes,
        long PrivateBytes,
        long ManagedHeapBytes,
        uint GdiObjects,
        uint UserObjects);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetGuiResources(IntPtr process, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);
}
