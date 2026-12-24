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
            Application.Run(new MainForm(settings));
            return;
        }

        using var splash = new SplashForm(settings.DarkMode);
        splash.ShowDialog();
        if (!splash.Continue) return;

        Application.Run(new MainForm(settings));
    }
}
