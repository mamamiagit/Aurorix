using AuroraAssetTool.Forms;

namespace AuroraAssetTool;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        var settings = AppSettings.Load();

        // UI automation starts the real main form directly. The welcome screen can perform
        // network-dependent startup work and is not the surface the smoke test is validating.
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
