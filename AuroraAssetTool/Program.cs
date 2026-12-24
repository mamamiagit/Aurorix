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
            // UI tests can point XboxUnity requests at a local fixture server. Normal launches
            // always use the production endpoint and never read this test-only argument.
            int baseUrlIndex = Array.FindIndex(args,
                arg => arg.Equals("--xboxunity-base-url", StringComparison.OrdinalIgnoreCase));
            XboxUnityClient? xboxUnity = null;
            if (baseUrlIndex >= 0 && baseUrlIndex + 1 < args.Length)
                xboxUnity = new XboxUnityClient(new Uri(args[baseUrlIndex + 1], UriKind.Absolute));

            int x360DbBaseUrlIndex = Array.FindIndex(args,
                arg => arg.Equals("--x360db-base-url", StringComparison.OrdinalIgnoreCase));
            X360DbClient? x360Db = null;
            if (x360DbBaseUrlIndex >= 0 && x360DbBaseUrlIndex + 1 < args.Length)
            {
                var x360DbBaseUri = new Uri(args[x360DbBaseUrlIndex + 1], UriKind.Absolute);
                x360Db = new X360DbClient(x360DbBaseUri, x360DbBaseUri);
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
