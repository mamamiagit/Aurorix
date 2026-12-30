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
        AppSettings.IsUiTestMode = isUiTestMode;
        var settings = AppSettings.Load(out string? settingsLoadWarning);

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

            Application.Run(new MainForm(settings, xboxUnity, x360Db, originalXboxArtworkClient: originalXboxArtwork, settingsLoadWarning: settingsLoadWarning));
            return;
        }

        // Keep startup local and immediate. Network-backed metadata and artwork lookups remain
        // lazy and run only after the user starts the related workflow.
        Application.Run(new MainForm(settings, settingsLoadWarning: settingsLoadWarning));
    }
}
