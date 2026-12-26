using AuroraAssetTool.AssetFormat;
using AuroraAssetTool.Forms;

namespace AuroraAssetTool;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        bool isUiTestMode = args.Contains("--ui-test", StringComparer.OrdinalIgnoreCase);
        bool isSplashPreview = args.Contains("--splash-preview", StringComparer.OrdinalIgnoreCase);
        AppSettings.IsUiTestMode = isUiTestMode || isSplashPreview;
        var settings = AppSettings.Load();

        if (isSplashPreview)
        {
            using var splashPreview = new SplashForm(settings.DarkMode, skipConnectivityCheck: true);
            splashPreview.ShowDialog();
            return;
        }

        // UI automation launches the real application but skips the network-dependent
        // welcome screen so startup tests remain deterministic and do not require internet.
        if (isUiTestMode)
        {
            // UI tests can point service requests at local fixture servers. Normal launches
            // never read these test-only environment variables.
            XboxUnityClient? xboxUnity = null;
            string? xboxUnityBaseUrl = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_XBOXUNITY_BASE_URL");
            string? archiveBaseUrl = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_ARCHIVE_BASE_URL");
            if (Uri.TryCreate(xboxUnityBaseUrl, UriKind.Absolute, out var xboxUnityBaseUri))
            {
                Uri? archiveBaseUri = Uri.TryCreate(archiveBaseUrl, UriKind.Absolute, out var parsedArchiveBaseUri)
                    ? parsedArchiveBaseUri
                    : null;
                xboxUnity = new XboxUnityClient(xboxUnityBaseUri, archiveBaseUri: archiveBaseUri);
            }

            X360DbClient? x360Db = null;
            string? x360DbBaseUrl = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_X360DB_BASE_URL");
            if (Uri.TryCreate(x360DbBaseUrl, UriKind.Absolute, out var x360DbBaseUri))
                x360Db = new X360DbClient(x360DbBaseUri, x360DbBaseUri);

            OriginalXboxArtworkClient? originalXboxArtwork = null;
            string? originalArtworkBaseUrl = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_ORIGINAL_XBOX_ARTWORK_BASE_URL");
            if (Uri.TryCreate(originalArtworkBaseUrl, UriKind.Absolute, out var originalArtworkBaseUri))
                originalXboxArtwork = new OriginalXboxArtworkClient(originalArtworkBaseUri);

            Application.Run(new MainForm(settings, xboxUnity, x360Db, originalXboxArtworkClient: originalXboxArtwork));
            return;
        }

        using var splash = new SplashForm(settings.DarkMode);
        splash.ShowDialog();
        if (!splash.Continue) return;

        Application.Run(new MainForm(settings));
    }
}
