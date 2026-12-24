using AuroraAssetTool.AssetFormat;
using AuroraAssetTool.Forms;

namespace AuroraAssetTool;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        var settings = AppSettings.Load();

        // UI automation launches the real application but skips the network-dependent
        // welcome screen so startup tests remain deterministic and do not require internet.
        if (args.Contains("--ui-test", StringComparer.OrdinalIgnoreCase))
        {
            // UI tests can point service requests at local fixture servers. Normal launches
            // never read these test-only environment variables.
            XboxUnityClient? xboxUnity = null;
            string? xboxUnityBaseUrl = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_XBOXUNITY_BASE_URL");
            if (Uri.TryCreate(xboxUnityBaseUrl, UriKind.Absolute, out var xboxUnityBaseUri))
                xboxUnity = new XboxUnityClient(xboxUnityBaseUri);

            X360DbClient? x360Db = null;
            string? x360DbBaseUrl = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_X360DB_BASE_URL");
            if (Uri.TryCreate(x360DbBaseUrl, UriKind.Absolute, out var x360DbBaseUri))
                x360Db = new X360DbClient(x360DbBaseUri, x360DbBaseUri);

            string? diagnosticPath = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_DIAGNOSTIC_PATH");
            if (!string.IsNullOrWhiteSpace(diagnosticPath))
            {
                File.WriteAllText(diagnosticPath,
                    $"Args: {string.Join(" | ", args)}{Environment.NewLine}" +
                    $"APPDATA: {Environment.GetEnvironmentVariable("APPDATA")}{Environment.NewLine}" +
                    $"XboxUnity: {xboxUnityBaseUrl ?? "<null>"}{Environment.NewLine}" +
                    $"XboxUnity client created: {xboxUnity is not null}{Environment.NewLine}" +
                    $"X360Db: {x360DbBaseUrl ?? "<null>"}{Environment.NewLine}" +
                    $"X360Db client created: {x360Db is not null}{Environment.NewLine}" +
                    $"Settings directory: {Environment.GetEnvironmentVariable("AURORIX_UI_TEST_SETTINGS_DIRECTORY") ?? "<null>"}{Environment.NewLine}");
            }

            Application.Run(new MainForm(settings, xboxUnity, x360Db));
            return;
        }

        using var splash = new SplashForm(settings.DarkMode);
        splash.ShowDialog();
        if (!splash.Continue) return;

        Application.Run(new MainForm(settings));
    }
}
