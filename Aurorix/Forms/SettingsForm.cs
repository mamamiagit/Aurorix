using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Aurorix.Forms;

/// <summary>Dedicated, persistent preferences dialog for Aurorix.</summary>
internal sealed class SettingsForm : Form
{
    private readonly AppSettings _working;
    private readonly AppSettings _target;
    private readonly TabControl _sections = new() { Dock = DockStyle.Fill, Multiline = true };
    private readonly ComboBox _themeMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly ComboBox _accentPreset = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly Button _customAccent = new() { Text = "Choose custom color...", AutoSize = true };
    private readonly Panel _accentPreview = new() { Width = 42, Height = 26, BorderStyle = BorderStyle.FixedSingle };
    private readonly CheckBox _bc3Compression = new() { Text = "Use BC3 (DXT5) compression for saved artwork", AutoSize = true };
    private readonly CheckBox _resizeCover = new() { Text = "Automatically resize cover artwork to 900 × 600", AutoSize = true };
    private Color _accent;
    private static readonly (string Name, Color Color)[] AccentPresets =
    {
        ("Xbox Velocity Green", Color.FromArgb(16, 124, 16)),
        ("Aurorix Cobalt Circuit", Color.FromArgb(45, 125, 210)),
        ("Nebula Amethyst", Color.FromArgb(142, 88, 190)),
        ("Molten Copper", Color.FromArgb(225, 125, 45)),
        ("Crimson Signal", Color.FromArgb(205, 75, 75)),
        ("Arctic Teal", Color.FromArgb(35, 155, 145)),
    };

    public SettingsForm(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _target = settings;
        _working = new AppSettings
        {
            DarkMode = settings.DarkMode,
            AutoResizeCoverArt = settings.AutoResizeCoverArt,
            UseCompression = settings.UseCompression,
            ThemeAccentColor = settings.ThemeAccentColor,
        };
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
        AddSection("Theme", BuildThemePage());
        AddSection("Artwork", BuildArtworkPage());
        AddSection("GameData & Database", BuildDatabasePage());
        AddSection("Online Services", BuildOnlinePage());
        AddSection("Advanced", BuildAdvancedPage());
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

    private Control BuildGeneralPage() =>
        CreateInfoPage("Application preferences",
            "Aurorix saves supported preferences in your user profile and restores them the next time it starts. Changes in this window are saved when you select OK. Cancel discards the changes.");

    private Control BuildAppearancePage()
    {
        var panel = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 3, Padding = new Padding(8) };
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
        return panel;
    }

    private Control BuildThemePage()
    {
        var panel = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 4, Padding = new Padding(8) };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.Controls.Add(new Label { Text = "Accent color", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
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
        panel.Controls.Add(_customAccent, 1, 1);
        panel.Controls.Add(new Label { Text = "Preview", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        var previewRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        previewRow.Controls.Add(_accentPreview);
        previewRow.Controls.Add(new Label
        {
            Text = "Accent is limited to outlines, control edges, and icons. Light/Dark mode remains independent.",
            AutoSize = true,
            Margin = new Padding(8, 6, 0, 0),
        });
        panel.Controls.Add(previewRow, 1, 2);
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

    private Control BuildDatabasePage() =>
        CreateInfoPage("Database and file safety",
            "Database writes retain their transaction and recovery protections. Automatic backups and safe replacement behavior remain enabled; these safeguards cannot be disabled from Settings.");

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
                Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not open the settings folder.\r\n\r\n{ex.Message}",
                    "Open folder failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        var reset = new Button { Text = "Restore default settings", AutoSize = true };
        reset.Click += (_, _) => RestoreDefaults();
        panel.Controls.Add(openFolder);
        panel.Controls.Add(reset);
        return panel;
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
        _working.ThemeAccentColor = "#107C10";
        _themeMode.SelectedIndex = 0;
        _bc3Compression.Checked = true;
        _resizeCover.Checked = true;
        _accentPreset.SelectedIndex = 0;
        SetAccent(AccentPresets[0].Color);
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
        _working.DarkMode = _themeMode.SelectedIndex == 1;
        _working.UseCompression = _bc3Compression.Checked;
        _working.AutoResizeCoverArt = _resizeCover.Checked;
        _working.ThemeAccentColor = $"#{_accent.R:X2}{_accent.G:X2}{_accent.B:X2}";
        // Copy the working values only after the user confirms.
        _target.DarkMode = _working.DarkMode;
        _target.UseCompression = _working.UseCompression;
        _target.AutoResizeCoverArt = _working.AutoResizeCoverArt;
        _target.ThemeAccentColor = _working.ThemeAccentColor;
    }


    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (DialogResult == DialogResult.OK)
            CommitChanges();
        base.OnFormClosing(e);
    }

    private void SetAccent(Color color)
    {
        _accent = color;
        _accentPreview.BackColor = color;
        _customAccent.BackColor = _working.DarkMode ? Color.FromArgb(38, 38, 42) : SystemColors.Control;
        _customAccent.ForeColor = _working.DarkMode ? Color.Gainsboro : SystemColors.ControlText;
        _customAccent.FlatStyle = FlatStyle.Flat;
        _customAccent.FlatAppearance.BorderSize = 2;
        _customAccent.FlatAppearance.BorderColor = color;
    }

    private void ApplyDialogTheme()
    {
        bool dark = _working.DarkMode;
        Color back = dark ? Color.FromArgb(24, 24, 27) : SystemColors.Control;
        Color fore = dark ? Color.Gainsboro : SystemColors.ControlText;
        BackColor = back;
        ForeColor = fore;
        ApplyColors(this, back, fore, dark);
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
