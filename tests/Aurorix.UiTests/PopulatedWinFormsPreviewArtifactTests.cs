using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using AuroraAssetTool.AssetFormat;
using FlaUI.Core;
using Application = FlaUI.Core.Application;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aurorix.UiTests;

[CollectionDefinition("Aurorix populated UI preview", DisableParallelization = true)]
public sealed class PopulatedUiPreviewCollection { }

[Collection("Aurorix populated UI preview")]
public sealed class PopulatedWinFormsPreviewArtifactTests
{
    [Fact]
    public void Captures_populated_game_artwork_online_assets_and_advanced_views_in_both_themes()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                RunPreviewCapture(darkMode: false);
                RunPreviewCapture(darkMode: true);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(5)),
            "Populated WinForms preview capture did not finish within five minutes.");
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunPreviewCapture(bool darkMode)
    {
        string themeName = darkMode ? "dark" : "light";
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the built Aurorix.exe.");
        string root = Path.Combine(Path.GetTempPath(), "AurorixPopulatedPreview", Guid.NewGuid().ToString("N"));
        string appData = Path.Combine(root, "AppData");
        string gameData = Path.Combine(root, "Data", "GameData");
        string databaseFolder = Path.Combine(root, "Data", "Databases");
        string databasePath = Path.Combine(databaseFolder, "content.db");
        string usbRoot = Path.Combine(root, "USB");
        string usbGameData = Path.Combine(usbRoot, "Apps", "Aurora", "Data", "GameData");
        string output = Path.Combine(
            Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") ?? Directory.GetCurrentDirectory(),
            "TestResults", "Aurorix-preview");

        Directory.CreateDirectory(appData);
        string settingsDirectory = Path.Combine(appData, "AuroraAssetTool");
        Directory.CreateDirectory(settingsDirectory);
        File.WriteAllText(
            Path.Combine(settingsDirectory, "settings.json"),
            JsonSerializer.Serialize(new
            {
                DarkMode = darkMode,
                AutoResizeCoverArt = true,
                UseCompression = true,
            }));
        Directory.CreateDirectory(gameData);
        Directory.CreateDirectory(databaseFolder);
        Directory.CreateDirectory(usbGameData);
        Directory.CreateDirectory(output);

        const string modernWarfareTitleId = "41560817";
        const string haloTitleId = "4D5307E6";
        const string gtaTitleId = "545408A7";
        CreateGameFixture(gameData, $"{modernWarfareTitleId}_00000010",
            "Call of Duty: Modern Warfare 2", Color.FromArgb(36, 59, 91), Color.FromArgb(229, 173, 73));
        CreateGameFixture(gameData, $"{haloTitleId}_00000010",
            "Halo 3", Color.FromArgb(43, 91, 101), Color.FromArgb(211, 207, 170));
        CreateGameFixture(gameData, $"{gtaTitleId}_00000010",
            "Grand Theft Auto V", Color.FromArgb(67, 86, 66), Color.FromArgb(221, 192, 111));
        CreateGameFixture(usbGameData, $"{haloTitleId}_00000011",
            "Halo 3 USB fixture", Color.FromArgb(75, 79, 99), Color.FromArgb(190, 203, 210));
        CreateContentDatabaseFixture(databasePath);

        using var coverServer = new CoverProviderFixtureServer(
            CreateImageBytes(new Size(480, 720), "Call of Duty: Modern Warfare 2", "ONLINE COVER TEST",
                Color.FromArgb(34, 56, 84), Color.FromArgb(232, 177, 82), 2, portrait: true));

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add("--ui-test");
        startInfo.Environment["APPDATA"] = appData;
        // Prove the published app is self-contained. The UI test runner still has its own
        // .NET runtime, but the launched Aurorix process must not discover that installation.
        string unavailableRuntime = Path.Combine(root, "NoInstalledDotNetRuntime");
        startInfo.Environment["DOTNET_ROOT"] = unavailableRuntime;
        startInfo.Environment["DOTNET_ROOT_X64"] = unavailableRuntime;
        startInfo.Environment["DOTNET_MULTILEVEL_LOOKUP"] = "0";
        startInfo.Environment["AURORIX_UI_TEST_SETTINGS_DIRECTORY"] = appData;
        startInfo.Environment["AURORIX_UI_TEST_USB_ROOT"] = usbRoot;
        startInfo.Environment["AURORIX_UI_TEST_GAME_NAMES"] = JsonSerializer.Serialize(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [modernWarfareTitleId] = "Call of Duty: Modern Warfare 2",
                [haloTitleId] = "Halo 3",
                [gtaTitleId] = "Grand Theft Auto V",
            });
        startInfo.Environment["AURORIX_UI_TEST_XBOXUNITY_BASE_URL"] =
            new Uri(coverServer.BaseUri, "Resources/Lib/").AbsoluteUri;
        startInfo.Environment["AURORIX_UI_TEST_ARCHIVE_BASE_URL"] =
            new Uri(coverServer.BaseUri, "Archive/").AbsoluteUri;
        startInfo.Environment["AURORIX_UI_TEST_X360DB_BASE_URL"] =
            new Uri(coverServer.BaseUri, "x360db/").AbsoluteUri.TrimEnd('/');
        startInfo.Environment["AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA"] = "1";

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Aurorix for the populated preview.");
        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30))
                ?? throw new InvalidOperationException("Aurorix main window did not appear.");

            // The hosted Windows runner's default desktop is shorter than the app's
            // 700-pixel startup size. Maximize before capture so the preview evidence
            // includes the complete client area instead of clipping the bottom status bar.
            window.Patterns.Window.Pattern.SetWindowVisualState(WindowVisualState.Maximized);
            Thread.Sleep(250);

            var pathBox = Find(window, "GameDataPath");
            var titleIdBox = Find(window, "TitleId");
            pathBox.Patterns.Value.Pattern.SetValue(gameData);
            var scanButton = window.FindFirstDescendant(cf =>
                cf.ByName("Scan For Games").And(cf.ByControlType(ControlType.Button)))
                ?? throw new InvalidOperationException("Scan For Games button was not found.");
            scanButton.Click();

            var scanStatus = Find(window, "GameScanStatus");
            Assert.True(WaitUntil(() => scanStatus.Name.StartsWith("3 game(s) loaded", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(20)),
                $"The sanitized GameData fixture did not load three titles. Status: {scanStatus.Name}");
            Assert.Equal(modernWarfareTitleId, titleIdBox.Patterns.Value.Pattern.Value);

            var coverStatus = Find(window, "CoverStatus");
            Assert.True(WaitUntil(() => coverStatus.Name.Contains("Loaded", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(20)),
                $"The selected game's cover asset did not load. Status: {coverStatus.Name}");
            CaptureWindow(window, output, $"17-main-{themeName}-populated.png");

            SelectTab(window, "Boxart/Cover");
            CaptureWindow(window, output, $"18-cover-artwork-{themeName}-populated.png");
            SelectTab(window, "Background");
            Assert.Contains("Loaded", Find(window, "BackgroundStatus").Name);
            CaptureWindow(window, output, $"19-background-artwork-{themeName}-populated.png");
            SelectTab(window, "Icon/Banner");
            Assert.Contains("Loaded", Find(window, "IconBannerStatus").Name);
            CaptureWindow(window, output, $"20-icon-banner-{themeName}-populated.png");
            SelectTab(window, "Screenshots");
            Assert.Contains("Loaded", Find(window, "ScreenshotStatus").Name);
            CaptureWindow(window, output, $"21-screenshots-{themeName}-populated.png");

            SelectTab(window, "Online Assets");
            Find(window, "SearchCovers").Click();
            var coverCounter = Find(window, "CoverCounter");
            Assert.True(WaitUntil(() => coverCounter.Name == "1 of 1", TimeSpan.FromSeconds(20)),
                $"The local XboxUnity fixture did not populate a cover. Counter: {coverCounter.Name}");
            Assert.True(WaitUntil(() => Find(window, "UseThisCover").IsEnabled, TimeSpan.FromSeconds(10)),
                "Use this cover remained disabled after the local cover image loaded.");
            Assert.Contains("Found 1 cover", Find(window, "OnlineAssetsStatus").Name);
            CaptureWindow(window, output, $"22-online-assets-{themeName}-populated.png");
            SelectTab(window, "Advanced");
            SelectTab(window, "Database");
            Find(window, "LoadContentDatabase").Click();
            var databaseGrid = Find(window, "DatabaseGrid");
            Assert.True(WaitUntil(() => databaseGrid.FindAllDescendants().Any(), TimeSpan.FromSeconds(15)),
                "The sanitized content.db fixture did not populate the database grid.");
            CaptureWindow(window, output, $"28-advanced-database-{themeName}-populated.png");
            SelectTab(window, "Metadata");
            CaptureWindow(window, output, $"29-advanced-metadata-{themeName}-populated.png");

        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    if (!process.WaitForExit(5000))
                        process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException) { }
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static AutomationElement Find(Window window, string automationId) =>
        window.FindFirstDescendant(cf => cf.ByAutomationId(automationId))
        ?? throw new InvalidOperationException($"UI element '{automationId}' was not found.");

    private static void SelectTab(Window window, string tabName)
    {
        var tab = window.FindFirstDescendant(cf =>
            cf.ByName(tabName).And(cf.ByControlType(ControlType.TabItem)))
            ?? throw new InvalidOperationException($"Tab '{tabName}' was not found.");
        tab.Click();
        Thread.Sleep(150);
    }

    private static void CreateContentDatabaseFixture(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE Games (
                Id INTEGER PRIMARY KEY,
                TitleID TEXT NOT NULL,
                TitleName TEXT NOT NULL,
                Publisher TEXT NOT NULL,
                Developer TEXT NOT NULL,
                ReleaseDate TEXT NOT NULL,
                Description TEXT NOT NULL
            );
            INSERT INTO Games (TitleID, TitleName, Publisher, Developer, ReleaseDate, Description)
            VALUES
              ('41560817', 'Call of Duty: Modern Warfare 2', 'Activision', 'Infinity Ward', '2009-11-10', 'Sanitized UI preview record.'),
              ('4D5307E6', 'Halo 3', 'Microsoft Game Studios', 'Bungie', '2007-09-25', 'Sanitized UI preview record.'),
              ('545408A7', 'Grand Theft Auto V', 'Rockstar Games', 'Rockstar North', '2013-09-17', 'Sanitized UI preview record.');
            """;
        command.ExecuteNonQuery();
    }

    private static void CreateGameFixture(string gameData, string folderName, string title, Color primary, Color secondary)
    {
        string folder = Path.Combine(gameData, folderName);
        Directory.CreateDirectory(folder);
        string titleId = folderName[..8];

        var iconAndBanner = AssetFile.CreateNew();
        using (var icon = CreateFixtureImage(new Size(256, 256), title, "ICON", primary, secondary, 1, false))
            iconAndBanner.ReplaceImage(AssetType.Icon, icon, useCompression: false);
        using (var banner = CreateFixtureImage(new Size(760, 140), title, "AURORIX UI TEST FIXTURE", secondary, primary, 2, false))
            iconAndBanner.ReplaceImage(AssetType.Banner, banner, useCompression: false);
        iconAndBanner.Save(Path.Combine(folder, $"GL{titleId}.asset"));

        CreateArtworkAsset(Path.Combine(folder, $"GC{titleId}.asset"), AssetType.Boxart,
            new Size(320, 480), title, "BOX ART TEST FIXTURE", primary, secondary, 3, true);
        CreateArtworkAsset(Path.Combine(folder, $"BK{titleId}.asset"), AssetType.Background,
            new Size(1280, 720), title, "BACKGROUND TEST FIXTURE", secondary, primary, 4, false);

        var screenshots = AssetFile.CreateNew();
        for (int index = 0; index < 3; index++)
        {
            using var screenshot = CreateFixtureImage(
                new Size(960, 540), title, $"SANITIZED GAMEPLAY SCENE {index + 1}",
                Color.FromArgb(Math.Min(255, primary.R + index * 12),
                    Math.Min(255, primary.G + index * 10), Math.Min(255, primary.B + index * 8)),
                secondary, index + 5, false);
            screenshots.ReplaceImage((AssetType)(1u << (5 + index)), screenshot, useCompression: false);
        }
        screenshots.Save(Path.Combine(folder, $"SS{titleId}.asset"));
    }

    private static void CreateArtworkAsset(string path, AssetType type, Size size, string title,
        string label, Color primary, Color secondary, int variant, bool portrait)
    {
        using var image = CreateFixtureImage(size, title, label, primary, secondary, variant, portrait);
        var asset = AssetFile.CreateNew();
        asset.ReplaceImage(type, image, useCompression: false);
        asset.Save(path);
    }

    private static byte[] CreateImageBytes(Size size, string title, string label,
        Color primary, Color secondary, int variant, bool portrait)
    {
        using var image = CreateFixtureImage(size, title, label, primary, secondary, variant, portrait);
        using var stream = new MemoryStream();
        image.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static Bitmap CreateFixtureImage(Size size, string title, string label,
        Color primary, Color secondary, int variant, bool portrait)
    {
        var bitmap = new Bitmap(size.Width, size.Height);
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;

        using (var gradient = new LinearGradientBrush(new Rectangle(0, 0, size.Width, size.Height),
            primary, Color.FromArgb(Math.Max(0, primary.R - 28), Math.Max(0, primary.G - 28),
                Math.Max(0, primary.B - 28)), LinearGradientMode.Vertical))
            graphics.FillRectangle(gradient, 0, 0, size.Width, size.Height);

        using var accent = new SolidBrush(Color.FromArgb(220, secondary));
        using var highlight = new SolidBrush(Color.FromArgb(110, Color.White));
        using var shadow = new SolidBrush(Color.FromArgb(120, Color.Black));
        graphics.FillPolygon(accent, new[]
        {
            new Point(size.Width * 2 / 3, 0), new Point(size.Width, 0),
            new Point(size.Width, size.Height), new Point(size.Width / 2, size.Height),
        });
        graphics.FillEllipse(highlight, size.Width / 2 - size.Width / 8,
            size.Height / 8 + variant * 3, size.Width / 3, size.Width / 3);
        graphics.FillRectangle(shadow, 0, size.Height * 2 / 3, size.Width, size.Height / 3);

        using var titleFont = new Font("Segoe UI", Math.Max(12, size.Width / (portrait ? 16f : 28f)), FontStyle.Bold);
        using var labelFont = new Font("Segoe UI", Math.Max(8, size.Width / (portrait ? 38f : 55f)), FontStyle.Bold);
        graphics.DrawString(title.ToUpperInvariant(), titleFont, Brushes.White,
            new RectangleF(size.Width * .07f, size.Height * (portrait ? .43f : .38f),
                size.Width * .86f, size.Height * (portrait ? .31f : .34f)));
        graphics.DrawString(label.ToUpperInvariant(), labelFont, Brushes.White,
            new RectangleF(size.Width * .07f, size.Height * .86f, size.Width * .86f, size.Height * .08f));
        using var outline = new Pen(Color.FromArgb(190, Color.White), Math.Max(1, size.Width / 280f));
        graphics.DrawRectangle(outline, 18, 18, Math.Max(1, size.Width - 36), Math.Max(1, size.Height - 36));
        return bitmap;
    }

    private sealed class CoverProviderFixtureServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _shutdown = new();
        private readonly byte[] _coverImage;
        private readonly Task _acceptLoop;
        public Uri BaseUri { get; }

        public CoverProviderFixtureServer(byte[] coverImage)
        {
            _coverImage = coverImage;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUri = new Uri($"http://127.0.0.1:{port}/");
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_shutdown.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_shutdown.Token); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                _ = HandleRequestAsync(client);
            }
        }

        private async Task HandleRequestAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                    string? requestLine = await reader.ReadLineAsync(_shutdown.Token);
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(_shutdown.Token))) { }

                    bool info = requestLine?.Contains("/CoverInfo.php", StringComparison.OrdinalIgnoreCase) == true;
                    bool image = requestLine?.Contains("/Cover.php", StringComparison.OrdinalIgnoreCase) == true;
                    bool x360Info = requestLine?.Contains("/x360db/titles/", StringComparison.OrdinalIgnoreCase) == true &&
                        requestLine.Contains("/info.json", StringComparison.OrdinalIgnoreCase);
                    string titleId = requestLine?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .ElementAtOrDefault(1)?.Split('?', 2)[0].Split('/', StringSplitOptions.RemoveEmptyEntries)
                        .LastOrDefault(value => value.Length == 8) ?? string.Empty;
                    string titleName = titleId.ToUpperInvariant() switch
                    {
                        "41560817" => "Call of Duty: Modern Warfare 2",
                        "4D5307E6" => "Halo 3",
                        "545408A7" => "Grand Theft Auto V",
                        _ => "Aurorix Test Game",
                    };
                    byte[] body = info
                        ? Encoding.UTF8.GetBytes(
                            """{"Covers":[{"CoverID":"123456","Rating":5,"Official":true,"Username":"Aurorix UI fixture","FileSize":256,"UploadedDate":"2026-12-27"}]}""")
                        : x360Info
                            ? JsonSerializer.SerializeToUtf8Bytes(new
                            {
                                title = new { full = titleName, reduced = titleName },
                                developer = "Aurorix UI fixture",
                                publisher = "Aurorix UI fixture",
                                release_date = "2026-12-27",
                                description = new { full = "Sanitized local metadata fixture." },
                                artwork = new { }
                            })
                            : image ? _coverImage : Array.Empty<byte>();
                    string status = body.Length > 0 ? "200 OK" : "404 Not Found";
                    string contentType = info || x360Info ? "application/json" : "image/png";
                    byte[] header = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
                    await stream.WriteAsync(header, _shutdown.Token);
                    if (body.Length > 0) await stream.WriteAsync(body, _shutdown.Token);
                    await stream.FlushAsync(_shutdown.Token);
                }
                catch (IOException) { }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
            }
        }

        public void Dispose()
        {
            _shutdown.Cancel();
            _listener.Stop();
            try { _acceptLoop.Wait(TimeSpan.FromSeconds(2)); }
            catch (AggregateException) { }
            _shutdown.Dispose();
        }
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(100);
        }
        return condition();
    }

    private static void CaptureWindow(Window window, string output, string fileName)
    {
        IntPtr handle = new(window.Properties.NativeWindowHandle.Value);
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out WindowRect bounds))
            throw new InvalidOperationException("Could not determine the Aurorix window bounds.");
        int width = bounds.Right - bounds.Left;
        int height = bounds.Bottom - bounds.Top;
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("Aurorix window has invalid dimensions.");

        using var bitmap = new Bitmap(width, height);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, new Size(width, height));
        bitmap.Save(Path.Combine(output, fileName), ImageFormat.Png);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect { public int Left; public int Top; public int Right; public int Bottom; }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out WindowRect lpRect);
}
