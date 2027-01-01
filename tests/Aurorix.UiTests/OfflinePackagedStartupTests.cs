using System.Diagnostics;
using System.Runtime.ExceptionServices;
using FlaUI.Core;
using Application = FlaUI.Core.Application;
using FlaUI.UIA3;
using Xunit;

namespace Aurorix.UiTests;

public sealed class OfflinePackagedStartupTests
{
    [Fact]
    public void Published_executable_starts_offline_and_retains_settings_after_replacement()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunOfflineStartupAndReplacement(); }
            catch (Exception ex) { failure = ex; }
        })
        {
            IsBackground = true,
            Name = "Aurorix offline packaged startup verification",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)),
            "Offline packaged startup verification did not finish within two minutes.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void RunOfflineStartupAndReplacement()
    {
        string executable = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_EXE")
            ?? throw new InvalidOperationException("AURORIX_UI_TEST_EXE must point to the published Aurorix.exe.");
        Assert.True(File.Exists(executable), $"Published executable was not found: {executable}");

        string profile = Path.Combine(
            Path.GetTempPath(),
            "Aurorix Offline Profile - spaces - 漢字",
            Guid.NewGuid().ToString("N"));
        string legacySettingsDirectory = Path.Combine(profile, "AuroraAssetTool");
        Directory.CreateDirectory(legacySettingsDirectory);
        string legacySettingsPath = Path.Combine(legacySettingsDirectory, "settings.json");
        string legacyCacheDirectory = Path.Combine(legacySettingsDirectory, "MetadataCache");
        Directory.CreateDirectory(legacyCacheDirectory);
        File.WriteAllText(Path.Combine(legacyCacheDirectory, "MobCatsOGXboxTitleIDs-v2.db"), "legacy database cache");
        File.WriteAllText(Path.Combine(legacyCacheDirectory, "XboxWorldwideGameInfo.xlsx"), "legacy workbook cache");
        string settingsPath = Path.Combine(profile, "Aurorix", "settings.json");
        const string settingsJson = """
            {
              "DarkMode": true,
              "AutoResizeCoverArt": false,
              "UseCompression": false,
              "ThemeAccentColor": "#2D7DD2",
              "RememberWindowState": false,
              "BackupRetentionCount": 7,
              "IgdbClientId": "legacy-id",
              "IgdbClientSecret": "legacy-plaintext-secret",
              "ProtectedIgdbClientSecret": "obsolete-protected-value"
            }
            """;
        File.WriteAllText(legacySettingsPath, settingsJson);

        try
        {
            StartAndClose(executable, profile);
            AssertSettingsRetained(settingsPath);
            AssertLegacySettingsSanitized(legacySettingsPath);
            Assert.Equal("legacy database cache", File.ReadAllText(Path.Combine(profile, "Aurorix", "MetadataCache", "MobCatsOGXboxTitleIDs-v2.db")));
            Assert.Equal("legacy workbook cache", File.ReadAllText(Path.Combine(profile, "Aurorix", "MetadataCache", "XboxWorldwideGameInfo.xlsx")));

            // Simulate replacing the installed executable while it is closed. Preferences
            // remain in the user profile and must still be present after the replacement.
            string updatePayload = Path.Combine(profile, "Aurorix-update.exe");
            File.Copy(executable, updatePayload);
            ReplaceExecutableWithRetry(updatePayload, executable);

            StartAndClose(executable, profile);
            AssertSettingsRetained(settingsPath);
            AssertLegacySettingsSanitized(legacySettingsPath);
        }
        finally
        {
            try { Directory.Delete(profile, recursive: true); }
            catch (IOException) { /* best-effort cleanup after process shutdown */ }
            catch (UnauthorizedAccessException) { /* best-effort cleanup after process shutdown */ }
        }
    }

    private static void ReplaceExecutableWithRetry(string source, string destination)
    {
        // Windows security scanners can briefly retain a handle after the app exits.
        // Retry sharing violations so the test validates replacement behavior, not scan timing.
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                File.Copy(source, destination, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 19)
            {
                Thread.Sleep(250);
            }
        }

        throw new IOException("The published executable remained locked after the application exited.");
    }

    private static void StartAndClose(string executable, string profile)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add("--ui-test");
        startInfo.Environment["APPDATA"] = profile;
        startInfo.Environment["LOCALAPPDATA"] = profile;
        startInfo.Environment["AURORIX_UI_TEST_LOCAL_APP_DATA_DIRECTORY"] = profile;
        startInfo.Environment["AURORIX_UI_TEST_SETTINGS_DIRECTORY"] = profile;

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start the published Aurorix executable.");
        int processId = process.Id;

        try
        {
            using var application = Application.Attach(process);
            using var automation = new UIA3Automation();
            var window = application.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);
            Assert.Equal("Aurorix", window!.Name);

            using var closeProcess = Process.GetProcessById(processId);
            Assert.True(closeProcess.CloseMainWindow(), "Aurorix did not expose a closeable main window.");
            Assert.True(closeProcess.WaitForExit(15000),
                "Aurorix did not shut down cleanly after the offline startup check.");
        }
        finally
        {
            try
            {
                using var cleanupProcess = Process.GetProcessById(processId);
                if (!cleanupProcess.HasExited)
                {
                    cleanupProcess.Kill(entireProcessTree: true);
                    cleanupProcess.WaitForExit(10000);
                }
            }
            catch (ArgumentException)
            {
                // The application already exited.
            }
        }
    }

    private static void AssertSettingsRetained(string settingsPath)
    {
        Assert.True(File.Exists(settingsPath), "Aurorix settings disappeared from the isolated Unicode profile.");
        using var settings = System.Text.Json.JsonDocument.Parse(File.ReadAllText(settingsPath));
        Assert.True(settings.RootElement.GetProperty("DarkMode").GetBoolean());
        Assert.False(settings.RootElement.GetProperty("AutoResizeCoverArt").GetBoolean());
        Assert.False(settings.RootElement.GetProperty("UseCompression").GetBoolean());
        Assert.Equal("#2D7DD2", settings.RootElement.GetProperty("ThemeAccentColor").GetString());
        Assert.Equal(7, settings.RootElement.GetProperty("BackupRetentionCount").GetInt32());
        Assert.False(settings.RootElement.TryGetProperty("IgdbClientId", out _));
        Assert.False(settings.RootElement.TryGetProperty("IgdbClientSecret", out _));
        Assert.False(settings.RootElement.TryGetProperty("ProtectedIgdbClientSecret", out _));
    }

    private static void AssertLegacySettingsSanitized(string legacySettingsPath)
    {
        string json = File.ReadAllText(legacySettingsPath);
        Assert.DoesNotContain("IgdbClientId", json, StringComparison.Ordinal);
        Assert.DoesNotContain("IgdbClientSecret", json, StringComparison.Ordinal);
        Assert.DoesNotContain("ProtectedIgdbClientSecret", json, StringComparison.Ordinal);
        Assert.DoesNotContain("legacy-plaintext-secret", json, StringComparison.Ordinal);
    }
}
