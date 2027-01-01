using System.Diagnostics;
using Aurorix.AssetFormat;
using System.Drawing;
using System.Windows.Forms;

namespace Aurorix.Forms;

/// <summary>Dedicated, persistent preferences dialog for Aurorix.</summary>
internal sealed class SettingsForm : Form
{
    private readonly AppSettings _working;
    private readonly AppSettings _target;
    private readonly Action? _importOfflineGameLists;
    private readonly Func<Task>? _updateOfflineGameLists;
    private readonly TabControl _sections = new() { Dock = DockStyle.Fill, Multiline = true };
    private readonly ComboBox _themeMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly ComboBox _accentPreset = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly Button _customAccent = new() { Text = "Choose custom color...", AutoSize = true };
    private readonly TextBox _accentHex = new() { Width = 110, MaxLength = 7 };
    private readonly Button _restoreXboxGreen = new() { Text = "Restore Xbox 360 green", AutoSize = true };
    private readonly Panel _accentPreview = new() { Width = 42, Height = 26, BorderStyle = BorderStyle.FixedSingle };
    private readonly CheckBox _bc3Compression = new() { Text = "Use BC3 (DXT5) compression for saved artwork", AutoSize = true };
    private readonly CheckBox _resizeCover = new() { Text = "Automatically resize cover artwork to 900 × 600", AutoSize = true };
    private readonly CheckBox _rememberWindowState = new() { Text = "Remember window size, position, and last selected tab", AutoSize = true };
    private readonly NumericUpDown _backupRetention = new() { Minimum = 1, Maximum = 100, Width = 80 };
    private readonly ListBox _backupList = new() { Width = 560, Height = 130 };
    private string? _databasePath;
    private readonly SqliteTableEditor? _databaseEditor;
    private readonly Action? _databaseRestored;
    private IReadOnlyList<FileInfo> _backupFiles = Array.Empty<FileInfo>();
    private Color _accent;
    private static readonly (string Name, Color Color)[] AccentPresets =
    {
        ("Xbox 360 Classic", ColorTranslator.FromHtml(AppSettings.DefaultAccentColorHex)),
        ("Aurorix Cobalt Circuit", Color.FromArgb(45, 125, 210)),
        ("Nebula Amethyst", Color.FromArgb(142, 88, 190)),
        ("Molten Copper", Color.FromArgb(225, 125, 45)),
        ("Crimson Signal", Color.FromArgb(205, 75, 75)),
        ("Arctic Teal", Color.FromArgb(35, 155, 145)),
    };

    public SettingsForm(AppSettings settings, SqliteTableEditor? databaseEditor = null, Action? databaseRestored = null,
        Action? importOfflineGameLists = null, Func<Task>? updateOfflineGameLists = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _target = settings;
        _databaseEditor = databaseEditor;
        _databaseRestored = databaseRestored;
        _importOfflineGameLists = importOfflineGameLists;
        _updateOfflineGameLists = updateOfflineGameLists;
        _databasePath = databaseEditor?.DatabasePath;
        _working = new AppSettings
        {
            DarkMode = settings.DarkMode,
            AutoResizeCoverArt = settings.AutoResizeCoverArt,
            UseCompression = settings.UseCompression,
            ThemeAccentColor = settings.ThemeAccentColor,
            RememberWindowState = settings.RememberWindowState,
            WindowLeft = settings.WindowLeft,
            WindowTop = settings.WindowTop,
            WindowWidth = settings.WindowWidth,
            WindowHeight = settings.WindowHeight,
            LastSelectedTabIndex = settings.LastSelectedTabIndex,
            BackupRetentionCount = settings.BackupRetentionCount,
        };
        _backupRetention.Value = Math.Clamp(settings.BackupRetentionCount, 1, 100);
        _accent = AppSettings.ParseAccentColor(_working.ThemeAccentColor);

        Text = "Aurorix Settings";
        Name = "AurorixSettings";
        AccessibleName = "Aurorix Settings";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        MinimumSize = new Size(650, 480);
        Size = new Size(760, 560);
        Font = new Font("Segoe UI", 9F);

        BuildSections();
        Controls.Add(BuildFooter());
        ApplyDialogTheme();
        SetAccent(_accent);
    }

    private void BuildSections()
    {
        AddSection("General", BuildGeneralPage());
        AddSection("Appearance", BuildAppearancePage());
        AddSection("Processing", BuildArtworkPage());
        AddSection("GameData & Database", BuildDatabasePage());
        AddSection("Online Services", BuildOnlinePage());
        AddSection("About", BuildAdvancedPage());
        Controls.Add(_sections);
    }

    private void AddSection(string title, Control content)
    {
        var page = new TabPage(title) { Name = title, Padding = new Padding(16), AutoScroll = true };
        content.Dock = DockStyle.Top;
        page.Controls.Add(content);
        _sections.TabPages.Add(page);
    }

    private static Control CreateInfoPage(string heading, string description)
    {
        var panel = new Panel { AutoSize = true, Padding = new Padding(8), MinimumSize = new Size(580, 100) };
        panel.Controls.Add(new Label
        {
            Text = heading,
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 11F),
            Location = new Point(8, 8),
        });
        panel.Controls.Add(new Label
        {
            Text = description,
            AutoSize = true,
            MaximumSize = new Size(570, 0),
            Location = new Point(8, 42),
        });
        return panel;
    }

    private Control BuildGeneralPage()
    {
        var panel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8) };
        panel.Controls.Add(new Label
        {
            Text = "Aurorix stores supported preferences in your user profile. Changes are saved when you select OK; Cancel discards them.",
            AutoSize = true,
            MaximumSize = new Size(590, 0),
        });
        _rememberWindowState.Checked = _working.RememberWindowState;
        panel.Controls.Add(_rememberWindowState);
        var export = new Button { Text = "Export settings...", AutoSize = true };
        export.Click += (_, _) => ExportSettings();
        var import = new Button { Text = "Import settings...", AutoSize = true };
        import.Click += (_, _) => ImportSettings();
        panel.Controls.Add(export);
        panel.Controls.Add(import);
        if (_importOfflineGameLists is not null)
        {
            var importLists = new Button { Text = "Import offline game lists...", AutoSize = true };
            importLists.Click += (_, _) => _importOfflineGameLists();
            panel.Controls.Add(importLists);
        }
        if (_updateOfflineGameLists is not null)
        {
            var updateLists = new Button { Text = "Update online game lists", AutoSize = true };
            updateLists.Click += async (_, _) => await _updateOfflineGameLists();
            panel.Controls.Add(updateLists);
        }
        return panel;
    }

    private void ExportSettings()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "Aurorix settings (*.json)|*.json",
            DefaultExt = "json",
            AddExtension = true,
            FileName = "Aurorix-settings.json",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        try
        {
            SyncWorkingValues();
            SettingsManagementService.ExportSettings(_working, dialog.FileName);
            MessageBox.Show(this, "Settings were exported.", "Export settings", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Settings could not be exported. " + ex.Message, "Export failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ImportSettings()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = "Aurorix settings (*.json)|*.json|JSON files (*.json)|*.json|All files (*.*)|*.*",
            Title = "Import Aurorix settings",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        try
        {
            AppSettings imported = SettingsManagementService.ImportSettings(dialog.FileName);
            _working.DarkMode = imported.DarkMode;
            _working.AutoResizeCoverArt = imported.AutoResizeCoverArt;
            _working.UseCompression = imported.UseCompression;
            _working.ThemeAccentColor = imported.ThemeAccentColor;
            _working.RememberWindowState = imported.RememberWindowState;
            _working.WindowLeft = imported.WindowLeft;
            _working.WindowTop = imported.WindowTop;
            _working.WindowWidth = imported.WindowWidth;
            _working.WindowHeight = imported.WindowHeight;
            _working.LastSelectedTabIndex = imported.LastSelectedTabIndex;
            _working.BackupRetentionCount = imported.BackupRetentionCount;
            _themeMode.SelectedIndex = imported.DarkMode ? 1 : 0;
            _bc3Compression.Checked = imported.UseCompression;
            _resizeCover.Checked = imported.AutoResizeCoverArt;
            _rememberWindowState.Checked = imported.RememberWindowState;
            _backupRetention.Value = Math.Clamp(imported.BackupRetentionCount, 1, 100);
            _accent = AppSettings.ParseAccentColor(imported.ThemeAccentColor);
            _accentPreset.SelectedIndex = Array.FindIndex(AccentPresets, item => item.Color.ToArgb() == _accent.ToArgb());
            ApplyDialogTheme();
            SetAccent(_accent);
            MessageBox.Show(this, "Settings were imported into this dialog. Select OK to apply them.", "Import settings", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The selected settings file could not be imported. " + ex.Message, "Import failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void SyncWorkingValues()
    {
        _working.DarkMode = _themeMode.SelectedIndex == 1;
        _working.UseCompression = _bc3Compression.Checked;
        _working.AutoResizeCoverArt = _resizeCover.Checked;
        _working.RememberWindowState = _rememberWindowState.Checked;
        _working.BackupRetentionCount = (int)_backupRetention.Value;
        _working.ThemeAccentColor = "#" + _accent.R.ToString("X2") + _accent.G.ToString("X2") + _accent.B.ToString("X2");
    }

    private Control BuildAppearancePage()
    {
        var panel = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 7, Padding = new Padding(8) };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.Controls.Add(new Label { Text = "Color mode", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        _themeMode.Items.Add("Light");
        _themeMode.Items.Add("Dark");
        _themeMode.SelectedIndex = _working.DarkMode ? 1 : 0;
        _themeMode.SelectedIndexChanged += (_, _) =>
        {
            _working.DarkMode = _themeMode.SelectedIndex == 1;
            ApplyDialogTheme();
            SetAccent(_accent);
        };
        panel.Controls.Add(_themeMode, 1, 0);
        panel.Controls.Add(new Label
        {
            Text = "Controls the application surfaces, text, menus, and window caption.",
            AutoSize = true,
            MaximumSize = new Size(470, 0),
        }, 1, 1);
        panel.Controls.Add(new Label { Text = "Accent preset", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        foreach (var preset in AccentPresets)
            _accentPreset.Items.Add(preset.Name);
        int selected = Array.FindIndex(AccentPresets, item => item.Color.ToArgb() == _accent.ToArgb());
        _accentPreset.SelectedIndex = selected;
        _accentPreset.SelectedIndexChanged += (_, _) =>
        {
            if (_accentPreset.SelectedIndex >= 0)
                SetAccent(AccentPresets[_accentPreset.SelectedIndex].Color);
        };
        panel.Controls.Add(_accentPreset, 1, 2);

        panel.Controls.Add(new Label { Text = "Custom HEX", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        var hexRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        _accentHex.Text = ToHex(_accent);
        var applyHex = new Button { Text = "Apply", AutoSize = true };
        applyHex.Click += (_, _) => ApplyAccentHex();
        _accentHex.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { ApplyAccentHex(); e.SuppressKeyPress = true; } };
        hexRow.Controls.Add(_accentHex);
        hexRow.Controls.Add(applyHex);
        panel.Controls.Add(hexRow, 1, 3);

        panel.Controls.Add(new Label { Text = "Custom color", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 4);
        foreach (var preset in AccentPresets)
            _accentPreset.Items.Add(preset.Name);
        int selected = Array.FindIndex(AccentPresets, item => item.Color.ToArgb() == _accent.ToArgb());
        _accentPreset.SelectedIndex = selected;
        _accentPreset.SelectedIndexChanged += (_, _) =>
        {
            if (_accentPreset.SelectedIndex >= 0)
                SetAccent(AccentPresets[_accentPreset.SelectedIndex].Color);
        };
        panel.Controls.Add(_accentPreset, 1, 0);

        panel.Controls.Add(new Label { Text = "Custom color", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        _customAccent.Click += (_, _) =>
        {
            using var picker = new ColorDialog { Color = _accent, FullOpen = true, AnyColor = true };
            if (picker.ShowDialog(this) == DialogResult.OK)
            {
                _accentPreset.SelectedIndex = -1;
                SetAccent(picker.Color);
            }
        };
        panel.Controls.Add(_customAccent, 1, 4);
        _restoreXboxGreen.Click += (_, _) =>
        {
            _accentPreset.SelectedIndex = 0;
            SetAccent(ColorTranslator.FromHtml(AppSettings.DefaultAccentColorHex));
        };
        panel.Controls.Add(_restoreXboxGreen, 1, 5);
        panel.Controls.Add(new Label { Text = "Preview", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 6);
        var previewRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        previewRow.Controls.Add(_accentPreview);
        previewRow.Controls.Add(new Label
        {
            Text = "Accent is limited to outlines, control edges, and icons. Light/Dark mode remains independent.",
            AutoSize = true,
            Margin = new Padding(8, 6, 0, 0),
        });
        panel.Controls.Add(previewRow, 1, 6);
        SetAccent(_accent);
        return panel;
    }

    private Control BuildArtworkPage()
    {
        var panel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8) };
        panel.Controls.Add(_bc3Compression);
        panel.Controls.Add(new Label
        {
            Text = "BC3 is the compressed texture format used for supported Xbox 360 artwork assets. Disable it to write uncompressed artwork.",
            AutoSize = true,
            MaximumSize = new Size(590, 0),
            Margin = new Padding(0, 0, 0, 16),
        });
        panel.Controls.Add(_resizeCover);
        panel.Controls.Add(new Label
        {
            Text = "When enabled, imported cover images are resized to the standard 900 × 600 dimensions.",
            AutoSize = true,
            MaximumSize = new Size(590, 0),
        });
        _bc3Compression.Checked = _working.UseCompression;
        _resizeCover.Checked = _working.AutoResizeCoverArt;
        return panel;
    }

    private Control BuildDatabasePage()
    {
        var panel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8) };
        panel.Controls.Add(new Label
        {
            Text = "Database writes retain their transaction and recovery protections. Automatic backups cannot be disabled.",
            AutoSize = true,
            MaximumSize = new Size(590, 0),
        });
        var pathRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var pathLabel = new Label { Text = "Database:", AutoSize = true, Margin = new Padding(0, 7, 4, 0) };
        var pathBox = new TextBox { ReadOnly = true, Width = 390, Text = _databasePath ?? "(no database loaded)" };
        var browse = new Button { Text = "Browse...", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var picker = new OpenFileDialog { Filter = "SQLite database (*.db)|*.db|All files (*.*)|*.*", Title = "Select content.db" };
            if (picker.ShowDialog(this) == DialogResult.OK)
            {
                _databasePath = picker.FileName;
                pathBox.Text = _databasePath;
                RefreshBackupList();
            }
        };
        pathRow.Controls.Add(pathLabel);
        pathRow.Controls.Add(pathBox);
        pathRow.Controls.Add(browse);
        panel.Controls.Add(pathRow);

        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var create = new Button { Text = "Create backup now", AutoSize = true };
        create.Click += (_, _) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_databasePath) || !File.Exists(_databasePath))
                    throw new FileNotFoundException("Select an existing content.db file first.");
                string backup = SettingsManagementService.CreateDatabaseBackup(_databasePath);
                RefreshBackupList();
                MessageBox.Show(this, "Backup created: " + Path.GetFileName(backup), "Database backup", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "The database backup could not be created. " + ex.Message, "Backup failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        var openFolder = new Button { Text = "Open backup folder", AutoSize = true };
        openFolder.Click += (_, _) => OpenBackupFolder();
        var restore = new Button { Text = "Restore selected backup", AutoSize = true, Enabled = _databaseEditor is not null };
        restore.Click += (_, _) => RestoreSelectedBackup();
        actions.Controls.Add(create);
        actions.Controls.Add(openFolder);
        actions.Controls.Add(restore);
        panel.Controls.Add(actions);

        panel.Controls.Add(new Label { Text = "Available backups (newest first):", AutoSize = true });
        panel.Controls.Add(_backupList);
        var retentionRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        retentionRow.Controls.Add(new Label { Text = "Keep newest backups:", AutoSize = true, Margin = new Padding(0, 7, 4, 0) });
        retentionRow.Controls.Add(_backupRetention);
        var cleanup = new Button { Text = "Apply retention", AutoSize = true };
        cleanup.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_databasePath))
            {
                MessageBox.Show(this, "Select a content.db file first.", "Backup retention", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(this, "Delete backups older than the newest " + _backupRetention.Value + " files? This cannot be undone.",
                "Apply backup retention", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            try
            {
                int removed = SettingsManagementService.ApplyBackupRetention(_databasePath, (int)_backupRetention.Value);
                RefreshBackupList();
                MessageBox.Show(this, "Removed " + removed + " older backup file(s).", "Backup retention", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Backup retention could not be applied. " + ex.Message, "Backup cleanup failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        retentionRow.Controls.Add(cleanup);
        panel.Controls.Add(retentionRow);
        RefreshBackupList();
        return panel;
    }

    private void RefreshBackupList()
    {
        _backupList.Items.Clear();
        _backupFiles = Array.Empty<FileInfo>();
        if (string.IsNullOrWhiteSpace(_databasePath))
        {
            _backupList.Items.Add("Load or select content.db to view backups.");
            return;
        }
        _backupFiles = SettingsManagementService.GetDatabaseBackups(_databasePath);
        foreach (FileInfo backup in _backupFiles)
            _backupList.Items.Add(backup.Name + "  |  " + backup.Length.ToString("N0") + " bytes  |  " + backup.LastWriteTime.ToString("g"));
        if (_backupList.Items.Count == 0)
            _backupList.Items.Add("No backups found beside the selected database.");
    }

    private void RestoreSelectedBackup()
    {
        if (_databaseEditor is null)
        {
            MessageBox.Show(this, "Load the selected content.db in Aurorix's Database tab before restoring a backup.",
                "Database not loaded", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        int index = _backupList.SelectedIndex;
        if (index < 0 || index >= _backupFiles.Count)
        {
            MessageBox.Show(this, "Select a backup file first.", "No backup selected", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!string.Equals(Path.GetFullPath(_databaseEditor.DatabasePath), Path.GetFullPath(_databasePath ?? ""),
            StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "The selected database path differs from the database currently loaded in Aurorix. Load that database in the Database tab before restoring.",
                "Database mismatch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        FileInfo backup = _backupFiles[index];
        if (MessageBox.Show(this,
            "Restore " + backup.Name + " over the currently loaded database? Aurorix first creates a verified safety backup of the current database.",
            "Restore database backup", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        try
        {
            string safetyBackup = _databaseEditor.RestoreFromBackup(backup.FullName);
            _databaseRestored?.Invoke();
            RefreshBackupList();
            MessageBox.Show(this, "The selected backup was restored. A safety copy of the previous database was saved as " +
                Path.GetFileName(safetyBackup) + ".", "Database restored", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The database backup could not be restored. " + ex.Message, "Restore failed",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OpenBackupFolder()
    {
        if (string.IsNullOrWhiteSpace(_databasePath))
        {
            MessageBox.Show(this, "Select a content.db file first.", "Backup folder", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(_databasePath))!;
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not open the backup folder. " + ex.Message, "Open folder failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private Control BuildOnlinePage() =>
        CreateInfoPage("Artwork providers",
            "Aurorix currently selects and falls back between supported artwork providers automatically. Provider ordering, retry limits, and timeout controls are not exposed yet.");

    private Control BuildAdvancedPage()
    {
        var panel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8) };
        var openFolder = new Button { Text = "Open settings folder", AutoSize = true };
        openFolder.Click += (_, _) =>
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aurorix");
            try
            {
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not open the settings folder.\r\n\r\n{ex.Message}",
                    "Open folder failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        var openLogs = new Button { Text = "Open logs folder", AutoSize = true };
        openLogs.Click += (_, _) => OpenFolder(SettingsManagementService.LogsDirectory, "logs");
        var exportDiagnostics = new Button { Text = "Export diagnostics...", AutoSize = true };
        exportDiagnostics.Click += (_, _) =>
        {
            using var dialog = new SaveFileDialog
            {
                Filter = "ZIP archive (*.zip)|*.zip",
                DefaultExt = "zip",
                AddExtension = true,
                FileName = "Aurorix-diagnostics.zip",
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;
            try
            {
                SettingsManagementService.ExportDiagnostics(dialog.FileName);
                MessageBox.Show(this, "Diagnostics archive created. Review it before sharing; logs may contain local file paths or other operational details.",
                    "Export diagnostics", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Diagnostics could not be exported. " + ex.Message, "Export failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        panel.Controls.Add(openLogs);
        panel.Controls.Add(exportDiagnostics);
        panel.Controls.Add(new Label
        {
            Text = "Version: " + (typeof(SettingsForm).Assembly.GetName().Version?.ToString() ?? "unknown"),
            AutoSize = true,
        });
        var reset = new Button { Text = "Restore default settings", AutoSize = true };
        reset.Click += (_, _) => RestoreDefaults();
        panel.Controls.Add(openFolder);
        panel.Controls.Add(reset);
        return panel;
    }

    private void OpenFolder(string folder, string description)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not open the " + description + " folder. " + ex.Message,
                "Open folder failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void RestoreDefaults()
    {
        if (MessageBox.Show(this,
            "Restore all preferences to their defaults? This does not delete game data, artwork, or database files.",
            "Restore defaults", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        _working.DarkMode = false;
        _working.AutoResizeCoverArt = true;
        _working.UseCompression = true;
        _working.ThemeAccentColor = AppSettings.DefaultAccentColorHex;
        _working.RememberWindowState = true;
        _working.WindowLeft = -1;
        _working.WindowTop = -1;
        _working.WindowWidth = 920;
        _working.WindowHeight = 700;
        _working.LastSelectedTabIndex = 0;
        _working.BackupRetentionCount = 10;
        _themeMode.SelectedIndex = 0;
        _bc3Compression.Checked = true;
        _resizeCover.Checked = true;
        _rememberWindowState.Checked = true;
        _backupRetention.Value = 10;
        _accentPreset.SelectedIndex = 0;
        SetAccent(ColorTranslator.FromHtml(AppSettings.DefaultAccentColorHex));
    }

    private Control BuildFooter()
    {
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 48,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new Padding(8),
        };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(90, 28) };
        ok.Click += (_, _) => CommitChanges();
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(90, 28) };
        var defaults = new Button { Text = "Restore Defaults", AutoSize = true };
        defaults.Click += (_, _) => RestoreDefaults();
        footer.Controls.Add(ok);
        footer.Controls.Add(cancel);
        footer.Controls.Add(defaults);
        AcceptButton = ok;
        CancelButton = cancel;
        return footer;
    }

    private void CommitChanges()
    {
        SyncWorkingValues();
        // Copy the working values only after the user confirms.
        _target.DarkMode = _working.DarkMode;
        _target.UseCompression = _working.UseCompression;
        _target.AutoResizeCoverArt = _working.AutoResizeCoverArt;
        _target.ThemeAccentColor = _working.ThemeAccentColor;
        _target.RememberWindowState = _working.RememberWindowState;
        _target.WindowLeft = _working.WindowLeft;
        _target.WindowTop = _working.WindowTop;
        _target.WindowWidth = _working.WindowWidth;
        _target.WindowHeight = _working.WindowHeight;
        _target.LastSelectedTabIndex = _working.LastSelectedTabIndex;
        _target.BackupRetentionCount = _working.BackupRetentionCount;
    }


    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (DialogResult == DialogResult.OK)
            CommitChanges();
        base.OnFormClosing(e);
    }

    private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private void ApplyAccentHex()
    {
        string value = _accentHex.Text.Trim();
        if (!value.StartsWith('#'))
            value = "#" + value;
        if (value.Length != 7 || !int.TryParse(value.AsSpan(1), System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            MessageBox.Show(this, "Enter a six-digit HEX color, such as #92C83E.", "Invalid accent color",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            _accentHex.Focus();
            return;
        }

        _accentPreset.SelectedIndex = Array.FindIndex(AccentPresets, item =>
            string.Equals(ToHex(item.Color), value, StringComparison.OrdinalIgnoreCase));
        SetAccent(ColorTranslator.FromHtml(value));
    }

    private void SetAccent(Color color)
    {
        _accent = color;
        _accentHex.Text = ToHex(color);
        _accentPreview.BackColor = color;
        _customAccent.BackColor = _working.DarkMode ? Color.FromArgb(38, 38, 42) : SystemColors.Control;
        _customAccent.ForeColor = _working.DarkMode ? Color.Gainsboro : SystemColors.ControlText;
        _customAccent.FlatStyle = FlatStyle.Flat;
        _customAccent.FlatAppearance.BorderSize = 2;
        _customAccent.FlatAppearance.BorderColor = color;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTitleBarTheme();
    }

    private void ApplyTitleBarTheme()
    {
        if (!IsHandleCreated)
            return;

        int enabled = _working.DarkMode ? 1 : 0;
        const uint immersiveDarkModeWindows11 = 20;
        const uint immersiveDarkModeWindows10 = 19;
        int result = NativeMethods.DwmSetWindowAttribute(Handle, immersiveDarkModeWindows11, ref enabled, sizeof(int));
        if (result < 0)
            _ = NativeMethods.DwmSetWindowAttribute(Handle, immersiveDarkModeWindows10, ref enabled, sizeof(int));
    }

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("dwmapi.dll", PreserveSig = true)]
        internal static extern int DwmSetWindowAttribute(
            IntPtr hwnd, uint attribute, ref int attributeValue, int attributeSize);
    }

    private void ApplyDialogTheme()
    {
        bool dark = _working.DarkMode;
        Color back = dark ? Color.FromArgb(24, 24, 27) : SystemColors.Control;
        Color fore = dark ? Color.Gainsboro : SystemColors.ControlText;
        BackColor = back;
        ForeColor = fore;
        ApplyColors(this, back, fore, dark);
        ApplyTitleBarTheme();
    }

    private static void ApplyColors(Control parent, Color back, Color fore, bool dark)
    {
        foreach (Control child in parent.Controls)
        {
            if (child is Panel)
                child.BackColor = back;
            if (child is Label)
                child.ForeColor = fore;
            if (child is TextBox or ComboBox or NumericUpDown)
            {
                child.BackColor = dark ? Color.FromArgb(38, 38, 42) : SystemColors.Window;
                child.ForeColor = fore;
            }
            if (child is Button button)
            {
                button.FlatStyle = FlatStyle.Flat;
                button.BackColor = dark ? Color.FromArgb(38, 38, 42) : SystemColors.Control;
                button.ForeColor = fore;
                button.FlatAppearance.BorderColor = dark ? Color.FromArgb(70, 70, 76) : SystemColors.ControlDark;
            }
            if (child is CheckBox checkBox)
                checkBox.ForeColor = fore;
            if (child.HasChildren)
                ApplyColors(child, back, fore, dark);
        }
    }
}
