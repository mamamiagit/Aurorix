using System.Data;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using AuroraAssetTool.AssetFormat;

namespace AuroraAssetTool.Forms;

public sealed class MainForm : Form
{
    // Shared across all tabs
    private readonly TextBox _gameDataPathBox = new();
    private readonly TextBox _titleIdBox = new();
    private readonly ComboBox _gameSelector = new();
    private readonly Button _scanGamesButton = new();
    private readonly Label _gameScanStatusLabel = new();
    private readonly Button _detectGameDataButton = new();
    private readonly Button _checkMissingArtworkButton = new();
    private readonly Button _batchDownloadButton = new();
    private readonly Button _batchMetadataButton = new();
    private readonly Label _toolsStatusLabel = new();

    // Settings toggles (Settings menu) - persisted via AppSettings, loaded from Program.cs
    private readonly AppSettings _settings;
    private bool _darkMode;
    private bool _autoResizeCoverArt;
    private bool _useCompression;

    private const string DamagedFileNote =
        "That file was damaged (maybe the drive was unplugged mid-save), so unreadable parts were treated as empty. Replacing will repair it.";

    // Boxart/Cover tab
    private readonly PictureBox _coverPreview = new();
    private readonly Label _coverStatusLabel = new();
    private AssetFile? _loadedCoverFile;
    private string? _loadedCoverPath;

    // Background tab
    private readonly PictureBox _backgroundPreview = new();
    private readonly Label _backgroundStatusLabel = new();
    private AssetFile? _loadedBackgroundFile;
    private string? _loadedBackgroundPath;

    // Icon/Banner tab
    private readonly PictureBox _iconPreview = new();
    private readonly PictureBox _bannerPreview = new();
    private readonly Label _iconBannerStatusLabel = new();
    private AssetFile? _loadedIconBannerFile;
    private string? _loadedIconBannerPath;
    private AssetType _selectedIconBannerType = AssetType.Icon;

    // Screenshots tab
    private readonly ComboBox _screenshotSelector = new();
    private readonly PictureBox _screenshotPreview = new();
    private readonly Label _screenshotStatusLabel = new();
    private AssetFile? _loadedScreenshotsFile;
    private string? _loadedScreenshotsPath;

    // Online Assets tab (slideshow cover browser)
    private readonly PictureBox _slidePreview = new();
    private readonly FlowLayoutPanel _coverSidebar = new();
    private readonly List<PictureBox> _sidebarThumbnails = new();
    private readonly Label _slideCaptionLabel = new();
    private readonly Label _slideCounterLabel = new();
    private readonly Button _slidePrevButton = new();
    private readonly Button _slideNextButton = new();
    private readonly Button _useThisCoverButton = new();
    private readonly Label _onlineStatusLabel = new();
    private readonly Button _getArtworkButton = new();
    private readonly ToolTip _tooltips = new();
    // The Online Assets tab has ONE status line; these two names just point at it.
    private Label _x360DbStatusLabel => _onlineStatusLabel;
    private readonly XboxUnityClient _xboxUnity = new();
    private readonly X360DbClient _x360Db = new();
    private readonly OriginalXboxMetadataClient _originalXbox = new();
    private Label _igdbStatusLabel => _onlineStatusLabel;
    private IgdbClient? _igdb;
    private List<CoverInfo> _searchResults = new();
    private string? _searchTitleId;
    private int _currentCoverIndex = -1;

    // Top-level menu / tab tracking
    private readonly ThemedTabControl _tabs = new();

    // Database (content.db) editor tab
    private readonly ComboBox _dbTableSelector = new();
    private readonly DataGridView _dbGrid = new();
    private readonly Label _dbStatusLabel = new();
    private SqliteTableEditor? _dbEditor;
    private DataTable? _dbCurrentTable;

    public MainForm(AppSettings settings)
    {
        _settings = settings;
        _darkMode = settings.DarkMode;
        _autoResizeCoverArt = settings.AutoResizeCoverArt;
        _useCompression = settings.UseCompression;

        Text = "Aurorix";
        Width = 950;
        Height = 750;

        BuildLayout();
        ApplyTheme(); // reflect a loaded Dark Mode setting immediately, not just on toggle
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        root.Controls.Add(BuildSharedHeader(), 0, 0);

        _tabs.Dock = DockStyle.Fill;
        // Owner-drawing only paints the individual tab rectangles - the leftover strip to the
        // right of the last tab (and the header bar's own native chrome) is still rendered by
        // Windows visual styles and ignores BackColor entirely. Turning theming off for just
        // this control is what actually lets BackColor govern that leftover area.
        _tabs.HandleCreated += (_, _) => NativeMethods.SetWindowTheme(_tabs.Handle, "", "");
        _tabs.TabPages.Add(BuildBoxartTab());
        _tabs.TabPages.Add(BuildBackgroundTab());
        _tabs.TabPages.Add(BuildIconBannerTab());
        _tabs.TabPages.Add(BuildScreenshotsTab());
        _tabs.TabPages.Add(BuildOnlineAssetsTab());
        _tabs.TabPages.Add(BuildDatabaseTab());
        root.Controls.Add(_tabs, 0, 1);

        // Dock=Fill content is added first, then the Dock=Top menu strip - this order is what
        // makes the menu strip actually sit above the content instead of being squeezed out.
        Controls.Add(root);

        var menuStrip = BuildMenuStrip();
        Controls.Add(menuStrip);
        MainMenuStrip = menuStrip;
    }

    private MenuStrip BuildMenuStrip()
    {
        var menuStrip = new MenuStrip { Dock = DockStyle.Top };

        var fileMenu = new ToolStripMenuItem("File");

        var uploadItem = new ToolStripMenuItem("Upload Image to Current Tab...", null,
            (_, _) => UploadImageToCurrentTab())
        {
            ShortcutKeys = Keys.Control | Keys.O,
        };
        fileMenu.DropDownItems.Add(uploadItem);

        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(new ToolStripMenuItem("Exit", null, (_, _) => Close()));

        menuStrip.Items.Add(fileMenu);

        var settingsMenu = new ToolStripMenuItem("Settings");

        var resizeItem = new ToolStripMenuItem("Auto-Resize Cover Art (900x600)") { CheckOnClick = true, Checked = _autoResizeCoverArt };
        resizeItem.CheckedChanged += (_, _) =>
        {
            _autoResizeCoverArt = resizeItem.Checked;
            _settings.AutoResizeCoverArt = _autoResizeCoverArt;
            _settings.Save();
        };
        settingsMenu.DropDownItems.Add(resizeItem);

        var compressionItem = new ToolStripMenuItem("Use BC3 Compression") { CheckOnClick = true, Checked = _useCompression };
        compressionItem.CheckedChanged += (_, _) =>
        {
            _useCompression = compressionItem.Checked;
            _settings.UseCompression = _useCompression;
            _settings.Save();
        };
        settingsMenu.DropDownItems.Add(compressionItem);

        settingsMenu.DropDownItems.Add(new ToolStripSeparator());
        settingsMenu.DropDownItems.Add(new ToolStripMenuItem("IGDB API Credentials...", null, (_, _) => ShowIgdbCredentialsDialog()));

        menuStrip.Items.Add(settingsMenu);

        var viewMenu = new ToolStripMenuItem("View");
        var darkModeItem = new ToolStripMenuItem("Dark Mode") { CheckOnClick = true, Checked = _darkMode };
        darkModeItem.CheckedChanged += (_, _) =>
        {
            _darkMode = darkModeItem.Checked;
            _settings.DarkMode = _darkMode;
            _settings.Save();
            ApplyTheme();
        };
        viewMenu.DropDownItems.Add(darkModeItem);
        menuStrip.Items.Add(viewMenu);

        return menuStrip;
    }

    /// <summary>
    /// Opens a file picker and applies the chosen image to whichever tab is currently active -
    /// same effect as that tab's own "Replace..." button, just reachable from one place.
    /// </summary>
    private void UploadImageToCurrentTab()
    {
        string tabName = _tabs.SelectedTab?.Text ?? "";

        using var dialog = new OpenFileDialog { Filter = ImageIO.OpenFileDialogFilter };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        string path = dialog.FileName;

        switch (tabName)
        {
            case "Boxart/Cover":
                ApplyCoverFile(path);
                break;
            case "Background":
                ApplyBackgroundFile(path);
                break;
            case "Icon/Banner":
                ApplyIconOrBannerFile(_selectedIconBannerType, path);
                break;
            case "Screenshots":
                ApplyScreenshotFile(path);
                break;
            default:
                MessageBox.Show(this, "The Online Assets tab doesn't have an image slot to upload into - use its own Search/Fetch buttons instead.",
                    "Nothing to upload to", MessageBoxButtons.OK, MessageBoxIcon.Information);
                break;
        }
    }

    /// <summary>
    /// Recursively re-colors every control. Standard WinForms controls only take color changes
    /// so far - a few native pieces (the OS's own dialogs like OpenFileDialog/MessageBox, and
    /// parts of the DataGridView/ComboBox/TabControl/MenuStrip that render via Windows visual
    /// styles rather than plain BackColor) need their own handling below, or they stay a bright
    /// native white/gray no matter what BackColor says.
    /// </summary>
    private void ApplyTheme()
    {
        // A meaningfully darker palette than a typical "dark gray" theme - near-black surfaces,
        // with each layer (window back, input fields, recessed preview canvases) just one or
        // two shades apart so there's still visible structure, but nothing anywhere close to
        // white.
        Color back = _darkMode ? Color.FromArgb(16, 16, 18) : SystemColors.Control;
        Color fore = _darkMode ? Color.Gainsboro : SystemColors.ControlText;
        Color inputBack = _darkMode ? Color.FromArgb(26, 26, 30) : SystemColors.Window;
        Color previewBack = _darkMode ? Color.FromArgb(10, 10, 11) : Color.WhiteSmoke;
        Color headerBack = _darkMode ? Color.FromArgb(34, 34, 39) : SystemColors.Control;
        Color selectedBack = _darkMode ? Color.FromArgb(55, 55, 92) : SystemColors.Highlight;
        Color selectedFore = _darkMode ? Color.White : SystemColors.HighlightText;
        Color gridLine = _darkMode ? Color.FromArgb(50, 50, 56) : SystemColors.ControlDark;

        BackColor = back;
        ApplyThemeToControls(Controls, back, fore, inputBack, previewBack, selectedBack, selectedFore, _darkMode);

        // DataGridView headers render via Windows visual styles by default, which silently
        // ignores ColumnHeadersDefaultCellStyle's colors unless visual styles are turned off
        // for the headers specifically - without this line the column headers stay
        // light/native-colored no matter what's set below.
        _dbGrid.EnableHeadersVisualStyles = false;
        _dbGrid.BackgroundColor = inputBack;
        _dbGrid.GridColor = gridLine;
        _dbGrid.DefaultCellStyle.BackColor = inputBack;
        _dbGrid.DefaultCellStyle.ForeColor = fore;
        _dbGrid.DefaultCellStyle.SelectionBackColor = selectedBack;
        _dbGrid.DefaultCellStyle.SelectionForeColor = selectedFore;
        _dbGrid.ColumnHeadersDefaultCellStyle.BackColor = headerBack;
        _dbGrid.ColumnHeadersDefaultCellStyle.ForeColor = fore;
        _dbGrid.RowHeadersDefaultCellStyle.BackColor = headerBack;
        _dbGrid.RowHeadersDefaultCellStyle.ForeColor = fore;

        // MenuStrip/ToolStrip dropdowns (File/Settings/View when opened) render through a
        // renderer, not plain BackColor - swap the renderer itself for a dark one, and recolor
        // the actual menu items (they're ToolStripItems, not Controls, so the recursive walk
        // above never reaches them).
        ToolStripManager.Renderer = _darkMode
            ? new ToolStripProfessionalRenderer(new DarkMenuColorTable())
            : new ToolStripProfessionalRenderer();
        if (MainMenuStrip is not null)
            ApplyThemeToToolStripItems(MainMenuStrip.Items, fore);

        _tabs.DarkMode = _darkMode;
        _tabs.Invalidate(); // re-paint the tab strip with the new colors
    }

    private void ApplyThemeToControls(Control.ControlCollection controls, Color back, Color fore,
        Color inputBack, Color previewBack, Color selectedBack, Color selectedFore, bool darkMode)
    {
        foreach (Control control in controls)
        {
            switch (control)
            {
                case ComboBox combo:
                    combo.BackColor = inputBack;
                    combo.ForeColor = fore;
                    combo.FlatStyle = darkMode ? FlatStyle.Flat : FlatStyle.Standard;
                    if (combo.DrawMode != DrawMode.OwnerDrawFixed)
                    {
                        combo.DrawMode = DrawMode.OwnerDrawFixed;
                        combo.ItemHeight = Math.Max(18, combo.Font.Height + 6);
                        combo.DrawItem += ComboBoxOnDrawItem;
                    }
                    break;
                case TextBox:
                    control.BackColor = inputBack;
                    control.ForeColor = fore;
                    break;
                case Button button:
                    button.BackColor = back;
                    button.ForeColor = fore;
                    if (darkMode)
                    {
                        button.FlatStyle = FlatStyle.Flat;
                        button.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 76);
                        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(38, 38, 44);
                        button.FlatAppearance.MouseDownBackColor = Color.FromArgb(55, 55, 62);
                    }
                    else
                    {
                        button.FlatStyle = FlatStyle.Standard;
                    }
                    break;
                case Label:
                    control.ForeColor = fore;
                    break;
                case PictureBox:
                    control.BackColor = previewBack;
                    break;
                default:
                    control.BackColor = back;
                    control.ForeColor = fore;
                    break;
            }

            if (control.HasChildren)
                ApplyThemeToControls(control.Controls, back, fore, inputBack, previewBack, selectedBack, selectedFore, darkMode);
        }
    }

    /// <summary>Owner-draw handler shared by every DropDownList ComboBox in the app - the
    /// dropdown list portion of a ComboBox renders through Windows visual styles (a plain white
    /// panel) regardless of BackColor unless the control owns its own drawing.</summary>
    private void ComboBoxOnDrawItem(object? sender, DrawItemEventArgs e)
    {
        if (sender is not ComboBox combo || e.Index < 0) return;

        Color back = _darkMode ? Color.FromArgb(26, 26, 30) : SystemColors.Window;
        Color fore = _darkMode ? Color.Gainsboro : SystemColors.WindowText;
        Color selectedBack = _darkMode ? Color.FromArgb(55, 55, 92) : SystemColors.Highlight;
        Color selectedFore = _darkMode ? Color.White : SystemColors.HighlightText;

        bool isSelected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        using (var brush = new SolidBrush(isSelected ? selectedBack : back))
            e.Graphics.FillRectangle(brush, e.Bounds);

        if (e.Index < combo.Items.Count)
        {
            string text = combo.GetItemText(combo.Items[e.Index]) ?? string.Empty;
            TextRenderer.DrawText(e.Graphics, text, combo.Font, e.Bounds, isSelected ? selectedFore : fore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        e.DrawFocusRectangle();
    }

    /// <summary>Owner-draw handler for the tab strip - the native tab strip otherwise stays a
    /// light system color no matter what BackColor is set to.</summary>
    /// <summary>
    /// A TabControl that paints its own header strip from scratch on every single Paint call,
    /// rather than relying on the DrawItem event. DrawItem only fires per-tab, and Windows is
    /// free to repaint just one tab's rectangle on its own (e.g. on hover or focus change)
    /// without re-raising DrawItem for the others - since nothing then redraws them, they can
    /// end up blanked out after the first repaint, even though clicking them still works fine
    /// (hit-testing doesn't depend on what got painted). Overriding OnPaint and clearing +
    /// redrawing every tab together each time removes that possibility entirely: there's no
    /// "only some tabs got redrawn" state to fall into.
    /// </summary>
    private sealed class ThemedTabControl : TabControl
    {
        public bool DarkMode { get; set; }

        public ThemedTabControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                      ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // Always self-paint in both modes rather than falling back to base.OnPaint for
            // light mode - TabControl wraps a native Win32 control whose normal rendering
            // happens outside the managed paint pipeline, so mixing UserPaint=true with a
            // native fallback is exactly the kind of "sometimes doesn't repaint" situation
            // that caused the dark-mode bug in the first place. Painting everything ourselves,
            // always, means there's only ever one code path to get right.
            Color back = DarkMode ? Color.FromArgb(16, 16, 18) : SystemColors.Control;
            Color selectedBack = DarkMode ? Color.FromArgb(38, 38, 44) : SystemColors.ControlLightLight;
            Color fore = DarkMode ? Color.Gainsboro : SystemColors.ControlText;

            var g = e.Graphics;
            // Clearing the WHOLE control every paint (not just the tab rectangles) is what
            // guarantees there's never a stale/undrawn region left over, regardless of which
            // part Windows decided needed repainting.
            g.Clear(back);

            for (int i = 0; i < TabPages.Count; i++)
            {
                var tabBounds = GetTabRect(i);
                bool selected = i == SelectedIndex;
                using (var brush = new SolidBrush(selected ? selectedBack : back))
                    g.FillRectangle(brush, tabBounds);

                TextRenderer.DrawText(g, TabPages[i].Text, Font, tabBounds, fore,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }
    }

    private static void ApplyThemeToToolStripItems(ToolStripItemCollection items, Color fore)
    {
        foreach (ToolStripItem item in items)
        {
            item.ForeColor = fore;
            if (item is ToolStripDropDownItem dropDown)
                ApplyThemeToToolStripItems(dropDown.DropDownItems, fore);
        }
    }

    /// <summary>Dark palette for MenuStrip/ToolStrip dropdowns (File/Settings/View) - these
    /// render through a ToolStripRenderer/ProfessionalColorTable, not plain BackColor, so a
    /// custom color table is the only way to make an opened menu match the rest of the window
    /// instead of showing as a bright native panel.</summary>
    private sealed class DarkMenuColorTable : ProfessionalColorTable
    {
        private static readonly Color Back = Color.FromArgb(16, 16, 18);
        private static readonly Color BackLight = Color.FromArgb(28, 28, 32);
        private static readonly Color Border = Color.FromArgb(60, 60, 66);
        private static readonly Color Selected = Color.FromArgb(55, 55, 92);

        public override Color ToolStripDropDownBackground => Back;
        public override Color ImageMarginGradientBegin => Back;
        public override Color ImageMarginGradientMiddle => Back;
        public override Color ImageMarginGradientEnd => Back;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Border;
        public override Color MenuStripGradientBegin => Back;
        public override Color MenuStripGradientEnd => Back;
        public override Color MenuItemSelected => Selected;
        public override Color MenuItemSelectedGradientBegin => Selected;
        public override Color MenuItemSelectedGradientEnd => Selected;
        public override Color MenuItemPressedGradientBegin => Selected;
        public override Color MenuItemPressedGradientMiddle => BackLight;
        public override Color MenuItemPressedGradientEnd => Selected;
        public override Color ToolStripBorder => Border;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => BackLight;
        public override Color ButtonSelectedHighlight => Selected;
        public override Color ButtonSelectedGradientBegin => Selected;
        public override Color ButtonSelectedGradientEnd => Selected;
        public override Color ButtonPressedGradientBegin => Selected;
        public override Color ButtonPressedGradientEnd => Selected;
    }

    private Control BuildSharedHeader()
    {
        var container = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(10, 10, 10, 4) };

        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };

        row.Controls.Add(new Label { Text = "GameData folder:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        _gameDataPathBox.Width = 320;
        row.Controls.Add(_gameDataPathBox);
        var browseGameData = new Button { Text = "...", AutoSize = true };
        browseGameData.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "Select the Aurora GameData folder" };
            if (dialog.ShowDialog() == DialogResult.OK)
                _gameDataPathBox.Text = dialog.SelectedPath;
        };
        row.Controls.Add(browseGameData);

        _detectGameDataButton.Text = "Auto-detect (USB)";
        _detectGameDataButton.AutoSize = true;
        _detectGameDataButton.Margin = new Padding(4, 3, 0, 0);
        _detectGameDataButton.Click += (_, _) => DetectGameDataFolder();
        row.Controls.Add(_detectGameDataButton);

        row.Controls.Add(new Label { Text = "  Title ID: ", AutoSize = true, Margin = new Padding(8, 6, 4, 0) });
        _titleIdBox.Width = 120;
        _titleIdBox.CharacterCasing = CharacterCasing.Upper;
        row.Controls.Add(_titleIdBox);

        container.Controls.Add(row, 0, 0);

        var gamesRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };

        gamesRow.Controls.Add(new Label { Text = "Games:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        _gameSelector.DropDownStyle = ComboBoxStyle.DropDownList;
        _gameSelector.Width = 320;
        _gameSelector.SelectedIndexChanged += (_, _) =>
        {            if (_gameSelector.SelectedItem is GameEntry entry)
                _titleIdBox.Text = entry.TitleId;
        };
        gamesRow.Controls.Add(_gameSelector);
        _scanGamesButton.Text = "Scan For Games";        _scanGamesButton.AutoSize = true;
        _scanGamesButton.Margin = new Padding(8, 3, 0, 0);
        _scanGamesButton.Click += async (_, _) => await ScanGamesAsync();
        gamesRow.Controls.Add(_scanGamesButton);

        container.Controls.Add(gamesRow, 0, 1);

        var toolsRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };

        _checkMissingArtworkButton.Text = "Check Missing Artwork";
        _checkMissingArtworkButton.AutoSize = true;
        _checkMissingArtworkButton.Margin = new Padding(8, 0, 0, 0);
        _checkMissingArtworkButton.Click += (_, _) => CheckMissingArtwork();
        toolsRow.Controls.Add(_checkMissingArtworkButton);

        _batchDownloadButton.Text = "Batch Download All Artwork";
        _batchDownloadButton.AutoSize = true;
        _batchDownloadButton.Margin = new Padding(8, 0, 0, 0);
        _batchDownloadButton.Click += async (_, _) => await BatchDownloadAllArtworkAsync();
        toolsRow.Controls.Add(_batchDownloadButton);

        _batchMetadataButton.Text = "Batch Apply Metadata (OG Xbox + Xbox 360)";
        _batchMetadataButton.AutoSize = true;
        _batchMetadataButton.Margin = new Padding(8, 0, 0, 0);
        _batchMetadataButton.Click += async (_, _) => await BatchApplyX360DbMetadataAsync();
        toolsRow.Controls.Add(_batchMetadataButton);

        _toolsStatusLabel.AutoSize = true;
        _toolsStatusLabel.Margin = new Padding(12, 5, 0, 0);
        toolsRow.Controls.Add(_toolsStatusLabel);

        container.Controls.Add(toolsRow, 0, 2);

        return container;
    }

    /// <summary>Looks for a GameData folder on any attached drive (typical Aurora USB layout).</summary>
    private void DetectGameDataFolder()
    {
        string[] candidateRelativePaths =
        {
            Path.Combine("Apps", "Aurora", "Data", "GameData"),
            Path.Combine("Aurora", "Data", "GameData"),
        };

        foreach (var drive in DriveInfo.GetDrives())
        {
            if (!drive.IsReady) continue;

            foreach (string relative in candidateRelativePaths)
            {
                string candidate = Path.Combine(drive.RootDirectory.FullName, relative);
                if (Directory.Exists(candidate))
                {
                    _gameDataPathBox.Text = candidate;
                    _toolsStatusLabel.Text = $"Found GameData on {drive.Name}";
                    return;
                }
            }
        }

        MessageBox.Show(this,
            "Couldn't find an Aurora GameData folder on any connected drive (looked for \\Apps\\Aurora\\Data\\GameData). " +
            "Plug in the USB drive or set the folder manually.",
            "Not found", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>Scans every TitleId_ContentId folder and reports which core assets are missing.</summary>
    private void CheckMissingArtwork()
    {
        string gameData = _gameDataPathBox.Text.Trim();
        if (string.IsNullOrEmpty(gameData))
        {
            MessageBox.Show(this, "Set a GameData folder first.", "Can't check", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        List<string?> folders;
        try
        {
            folders = Directory.GetDirectories(gameData)
                .Select(Path.GetFileName)
                .Where(name => name != null && name.Length > 9 && name[8] == '_' && IsHex8(name[..8]))
                .ToList();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "check artwork in the GameData folder", gameData),
                "Artwork check failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (folders.Count == 0)
        {
            MessageBox.Show(this, "No game folders found under GameData.", "Nothing to check", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var report = new System.Text.StringBuilder();
        int gamesWithGaps = 0;

        try
        {
            foreach (var folderName in folders)
            {
                string titleId = folderName![..8];
                string folderPath = Path.Combine(gameData, folderName);
                var missing = new List<string>();

                CheckSlot(folderPath, $"GC{titleId}.asset", AssetType.Boxart, "Boxart/Cover", missing);
                CheckSlot(folderPath, $"BK{titleId}.asset", AssetType.Background, "Background", missing);
                CheckSlot(folderPath, $"GL{titleId}.asset", AssetType.Icon, "Icon", missing);

                if (missing.Count > 0)
                {
                    gamesWithGaps++;
                    report.AppendLine($"{titleId}: missing {string.Join(", ", missing)}");
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "check artwork in the GameData folder", gameData),
                "Artwork check failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        string summary = gamesWithGaps == 0
            ? $"All {folders.Count} game(s) have Boxart, Background, and Icon set."
            : $"{gamesWithGaps} of {folders.Count} game(s) are missing artwork:\r\n\r\n{report}";

        ShowReportDialog("Missing Artwork Report", summary);
    }

    private static void CheckSlot(string folderPath, string fileName, AssetType type, string label, List<string> missing)
    {
        string path = Path.Combine(folderPath, fileName);
        try
        {
            _ = File.GetAttributes(path);
            var file = AssetFile.Load(path);
            if (!file.HasImage(type)) missing.Add(label);
        }
        catch (FileNotFoundException)
        {
            missing.Add(label);
        }
        catch (EndOfStreamException)
        {
            missing.Add($"{label} (unreadable)");
        }
        catch (InvalidDataException)
        {
            missing.Add($"{label} (unreadable)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw;
        }
        catch
        {
            missing.Add($"{label} (unreadable)");
        }
    }

    private void ShowReportDialog(string title, string text)
    {
        using var dialog = new Form
        {
            Text = title,
            Width = 560,
            Height = 480,
            StartPosition = FormStartPosition.CenterParent,
        };
        var textBox = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            Text = text.Replace("\n", "\r\n"),
            Font = new Font("Consolas", 9),
        };
        var closeButton = new Button { Text = "Close", Dock = DockStyle.Bottom, Height = 32 };
        closeButton.Click += (_, _) => dialog.Close();
        dialog.Controls.Add(textBox);
        dialog.Controls.Add(closeButton);
        dialog.ShowDialog(this);
    }

    /// <summary>Small modal for entering/updating IGDB (Twitch) API credentials, persisted via
    /// AppSettings. Get a free Client ID/Secret at https://dev.twitch.tv/console/apps -
    /// self-service, no approval wait, unlike some other scraper APIs.</summary>
    private void ShowIgdbCredentialsDialog()
    {
        using var dialog = new Form
        {
            Text = "IGDB API Credentials",
            Width = 460,
            Height = 220,
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
        };

        var info = new Label
        {
            Text = "Free at dev.twitch.tv/console/apps - self-service, no approval needed.",
            AutoSize = true,
            Location = new Point(12, 12),
        };
        dialog.Controls.Add(info);

        dialog.Controls.Add(new Label { Text = "Client ID:", AutoSize = true, Location = new Point(12, 45) });
        var clientIdBox = new TextBox { Text = _settings.IgdbClientId, Location = new Point(110, 42), Width = 320 };
        dialog.Controls.Add(clientIdBox);

        dialog.Controls.Add(new Label { Text = "Client Secret:", AutoSize = true, Location = new Point(12, 75) });
        var clientSecretBox = new TextBox { Text = _settings.IgdbClientSecret, Location = new Point(110, 72), Width = 320, UseSystemPasswordChar = true };
        dialog.Controls.Add(clientSecretBox);

        var saveButton = new Button { Text = "Save", Location = new Point(270, 115), Width = 80 };
        saveButton.Click += (_, _) =>
        {
            _settings.IgdbClientId = clientIdBox.Text.Trim();
            _settings.IgdbClientSecret = clientSecretBox.Text.Trim();
            _settings.Save();
            _igdb?.Dispose();
            _igdb = null; // rebuilt lazily with the new credentials next time it's needed
            dialog.DialogResult = DialogResult.OK;
        };
        dialog.Controls.Add(saveButton);

        var cancelButton = new Button { Text = "Cancel", Location = new Point(360, 115), Width = 70 };
        cancelButton.Click += (_, _) => dialog.DialogResult = DialogResult.Cancel;
        dialog.Controls.Add(cancelButton);

        dialog.ShowDialog(this);
    }

    /// <summary>Fetches cover + icon for every detected game from XboxUnity, throttled to avoid hammering it.</summary>
    private async Task BatchDownloadAllArtworkAsync()
    {
        string gameData = _gameDataPathBox.Text.Trim();
        if (string.IsNullOrEmpty(gameData))
        {
            MessageBox.Show(this, "Set a GameData folder first.", "Can't download", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        List<string> titleIds;
        try
        {
            titleIds = Directory.GetDirectories(gameData)
                .Select(Path.GetFileName)
                .Where(name => name != null && name.Length > 9 && name[8] == '_' && IsHex8(name[..8]))
                .Select(name => name![..8])
                .Distinct()
                .ToList();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "find games in the GameData folder", gameData),
                "Batch download failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (titleIds.Count == 0)
        {
            MessageBox.Show(this, "No game folders found under GameData.", "Nothing to download", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var confirm = MessageBox.Show(this,
            $"This will fetch and overwrite the cover art and icon for all {titleIds.Count} game(s) found in GameData, using XboxUnity's best available match for each. Continue?",
            "Confirm batch download", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes) return;

        _batchDownloadButton.Enabled = false;
        int succeeded = 0, failed = 0, completed = 0;
        using var throttle = new SemaphoreSlim(3);

        string? firstError = null;
        var tasks = titleIds.Select(async titleId =>
        {
            await throttle.WaitAsync();
            try
            {
                bool ok = await DownloadArtworkForTitleAsync(gameData, titleId, ex =>
                    Interlocked.CompareExchange(ref firstError,
                        FileOperationError.Format(ex, $"download artwork for {titleId}", gameData), null));
                if (ok) Interlocked.Increment(ref succeeded); else Interlocked.Increment(ref failed);
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref failed);
                Interlocked.CompareExchange(ref firstError,
                    FileOperationError.Format(ex, $"download artwork for {titleId}", gameData), null);
            }
            finally
            {
                throttle.Release();
                int done = Interlocked.Increment(ref completed);
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke((MethodInvoker)(() => _toolsStatusLabel.Text = $"Batch downloading... {done}/{titleIds.Count}"));
            }
        });

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (Exception ex)
        {
            Interlocked.CompareExchange(ref firstError,
                FileOperationError.Format(ex, "complete the batch artwork download", gameData), null);
        }
        finally
        {
            _batchDownloadButton.Enabled = true;
        }

        _toolsStatusLabel.Text = $"Batch download complete: {succeeded} succeeded, {failed} failed/not found.";
        if (firstError is not null)
            MessageBox.Show(this, firstError, "Batch download encountered an error", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>Downloads and saves the best available cover + the icon for one Title ID, into
    /// every GameData folder matching that Title ID (a Title ID can appear more than once).
    /// Returns true if at least the cover succeeded.</summary>
    private async Task<bool> DownloadArtworkForTitleAsync(string gameData, string titleId, Action<Exception>? onError = null)
    {
        var folders = Directory.GetDirectories(gameData, $"{titleId}_*").ToList();
        if (folders.Count == 0) return false;
        string primaryFolder = folders[0];

        bool coverOk = false;
        try
        {
            var covers = await _xboxUnity.GetCoversAsync(titleId);
            if (covers.Count > 0)
            {
                var best = covers.OrderByDescending(c => c.Official).ThenByDescending(c => c.Rating).First();
                byte[] coverBytes = await _xboxUnity.DownloadCoverAsync(best.CoverId, "large");
                using var ms = new MemoryStream(coverBytes);
                using var bitmap = new Bitmap(ms);
                Bitmap final = _autoResizeCoverArt ? ImageIO.ResizeToFit(bitmap, ImageIO.AuroraCoverWidth, ImageIO.AuroraCoverHeight) : bitmap;
                try
                {
                    var gcFile = AssetFile.LoadOrCreate(Path.Combine(primaryFolder, $"GC{titleId}.asset"));
                    gcFile.ReplaceImage(AssetType.Boxart, final, _useCompression);
                    foreach (var folder in folders)
                    {
                        string path = Path.Combine(folder, $"GC{titleId}.asset");
                        var target = AssetFile.LoadOrCreate(path);
                        target.CopyImageFrom(gcFile, AssetType.Boxart);
                        target.Save(path);
                    }
                    coverOk = true;
                }
                finally
                {
                    if (!ReferenceEquals(final, bitmap)) final.Dispose();
                }
            }
        }
        catch (Exception ex) { onError?.Invoke(ex); /* leave coverOk = false */ }

        try
        {
            byte[] iconBytes = await _xboxUnity.DownloadIconAsync(titleId);
            using var ms = new MemoryStream(iconBytes);
            using var bitmap = new Bitmap(ms);
            var glFile = AssetFile.LoadOrCreate(Path.Combine(primaryFolder, $"GL{titleId}.asset"));
            glFile.ReplaceImage(AssetType.Icon, bitmap, _useCompression);
            foreach (var folder in folders)
            {
                string path = Path.Combine(folder, $"GL{titleId}.asset");
                var target = AssetFile.LoadOrCreate(path);
                target.CopyImageFrom(glFile, AssetType.Icon);
                target.Save(path);
            }
        }
        catch (Exception ex) { onError?.Invoke(ex); /* icon is best-effort */ }

        return coverOk;
    }

    /// <summary>Display item for the Games dropdown - shows the resolved name, carries the Title ID.</summary>
    private sealed record GameEntry(string TitleId, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }

    private async Task ScanGamesAsync()
    {
        string gameData = _gameDataPathBox.Text.Trim();
        if (string.IsNullOrEmpty(gameData))
        {
            MessageBox.Show(this, "Set a GameData folder first.", "Can't scan", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _scanGamesButton.Enabled = false;
        _gameSelector.Items.Clear();
        _gameScanStatusLabel.Text = "Scanning folders...";

        List<string> titleIds;
        try
        {
            titleIds = Directory.GetDirectories(gameData)
                .Select(Path.GetFileName)
                .Where(name => name != null && name.Length > 9 && name[8] == '_' && IsHex8(name[..8]))
                .Select(name => name![..8])
                .Distinct()
                .ToList();
        }
        catch (Exception ex)
        {
            _gameScanStatusLabel.Text = FileOperationError.Format(ex, "scan the GameData folder", gameData);
            _scanGamesButton.Enabled = true;
            return;
        }

        if (titleIds.Count == 0)
        {
            _gameScanStatusLabel.Text = "No game folders found (expected TitleId_ContentId names).";
            _scanGamesButton.Enabled = true;
            return;
        }

        _gameScanStatusLabel.Text = $"Found {titleIds.Count} folder(s). Looking up names...";

        var entries = new GameEntry[titleIds.Count];
        using var throttle = new SemaphoreSlim(5);
        int completed = 0;

        var lookups = titleIds.Select(async (titleId, index) =>
        {
            await throttle.WaitAsync();
            try
            {
                string? name = null;
                try { name = await _xboxUnity.LookupTitleNameAsync(titleId); }
                catch { /* fall back to Title ID below */ }

                entries[index] = new GameEntry(titleId,
                    string.IsNullOrWhiteSpace(name) ? $"Unknown Title ({titleId})" : $"{name} ({titleId})");
            }
            finally
            {
                throttle.Release();
                int done = Interlocked.Increment(ref completed);
                if (IsHandleCreated)
                    BeginInvoke((MethodInvoker)(() => _gameScanStatusLabel.Text = $"Looking up names... {done}/{titleIds.Count}"));
            }
        });

        await Task.WhenAll(lookups);

        var sorted = entries.OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        _gameSelector.Items.Clear();
        foreach (var entry in sorted)
            _gameSelector.Items.Add(entry);

        _gameScanStatusLabel.Text = $"{sorted.Count} game(s) loaded - pick one to set the Title ID above.";
        _scanGamesButton.Enabled = true;
    }

    private static bool IsHex8(string s) => s.Length == 8 && s.All(Uri.IsHexDigit);

    /// <summary>
    /// Finds every GameData/{TitleId}_{ContentId} folder for the current Title ID. A Title ID
    /// can legitimately appear more than once under GameData (e.g. the game was installed more
    /// than once, or has multiple Content IDs) - Aurora Dashboard may read any one of them
    /// depending on which install it launches, so any change has to reach every matching folder
    /// or it can look like the change "didn't take" even though it saved successfully.
    /// </summary>
    private List<string> FindAllGameFolders(out string error)
    {
        error = "";
        string gameData = _gameDataPathBox.Text.Trim();
        string titleId = _titleIdBox.Text.Trim();

        if (string.IsNullOrEmpty(gameData))
        {
            error = "Set a GameData folder first.";
            return new List<string>();
        }
        if (titleId.Length != 8 || !IsHex8(titleId))
        {
            error = "Title ID must be 8 hex characters (e.g. 4B4D0800).";
            return new List<string>();
        }

        try
        {
            var matches = Directory.GetDirectories(gameData, $"{titleId}_*").ToList();
            if (matches.Count == 0)
                error = $"No folder starting with '{titleId}_' found under {gameData}.";
            return matches;
        }
        catch (Exception ex)
        {
            error = FileOperationError.Format(ex, "find the selected game's folders", gameData);
            return new List<string>();
        }
    }

    /// <summary>Finds the first GameData/{TitleId}_{ContentId} folder for the current Title ID -
    /// used for loading/previewing only. Writes must go through SaveToAllGameFolders instead,
    /// which applies to every folder that matches the Title ID, not just this first one.</summary>
    private string? FindGameFolder(out string error)
    {
        var all = FindAllGameFolders(out error);
        return all.Count > 0 ? all[0] : null;
    }

    /// <summary>
    /// Saves an AssetFile's current contents under the given file name (e.g. "GC4B4D0800.asset")
    /// into every GameData folder matching the current Title ID - not just the one it happened
    /// to be loaded from. Returns how many folders were actually written to, so callers can
    /// reflect that in their status label.
    /// </summary>
    private int SaveToAllGameFolders(AssetFile assetFile, string fileName, params AssetType[] changedTypes) =>
        SaveImagesToFolders(assetFile, fileName, FindAllGameFolders(out _), changedTypes);

    private static int SaveImagesToFolders(
        AssetFile assetFile, string fileName, IReadOnlyList<string> folders, params AssetType[] changedTypes)
    {
        if (changedTypes.Length == 0)
            throw new ArgumentException("At least one changed asset slot must be specified.", nameof(changedTypes));

        foreach (string folder in folders)
        {
            string path = Path.Combine(folder, fileName);
            var target = AssetFile.LoadOrCreate(path);
            foreach (AssetType type in changedTypes)
                target.CopyImageFrom(assetFile, type);
            target.Save(path);
        }
        return folders.Count;
    }

    // ---------------- Drag-and-drop support ----------------

    private static void EnableImageDrop(PictureBox box, Action<string> onFileDropped)
    {
        box.AllowDrop = true;

        box.DragEnter += (_, e) =>
        {
            e.Effect = DragDropEffects.None;
            if (e.Data is null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && ImageIO.IsSupportedImageFile(files[0]))
                e.Effect = DragDropEffects.Copy;
        };

        box.DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && ImageIO.IsSupportedImageFile(files[0]))
                onFileDropped(files[0]);
        };
    }

    // ---------------- Boxart/Cover tab (local file load/replace, auto-saves) ----------------

    private TabPage BuildBoxartTab()
    {
        var page = new TabPage("Boxart/Cover");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var loadRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var loadButton = new Button { Text = "Load Cover", AutoSize = true };
        loadButton.Click += (_, _) => LoadCoverAsset();
        loadRow.Controls.Add(loadButton);
        layout.Controls.Add(loadRow, 0, 0);

        _coverPreview.BorderStyle = BorderStyle.FixedSingle;
        _coverPreview.SizeMode = PictureBoxSizeMode.Zoom;
        _coverPreview.Dock = DockStyle.Fill;
        _coverPreview.BackColor = Color.WhiteSmoke;
        EnableImageDrop(_coverPreview, ApplyCoverFile);
        layout.Controls.Add(_coverPreview, 0, 1);

        var buttonRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var replaceButton = new Button { Text = "Replace Cover from file...", AutoSize = true };
        replaceButton.Click += (_, _) => ReplaceCoverFromFile();        buttonRow.Controls.Add(replaceButton);

        buttonRow.Controls.Add(_coverStatusLabel);
        _coverStatusLabel.Margin = new Padding(12, 8, 0, 0);
        _coverStatusLabel.AutoSize = true;
        layout.Controls.Add(buttonRow, 0, 2);

        page.Controls.Add(layout);
        return page;
    }    private void LoadCoverAsset()
    {
        string? folder = FindGameFolder(out string error);
        if (folder is null) { MessageBox.Show(this, error, "Can't load", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

        string titleId = _titleIdBox.Text.Trim();
        string assetPath = Path.Combine(folder, $"GC{titleId}.asset");

        try
        {
            _loadedCoverFile = AssetFile.LoadOrCreate(assetPath, out bool damaged);
            _loadedCoverPath = assetPath;
            _coverPreview.Image = _loadedCoverFile.GetImage(AssetType.Boxart);
            _coverStatusLabel.Text = damaged ? DamagedFileNote : _coverPreview.Image is null ? "No boxart set yet." : "Loaded.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "load the asset", assetPath), "Load failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ReplaceCoverFromFile()
    {
        using var dialog = new OpenFileDialog { Filter = ImageIO.OpenFileDialogFilter };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        ApplyCoverFile(dialog.FileName);
    }

    private void ApplyCoverFile(string path)
    {
        if (_loadedCoverFile is null)
        {
            LoadCoverAsset();
            if (_loadedCoverFile is null) return; // LoadCoverAsset already showed the error
        }

        try
        {
            using var loaded = ImageIO.LoadBitmap(path);
            Bitmap final = _autoResizeCoverArt
                ? ImageIO.ResizeToFit(loaded, ImageIO.AuroraCoverWidth, ImageIO.AuroraCoverHeight)
                : loaded;
            try
            {
                _loadedCoverFile.ReplaceImage(AssetType.Boxart, final, _useCompression);
            }
            finally
            {
                if (!ReferenceEquals(final, loaded)) final.Dispose();
            }
            _coverPreview.Image = _loadedCoverFile.GetImage(AssetType.Boxart);
            string titleId = _titleIdBox.Text.Trim();
            int savedCount = SaveToAllGameFolders(_loadedCoverFile, $"GC{titleId}.asset", AssetType.Boxart);
            string sizeNote = _autoResizeCoverArt ? $"resized to {ImageIO.AuroraCoverWidth}x{ImageIO.AuroraCoverHeight}, " : "";
            _coverStatusLabel.Text = savedCount > 1
                ? $"Saved ({sizeNote}{(_useCompression ? "BC3" : "uncompressed")}) to {savedCount} matching folders."
                : $"Saved ({sizeNote}{(_useCompression ? "BC3" : "uncompressed")}).";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "apply the image"), "Save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ---------------- Background tab ----------------

    private TabPage BuildBackgroundTab()
    {
        var page = new TabPage("Background");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var loadRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var loadButton = new Button { Text = "Load Background", AutoSize = true };
        loadButton.Click += (_, _) => LoadBackgroundAsset();
        loadRow.Controls.Add(loadButton);
        layout.Controls.Add(loadRow, 0, 0);

        _backgroundPreview.BorderStyle = BorderStyle.FixedSingle;
        _backgroundPreview.SizeMode = PictureBoxSizeMode.Zoom;
        _backgroundPreview.Dock = DockStyle.Fill;
        _backgroundPreview.BackColor = Color.WhiteSmoke;
        EnableImageDrop(_backgroundPreview, ApplyBackgroundFile);
        layout.Controls.Add(_backgroundPreview, 0, 1);

        var buttonRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var replaceButton = new Button { Text = "Replace Background from file...", AutoSize = true };
        replaceButton.Click += (_, _) => ReplaceBackgroundFromFile();
        buttonRow.Controls.Add(replaceButton);

        buttonRow.Controls.Add(_backgroundStatusLabel);
        _backgroundStatusLabel.Margin = new Padding(12, 8, 0, 0);
        _backgroundStatusLabel.AutoSize = true;
        layout.Controls.Add(buttonRow, 0, 2);

        page.Controls.Add(layout);
        return page;
    }

    private void LoadBackgroundAsset()
    {
        string? folder = FindGameFolder(out string error);
        if (folder is null) { MessageBox.Show(this, error, "Can't load", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

        string titleId = _titleIdBox.Text.Trim();
        string assetPath = Path.Combine(folder, $"BK{titleId}.asset");

        try
        {
            _loadedBackgroundFile = AssetFile.LoadOrCreate(assetPath, out bool damaged);
            _loadedBackgroundPath = assetPath;
            _backgroundPreview.Image = _loadedBackgroundFile.GetImage(AssetType.Background);
            _backgroundStatusLabel.Text = damaged ? DamagedFileNote : _backgroundPreview.Image is null ? "No background set yet." : "Loaded.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "load the asset", assetPath), "Load failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ReplaceBackgroundFromFile()
    {
        using var dialog = new OpenFileDialog { Filter = ImageIO.OpenFileDialogFilter };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        ApplyBackgroundFile(dialog.FileName);
    }

    private void ApplyBackgroundFile(string path)
    {
        if (_loadedBackgroundFile is null)
        {
            LoadBackgroundAsset();
            if (_loadedBackgroundFile is null) return;
        }

        try
        {
            using var newImage = ImageIO.LoadBitmap(path);
            _loadedBackgroundFile.ReplaceImage(AssetType.Background, newImage, _useCompression);
            _backgroundPreview.Image = _loadedBackgroundFile.GetImage(AssetType.Background);
            string titleId = _titleIdBox.Text.Trim();
            int savedCount = SaveToAllGameFolders(_loadedBackgroundFile, $"BK{titleId}.asset", AssetType.Background);
            _backgroundStatusLabel.Text = savedCount > 1 ? $"Saved to {savedCount} matching folders." : "Saved.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "apply the image"), "Save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ---------------- Icon/Banner tab ----------------

    private TabPage BuildIconBannerTab()
    {
        var page = new TabPage("Icon/Banner");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var loadRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var loadButton = new Button { Text = "Load Icon/Banner", AutoSize = true };
        loadButton.Click += (_, _) => LoadIconBannerAsset();
        loadRow.Controls.Add(loadButton);
        layout.Controls.Add(loadRow, 0, 0);

        layout.Controls.Add(new Label { Text = "Icon Preview (click to select)", AutoSize = true, Margin = new Padding(0, 8, 0, 2) }, 0, 1);
        _iconPreview.BorderStyle = BorderStyle.Fixed3D;
        _iconPreview.SizeMode = PictureBoxSizeMode.Zoom;
        _iconPreview.Width = 96;
        _iconPreview.Height = 96;
        _iconPreview.BackColor = Color.WhiteSmoke;
        _iconPreview.Cursor = Cursors.Hand;
        _iconPreview.Click += (_, _) => SelectIconOrBanner(AssetType.Icon);
        EnableImageDrop(_iconPreview, path => { SelectIconOrBanner(AssetType.Icon); ApplyIconOrBannerFile(AssetType.Icon, path); });
        layout.Controls.Add(_iconPreview, 0, 2);

        layout.Controls.Add(new Label { Text = "Banner Preview (click to select)", AutoSize = true, Margin = new Padding(0, 8, 0, 2) }, 0, 3);
        _bannerPreview.BorderStyle = BorderStyle.FixedSingle;
        _bannerPreview.SizeMode = PictureBoxSizeMode.Zoom;
        _bannerPreview.Width = 430;
        _bannerPreview.Height = 160;
        _bannerPreview.BackColor = Color.WhiteSmoke;
        _bannerPreview.Cursor = Cursors.Hand;
        _bannerPreview.Click += (_, _) => SelectIconOrBanner(AssetType.Banner);
        EnableImageDrop(_bannerPreview, path => { SelectIconOrBanner(AssetType.Banner); ApplyIconOrBannerFile(AssetType.Banner, path); });
        layout.Controls.Add(_bannerPreview, 0, 4);

        var buttonRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 12, 0, 0) };
        var replaceButton = new Button { Text = "Replace selected...", AutoSize = true };
        replaceButton.Click += (_, _) => ReplaceIconOrBanner();
        buttonRow.Controls.Add(replaceButton);

        buttonRow.Controls.Add(_iconBannerStatusLabel);
        _iconBannerStatusLabel.Margin = new Padding(12, 8, 0, 0);
        _iconBannerStatusLabel.AutoSize = true;
        layout.Controls.Add(buttonRow, 0, 5);

        page.Controls.Add(layout);
        return page;
    }

    private void SelectIconOrBanner(AssetType type)
    {
        _selectedIconBannerType = type;
        _iconPreview.BorderStyle = type == AssetType.Icon ? BorderStyle.Fixed3D : BorderStyle.FixedSingle;
        _bannerPreview.BorderStyle = type == AssetType.Banner ? BorderStyle.Fixed3D : BorderStyle.FixedSingle;
        _iconBannerStatusLabel.Text = $"{(type == AssetType.Icon ? "Icon" : "Banner")} selected.";
    }

    private void LoadIconBannerAsset()
    {
        string? folder = FindGameFolder(out string error);
        if (folder is null) { MessageBox.Show(this, error, "Can't load", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

        string titleId = _titleIdBox.Text.Trim();
        string assetPath = Path.Combine(folder, $"GL{titleId}.asset");

        try
        {
            _loadedIconBannerFile = AssetFile.LoadOrCreate(assetPath, out bool damaged);
            _loadedIconBannerPath = assetPath;
            _iconPreview.Image = _loadedIconBannerFile.GetImage(AssetType.Icon);
            _bannerPreview.Image = _loadedIconBannerFile.GetImage(AssetType.Banner);
            SelectIconOrBanner(AssetType.Icon);
            _iconBannerStatusLabel.Text = damaged ? DamagedFileNote : "Loaded.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "load the asset", assetPath), "Load failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ReplaceIconOrBanner()
    {
        using var dialog = new OpenFileDialog { Filter = ImageIO.OpenFileDialogFilter };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        ApplyIconOrBannerFile(_selectedIconBannerType, dialog.FileName);
    }

    private void ApplyIconOrBannerFile(AssetType type, string path)
    {
        // Always re-read the file from disk for the CURRENT Title ID before changing it. Reusing
        // a copy loaded earlier could belong to a different game (or be out of date) and would
        // write that other game's artwork into this one.
        _loadedIconBannerFile = null;
        LoadIconBannerAsset();
        if (_loadedIconBannerFile is null) return; // LoadIconBannerAsset already showed the error
        SelectIconOrBanner(type); // loading resets the selection to Icon

        var preview = type == AssetType.Icon ? _iconPreview : _bannerPreview;

        try
        {
            using var newImage = ImageIO.LoadBitmap(path);
            _loadedIconBannerFile.ReplaceImage(type, newImage, _useCompression);
            preview.Image = _loadedIconBannerFile.GetImage(type);
            string titleId = _titleIdBox.Text.Trim();
            int savedCount = SaveToAllGameFolders(_loadedIconBannerFile, $"GL{titleId}.asset", type);
            string slotName = type == AssetType.Icon ? "Icon" : "Banner";
            _iconBannerStatusLabel.Text = savedCount > 1 ? $"{slotName} saved to {savedCount} matching folders." : $"{slotName} saved.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "apply the image"), "Save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ---------------- Screenshots tab ----------------

    private TabPage BuildScreenshotsTab()
    {
        var page = new TabPage("Screenshots");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var loadRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var loadButton = new Button { Text = "Load Screenshots", AutoSize = true };
        loadButton.Click += (_, _) => LoadScreenshotsAsset();
        loadRow.Controls.Add(loadButton);
        layout.Controls.Add(loadRow, 0, 0);

        var selectRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        selectRow.Controls.Add(new Label { Text = "Select screenshot:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        _screenshotSelector.DropDownStyle = ComboBoxStyle.DropDownList;
        _screenshotSelector.Width = 160;
        for (int i = 1; i <= 20; i++)
            _screenshotSelector.Items.Add($"Screenshot {i}");
        _screenshotSelector.SelectedIndexChanged += (_, _) => ShowSelectedScreenshot();
        _screenshotSelector.SelectedIndex = 0; // show a real selection immediately, matching the other tabs' ready-to-use look
        selectRow.Controls.Add(_screenshotSelector);
        layout.Controls.Add(selectRow, 0, 1);

        _screenshotPreview.BorderStyle = BorderStyle.FixedSingle;
        _screenshotPreview.SizeMode = PictureBoxSizeMode.Zoom;
        _screenshotPreview.Dock = DockStyle.Fill;
        _screenshotPreview.BackColor = Color.WhiteSmoke;
        EnableImageDrop(_screenshotPreview, ApplyScreenshotFile);
        layout.Controls.Add(_screenshotPreview, 0, 2);

        var buttonRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var replaceButton = new Button { Text = "Replace selected screenshot from file...", AutoSize = true };
        replaceButton.Click += (_, _) => ReplaceScreenshotFromFile();
        buttonRow.Controls.Add(replaceButton);

        buttonRow.Controls.Add(_screenshotStatusLabel);
        _screenshotStatusLabel.Margin = new Padding(12, 8, 0, 0);
        _screenshotStatusLabel.AutoSize = true;
        layout.Controls.Add(buttonRow, 0, 3);

        page.Controls.Add(layout);
        return page;
    }

    private static AssetType ScreenshotTypeForIndex(int index) => (AssetType)(1u << (5 + index)); // 0-based index -> Screenshot1..20

    private void LoadScreenshotsAsset()
    {
        string? folder = FindGameFolder(out string error);
        if (folder is null) { MessageBox.Show(this, error, "Can't load", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

        string titleId = _titleIdBox.Text.Trim();
        string assetPath = Path.Combine(folder, $"SS{titleId}.asset");

        try
        {
            _loadedScreenshotsFile = AssetFile.LoadOrCreate(assetPath, out bool damaged);
            _loadedScreenshotsPath = assetPath;
            _screenshotStatusLabel.Text = "Loaded.";
            if (_screenshotSelector.SelectedIndex < 0)
                _screenshotSelector.SelectedIndex = 0;
            else
                ShowSelectedScreenshot();
            if (damaged) _screenshotStatusLabel.Text = DamagedFileNote;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "load the asset", assetPath), "Load failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowSelectedScreenshot()
    {
        if (_loadedScreenshotsFile is null || _screenshotSelector.SelectedIndex < 0) return;
        var type = ScreenshotTypeForIndex(_screenshotSelector.SelectedIndex);
        _screenshotPreview.Image = _loadedScreenshotsFile.GetImage(type);
        _screenshotStatusLabel.Text = _screenshotPreview.Image is null ? "Empty slot." : "Loaded.";
    }

    private void ReplaceScreenshotFromFile()
    {
        using var dialog = new OpenFileDialog { Filter = ImageIO.OpenFileDialogFilter };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        ApplyScreenshotFile(dialog.FileName);
    }

    private void ApplyScreenshotFile(string path)
    {
        // Always re-read from disk for the CURRENT Title ID (see ApplyIconOrBannerFile).
        _loadedScreenshotsFile = null;
        LoadScreenshotsAsset();
        if (_loadedScreenshotsFile is null) return; // LoadScreenshotsAsset already showed the error
        if (_screenshotSelector.SelectedIndex < 0)
            _screenshotSelector.SelectedIndex = 0;

        var type = ScreenshotTypeForIndex(_screenshotSelector.SelectedIndex);

        try
        {
            using var newImage = ImageIO.LoadBitmap(path);
            _loadedScreenshotsFile.ReplaceImage(type, newImage, _useCompression);
            _screenshotPreview.Image = _loadedScreenshotsFile.GetImage(type);
            string titleId = _titleIdBox.Text.Trim();
            int savedCount = SaveToAllGameFolders(_loadedScreenshotsFile, $"SS{titleId}.asset", type);
            _screenshotStatusLabel.Text = savedCount > 1 ? $"Saved to {savedCount} matching folders." : "Saved.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "apply the image"), "Save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ---------------- Online Assets tab (search XboxUnity, browse as a slideshow, save) ----------------

    private TabPage BuildOnlineAssetsTab()
    {
        var page = new TabPage("Online Assets");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // 0: covers heading + search
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));      // 1: cover viewer
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // 2: prev / next / use
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // 3: x360db
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // 4: IGDB
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));      // 5: the one status line

        var tips = _tooltips;
        var headingFont = new Font(Font, FontStyle.Bold);
        Label Heading(string text) => new Label { Text = text, Font = headingFont, AutoSize = true, Margin = new Padding(0, 7, 12, 0) };

        // --- Covers (XboxUnity) ---
        var searchRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        searchRow.Controls.Add(Heading("Covers (XboxUnity)"));
        var searchButton = new Button { Text = "Search Covers", AutoSize = true };
        searchButton.Click += async (_, _) => await SearchCoversAsync();
        tips.SetToolTip(searchButton, "Finds covers for the Title ID above. Browse them below, then click \"Use this cover\".");
        searchRow.Controls.Add(searchButton);
        layout.Controls.Add(searchRow, 0, 0);

        // --- slideshow ---
        var slideArea = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };

        _slidePreview.SizeMode = PictureBoxSizeMode.Zoom;
        _slidePreview.BackColor = Color.WhiteSmoke;
        _slidePreview.Dock = DockStyle.Fill;
        slideArea.Controls.Add(_slidePreview);

        // Sidebar of every cover found, so you can jump straight to one instead of stepping
        // through with Prev/Next. AutoScroll gives a vertical scrollbar automatically once the
        // thumbnails overflow the panel's height.
        _coverSidebar.Dock = DockStyle.Right;
        _coverSidebar.Width = 130;
        _coverSidebar.AutoScroll = true;
        _coverSidebar.WrapContents = false;
        _coverSidebar.FlowDirection = FlowDirection.TopDown;
        _coverSidebar.Padding = new Padding(4);
        _coverSidebar.BackColor = Color.Gainsboro;
        slideArea.Controls.Add(_coverSidebar);

        layout.Controls.Add(slideArea, 0, 1);

        var navRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };

        _slidePrevButton.Text = "< Prev";
        _slidePrevButton.AutoSize = true;
        _slidePrevButton.Enabled = false;
        _slidePrevButton.Click += async (_, _) => await ShowSlide(_currentCoverIndex - 1);
        navRow.Controls.Add(_slidePrevButton);

        _slideCounterLabel.AutoSize = true;
        _slideCounterLabel.Margin = new Padding(8, 8, 8, 0);
        _slideCounterLabel.Text = "No covers loaded";
        navRow.Controls.Add(_slideCounterLabel);

        _slideNextButton.Text = "Next >";
        _slideNextButton.AutoSize = true;
        _slideNextButton.Enabled = false;
        _slideNextButton.Click += async (_, _) => await ShowSlide(_currentCoverIndex + 1);
        navRow.Controls.Add(_slideNextButton);

        _slideCaptionLabel.AutoSize = true;
        _slideCaptionLabel.Margin = new Padding(20, 8, 8, 0);
        navRow.Controls.Add(_slideCaptionLabel);

        _useThisCoverButton.Text = "Use this cover";
        _useThisCoverButton.AutoSize = true;
        _useThisCoverButton.Margin = new Padding(20, 3, 0, 0);
        _useThisCoverButton.Enabled = false;
        _useThisCoverButton.Click += async (_, _) => await UseCurrentSlideAsync();
        navRow.Controls.Add(_useThisCoverButton);

        layout.Controls.Add(navRow, 0, 2);


        // --- x360db: Background + Icon + Banner in one click, and game info ---
        var x360DbRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 10, 0, 0) };
        x360DbRow.Controls.Add(Heading("Artwork and info (x360db)"));

        _getArtworkButton.Text = "Get Background, Icon + Banner";
        _getArtworkButton.AutoSize = true;
        _getArtworkButton.Click += async (_, _) => await FetchAllX360DbArtworkAsync();
        tips.SetToolTip(_getArtworkButton, "Downloads the Background, Icon and Banner for the Title ID above from x360db and saves them. " +
            "If x360db has no icon, XboxUnity's icon is used.");
        x360DbRow.Controls.Add(_getArtworkButton);

        var applyMetadataButton = new Button { Text = "Apply Metadata (this game)", AutoSize = true };
        applyMetadataButton.Click += async (_, _) => await ApplyX360DbMetadataToContentDbAsync();
        tips.SetToolTip(applyMetadataButton, "Fills in title, description, publisher, developer and release date in content.db. " +
            "Shows exactly what will change and asks first. For every game at once, use \"Batch Apply Metadata\" at the top.");
        x360DbRow.Controls.Add(applyMetadataButton);
        layout.Controls.Add(x360DbRow, 0, 3);

        // --- Screenshots (IGDB) ---
        var igdbRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        igdbRow.Controls.Add(Heading("Screenshots (IGDB)"));        var screenshotsButton = new Button { Text = "Get Screenshots", AutoSize = true };
        screenshotsButton.Click += async (_, _) => await FetchIgdbScreenshotsAsync();
        tips.SetToolTip(screenshotsButton, "Downloads screenshots from IGDB. Needs a free Twitch Client ID/Secret (Settings > IGDB API Credentials...) " +
            "and works best after \"Scan For Games\", so IGDB has a real game name to search for.");
        igdbRow.Controls.Add(screenshotsButton);
        layout.Controls.Add(igdbRow, 0, 4);

        // --- The one status line for this whole tab: always says what just happened ---
        _onlineStatusLabel.AutoSize = false;
        _onlineStatusLabel.Dock = DockStyle.Fill;
        _onlineStatusLabel.Margin = new Padding(0, 8, 0, 0);
        _onlineStatusLabel.Text = "Pick a game at the top, then use a button above.";
        layout.Controls.Add(_onlineStatusLabel, 0, 5);

        page.Controls.Add(layout);
        return page;
    }

    private async Task SearchCoversAsync()
    {
        string titleId = _titleIdBox.Text.Trim();
        if (titleId.Length != 8)
        {
            MessageBox.Show(this, "Enter an 8-character Title ID first.", "Missing Title ID", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _searchResults = new List<CoverInfo>();
        _searchTitleId = titleId;
        _currentCoverIndex = -1;
        var previousSlideImage = _slidePreview.Image;
        _slidePreview.Image = null;
        previousSlideImage?.Dispose();
        foreach (Control thumbnail in _coverSidebar.Controls)
            thumbnail.Dispose();
        _coverSidebar.Controls.Clear();
        _sidebarThumbnails.Clear();
        _slideCounterLabel.Text = "Searching...";
        _slideCaptionLabel.Text = "";
        _slidePrevButton.Enabled = false;
        _slideNextButton.Enabled = false;
        _useThisCoverButton.Enabled = false;
        _onlineStatusLabel.Text = "Searching...";

        try
        {
            var covers = await _xboxUnity.GetCoversAsync(titleId);
            if (covers.Count == 0)
            {
                _onlineStatusLabel.Text = "No covers found for this Title ID.";
                _slideCounterLabel.Text = "No covers found";
                return;
            }

            _searchResults = covers;
            _onlineStatusLabel.Text = $"Found {covers.Count} cover(s). Browse with Prev/Next or the list on the right.";
            BuildSidebarThumbnails();
            await ShowSlide(0);
        }
        catch (Exception ex)
        {
            _onlineStatusLabel.Text = $"Search failed: {ex.Message} (XboxUnity may be down right now - try again later)";
            _slideCounterLabel.Text = "Search failed";
        }
    }

    /// <summary>Builds one clickable thumbnail per search result in the sidebar; each loads its
    /// small-size image asynchronously and independently so the list appears immediately rather
    /// than waiting on every download.</summary>
    private void BuildSidebarThumbnails()
    {
        for (int i = 0; i < _searchResults.Count; i++)
        {
            int index = i; // capture for the click handler
            var cover = _searchResults[i];

            var thumb = new PictureBox
            {
                Width = 100,
                Height = 130,
                SizeMode = PictureBoxSizeMode.Zoom,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(4),
                Cursor = Cursors.Hand,
                BackColor = Color.WhiteSmoke,
            };
            var tip = new ToolTip();
            thumb.Disposed += (_, _) => tip.Dispose();
            tip.SetToolTip(thumb, (cover.Official ? "Official" : $"by {cover.Username}") + $" - rating {cover.Rating}/5");
            thumb.Click += async (_, _) => await ShowSlide(index);

            _coverSidebar.Controls.Add(thumb);
            _sidebarThumbnails.Add(thumb);

            _ = LoadSidebarThumbnailAsync(thumb, cover.CoverId);
        }
    }

    private async Task LoadSidebarThumbnailAsync(PictureBox box, string coverId)
    {
        try
        {
            byte[] bytes = await _xboxUnity.DownloadCoverAsync(coverId, "small");
            using var ms = new MemoryStream(bytes);
            using var source = Image.FromStream(ms);
            var image = new Bitmap(source); // detach from the stream before it is disposed
            if (box.IsDisposed)
            {
                image.Dispose();
                return;
            }
            var previous = box.Image;
            box.Image = image;
            previous?.Dispose();
        }
        catch
        {
            // leave the thumbnail blank on failure; it's still clickable
        }
    }

    private async Task ShowSlide(int index)
    {
        if (index < 0 || index >= _searchResults.Count) return;
        _currentCoverIndex = index;

        // Highlight the matching sidebar thumbnail and make sure it's scrolled into view -
        // keeps the sidebar in sync whether you got here via a thumbnail click or Prev/Next.
        for (int i = 0; i < _sidebarThumbnails.Count; i++)
            _sidebarThumbnails[i].BorderStyle = i == index ? BorderStyle.Fixed3D : BorderStyle.FixedSingle;
        if (index < _sidebarThumbnails.Count)
            _coverSidebar.ScrollControlIntoView(_sidebarThumbnails[index]);

        var cover = _searchResults[index];
        _slideCounterLabel.Text = $"{index + 1} of {_searchResults.Count}";
        _slideCaptionLabel.Text = (cover.Official ? "Official" : $"by {cover.Username}") + $" - rating {cover.Rating}/5";
        _slidePrevButton.Enabled = index > 0;
        _slideNextButton.Enabled = index < _searchResults.Count - 1;
        _useThisCoverButton.Enabled = false;
        var previousSlideImage = _slidePreview.Image;
        _slidePreview.Image = null;
        previousSlideImage?.Dispose();

        try
        {
            byte[] bytes = await _xboxUnity.DownloadCoverAsync(cover.CoverId, "large");
            using var ms = new MemoryStream(bytes);
            using var source = Image.FromStream(ms);
            var image = new Bitmap(source); // detach from the stream before it is disposed
            if (_currentCoverIndex != index || IsDisposed)
            {
                image.Dispose();
                return;
            }
            _slidePreview.Image = image;
            _useThisCoverButton.Enabled = true;
        }
        catch (Exception ex)
        {
            _onlineStatusLabel.Text = $"Failed to load this cover: {ex.Message}";
        }
    }

    private async Task UseCurrentSlideAsync()
    {
        if (_currentCoverIndex < 0 || _currentCoverIndex >= _searchResults.Count) return;
        if (string.IsNullOrWhiteSpace(_searchTitleId) ||
            !_titleIdBox.Text.Trim().Equals(_searchTitleId, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "The selected game changed after this cover search. Search covers again for the current Title ID before saving.",
                "Title ID changed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // Capture both the Title ID and its matching folders before the download. The shared
        // game selector can change while the network request is running.
        string titleId = _searchTitleId;
        var targetFolders = FindAllGameFolders(out string error);
        if (targetFolders.Count == 0)
        {
            MessageBox.Show(this, error, "Can't save", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var confirm = MessageBox.Show(this,
            "Use this cover and overwrite the existing GC asset for this Title ID?",
            "Confirm", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes) return;

        var cover = _searchResults[_currentCoverIndex];
        _onlineStatusLabel.Text = "Saving cover...";
        _useThisCoverButton.Enabled = false;
        try
        {
            byte[] bytes = await _xboxUnity.DownloadCoverAsync(cover.CoverId, "large");
            using var ms = new MemoryStream(bytes);
            using var bitmap = new Bitmap(ms);
            Bitmap final = _autoResizeCoverArt
                ? ImageIO.ResizeToFit(bitmap, ImageIO.AuroraCoverWidth, ImageIO.AuroraCoverHeight)
                : bitmap;

            int savedCount = 0;
            var failures = new List<string>();
            AssetFile? primaryAssetFile = null;
            string primaryAssetPath = Path.Combine(targetFolders[0], $"GC{titleId}.asset");
            try
            {
                foreach (string targetFolder in targetFolders)
                {
                    string path = Path.Combine(targetFolder, $"GC{titleId}.asset");
                    try
                    {
                        // Keep each install's existing asset data instead of cloning one folder.
                        var assetFile = AssetFile.LoadOrCreate(path);
                        assetFile.ReplaceImage(AssetType.Boxart, final, _useCompression);
                        assetFile.Save(path);
                        savedCount++;
                        if (string.Equals(targetFolder, targetFolders[0], StringComparison.OrdinalIgnoreCase))
                            primaryAssetFile = assetFile;
                    }
                    catch (Exception ex)
                    {
                        failures.Add($"{Path.GetFileName(targetFolder)} ({ex.Message})");
                    }
                }
            }
            finally
            {
                if (!ReferenceEquals(final, bitmap)) final.Dispose();
            }

            // Keep the Boxart/Cover tab in sync if its own file was updated.
            if (_loadedCoverPath == primaryAssetPath && primaryAssetFile is not null)
            {
                _loadedCoverFile = primaryAssetFile;
                var previousPreview = _coverPreview.Image;
                _coverPreview.Image = primaryAssetFile.GetImage(AssetType.Boxart);
                previousPreview?.Dispose();
                _coverStatusLabel.Text = "Updated from Online Assets.";
            }

            _onlineStatusLabel.Text = savedCount == 0
                ? $"Failed to save cover for {titleId}. {string.Join("; ", failures.Take(3))}"
                : $"Saved cover for {titleId} to {savedCount}/{targetFolders.Count} matching folders." +
                    (failures.Count > 0 ? $" Failed: {string.Join("; ", failures.Take(3))}" : "");
        }
        catch (Exception ex)
        {
            _onlineStatusLabel.Text = FileOperationError.Format(ex, "save the selected cover");
        }
        finally
        {
            _useThisCoverButton.Enabled = _currentCoverIndex >= 0 && _currentCoverIndex < _searchResults.Count &&
                _slidePreview.Image is not null;
        }
    }

    /// <summary>Builds the IGDB client from current settings on first use, or reuses the
    /// existing one (rebuilt automatically if the credentials dialog just changed them).</summary>
    private IgdbClient GetIgdbClient() => _igdb ??= new IgdbClient(_settings.IgdbClientId, _settings.IgdbClientSecret);

    /// <summary>
    /// Figures out a game NAME for IGDB to search on, since IGDB has no concept of Xbox Title
    /// IDs. Prefers the already-resolved name from the Games dropdown (if it matches the
    /// current Title ID and isn't an "Unknown Title" placeholder), then falls back to asking
    /// x360db, since both of those are already-verified name sources rather than a guess.
    /// </summary>
    private async Task<string?> ResolveGameNameAsync(string titleId)
    {
        if (_gameSelector.SelectedItem is GameEntry entry &&
            entry.TitleId.Equals(titleId, StringComparison.OrdinalIgnoreCase) &&
            !entry.DisplayName.StartsWith("Unknown Title", StringComparison.OrdinalIgnoreCase))
        {
            int splitIndex = entry.DisplayName.LastIndexOf(" (", StringComparison.Ordinal);
            return splitIndex > 0 ? entry.DisplayName[..splitIndex] : entry.DisplayName;
        }

        try
        {
            var info = await _x360Db.GetGameInfoAsync(titleId);
            if (!string.IsNullOrWhiteSpace(info?.TitleFull)) return info!.TitleFull;
        }
        catch
        {
            // fall through to null below
        }

        return null;
    }

    /// <summary>Searches IGDB for the current Title ID's Xbox 360 screenshots and saves them
    /// into Screenshot1..N slots of SS{TitleId}.asset, across every matching GameData folder.</summary>
    private async Task FetchIgdbScreenshotsAsync()
    {
        var igdb = GetIgdbClient();
        if (!igdb.HasCredentials)
        {
            MessageBox.Show(this, "Set your IGDB Client ID and Secret first (Settings > IGDB API Credentials...).",
                "IGDB not configured", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var targetFolders = FindAllGameFolders(out string error);
        if (targetFolders.Count == 0)
        {
            MessageBox.Show(this, error, "Can't save", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string folder = targetFolders[0];
        string titleId = _titleIdBox.Text.Trim();
        _igdbStatusLabel.Text = "Resolving game name...";
        string? gameName = await ResolveGameNameAsync(titleId);
        if (gameName is null)
        {
            _igdbStatusLabel.Text = "Couldn't resolve a game name for this Title ID - " +
                "pick it from the Games dropdown (Scan GameData for games) first, so IGDB knows what to search for.";
            return;
        }

        _igdbStatusLabel.Text = $"Searching IGDB for \"{gameName}\" screenshots...";
        try
        {
            var screenshots = await igdb.SearchScreenshotsAsync(gameName);
            if (screenshots.Count == 0)
            {
                _igdbStatusLabel.Text = $"No Xbox 360 screenshots found on IGDB for \"{gameName}\".";
                return;
            }

            string fileName = $"SS{titleId}.asset";
            string assetPath = Path.Combine(folder, fileName);
            var assetFile = AssetFile.LoadOrCreate(assetPath);

            int saved = 0;
            for (int i = 0; i < screenshots.Count && i < 20; i++)
            {
                byte[] bytes = await igdb.DownloadImageAsync(screenshots[i].ImageId);
                using var ms = new MemoryStream(bytes);
                using var bitmap = new Bitmap(ms);
                assetFile.ReplaceImage(ScreenshotTypeForIndex(i), bitmap, _useCompression);
                saved++;
            }

            int savedFolders = SaveImagesToFolders(assetFile, fileName, targetFolders, Enumerable.Range(0, saved).Select(ScreenshotTypeForIndex).ToArray());
            _igdbStatusLabel.Text = savedFolders > 1
                ? $"Saved {saved} screenshot(s) to {savedFolders} matching folders (Title ID {titleId})."
                : $"Saved {saved} screenshot(s) to {assetPath}";
        }
        catch (Exception ex)
        {
            _igdbStatusLabel.Text = FileOperationError.Format(ex, "fetch and save screenshots");
        }
    }

    private async Task FetchAllX360DbArtworkAsync()
    {
        // Capture the matching folders before any network awaits. The Title ID or selected
        // game can change while downloads are running, so never re-read the shared controls later.
        var targetFolders = FindAllGameFolders(out string error);
        if (targetFolders.Count == 0)
        {
            MessageBox.Show(this, error, "Can't save", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string titleId = _titleIdBox.Text.Trim();
        _getArtworkButton.Enabled = false;
        _onlineStatusLabel.Text = $"Downloading Background, Icon and Banner for {titleId} from x360db...";
        try
        {
            var backgroundTask = TryDownloadX360DbAsync(titleId, "background");
            var iconTask = TryDownloadX360DbAsync(titleId, "icon");
            var bannerTask = TryDownloadX360DbAsync(titleId, "banner");
            byte[]? background = await backgroundTask;
            byte[]? icon = await iconTask;
            byte[]? banner = await bannerTask;

            bool iconFromXboxUnity = false;
            if (icon is null)
            {
                try
                {
                    icon = await _xboxUnity.DownloadIconAsync(titleId);
                    iconFromXboxUnity = icon is not null;
                }
                catch
                {
                    // XboxUnity has no icon either
                }
            }

            _onlineStatusLabel.Text = "Saving...";
            int backgroundSaved = 0;
            int iconSaved = 0;
            int bannerSaved = 0;
            var failures = new List<string>();

            // Each GameData folder can contain different existing GL slots. Load and update
            // each folder's own file instead of copying the first folder's GL file everywhere.
            foreach (string targetFolder in targetFolders)
            {
                if (background is not null)
                {
                    try
                    {
                        string path = Path.Combine(targetFolder, $"BK{titleId}.asset");
                        var file = AssetFile.LoadOrCreate(path);
                        if (TryReplaceImage(file, AssetType.Background, background))
                        {
                            file.Save(path);
                            backgroundSaved++;
                        }
                        else
                        {
                            failures.Add($"Background in {Path.GetFileName(targetFolder)} (invalid image)");
                        }
                    }
                    catch (Exception ex)
                    {
                        failures.Add($"Background in {Path.GetFileName(targetFolder)} ({ex.Message})");
                    }
                }

                if (icon is not null || banner is not null)
                {
                    try
                    {
                        string path = Path.Combine(targetFolder, $"GL{titleId}.asset");
                        var file = AssetFile.LoadOrCreate(path);
                        bool changed = false;
                        bool iconChanged = false;
                        bool bannerChanged = false;

                        if (icon is not null)
                        {
                            iconChanged = TryReplaceImage(file, AssetType.Icon, icon);
                            changed |= iconChanged;
                            if (!iconChanged)
                                failures.Add($"Icon in {Path.GetFileName(targetFolder)} (invalid image)");
                        }

                        if (banner is not null)
                        {
                            bannerChanged = TryReplaceImage(file, AssetType.Banner, banner);
                            changed |= bannerChanged;
                            if (!bannerChanged)
                                failures.Add($"Banner in {Path.GetFileName(targetFolder)} (invalid image)");
                        }

                        if (changed)
                        {
                            file.Save(path);
                            if (iconChanged) iconSaved++;
                            if (bannerChanged) bannerSaved++;
                        }
                    }
                    catch (Exception ex)
                    {
                        failures.Add($"Icon/Banner in {Path.GetFileName(targetFolder)} ({ex.Message})");
                    }
                }
            }

            var saved = new List<string>();
            var unavailable = new List<string>();
            if (background is null) unavailable.Add("Background (not found or download failed)");
            else if (backgroundSaved > 0) saved.Add($"Background ({backgroundSaved}/{targetFolders.Count} folders)");
            else unavailable.Add("Background (couldn't be saved)");

            if (icon is null) unavailable.Add("Icon (not found or download failed)");
            else if (iconSaved > 0)
                saved.Add(iconFromXboxUnity
                    ? $"Icon from XboxUnity ({iconSaved}/{targetFolders.Count} folders)"
                    : $"Icon ({iconSaved}/{targetFolders.Count} folders)");
            else unavailable.Add("Icon (couldn't be saved)");

            if (banner is null) unavailable.Add("Banner (not found or download failed)");
            else if (bannerSaved > 0) saved.Add($"Banner ({bannerSaved}/{targetFolders.Count} folders)");
            else unavailable.Add("Banner (couldn't be saved)");

            if (failures.Count > 0)
                unavailable.Add($"Folder errors: {string.Join("; ", failures.Take(3))}" +
                    (failures.Count > 3 ? $" and {failures.Count - 3} more" : ""));

            _onlineStatusLabel.Text = saved.Count == 0
                ? $"Nothing saved for {titleId}. {string.Join(". ", unavailable)}"
                : $"Done for {titleId}. Saved: {string.Join(", ", saved)}." +
                    (unavailable.Count > 0 ? $" Not available: {string.Join(". ", unavailable)}." : "");
        }
        catch (Exception ex)
        {
            _onlineStatusLabel.Text = $"Couldn't get artwork for {titleId}: {ex.Message}";
        }
        finally
        {
            _getArtworkButton.Enabled = true;
        }
    }

    /// <summary>Downloads one x360db artwork type; returns null if x360db doesn't have it or the download fails.</summary>
    private async Task<byte[]?> TryDownloadX360DbAsync(string titleId, string type)
    {
        try { return await _x360Db.DownloadArtworkAsync(titleId, type); }
        catch { return null; }    }

    /// <summary>Decodes downloaded image bytes and puts them into the given slot. False if the bytes aren't a usable image.</summary>
    private bool TryReplaceImage(AssetFile file, AssetType type, byte[] imageBytes)
    {
        try
        {
            using var ms = new MemoryStream(imageBytes);
            using var bitmap = new Bitmap(ms);
            file.ReplaceImage(type, bitmap, _useCompression);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Fetches x360db's metadata for the current Title ID, compares it against what's already
    /// in content.db, shows exactly what would change, and only writes if the user confirms.
    /// GenreFlag/LiveRating are deliberately left untouched - those are Xbox Live's own encoded
    /// bitflag/rating systems and there's no verified mapping from x360db's plain-text genre
    /// list or user rating onto them, so guessing would risk writing wrong values into a real
    /// library database rather than just a missing image.
    /// </summary>
    private async Task ApplyX360DbMetadataToContentDbAsync()
    {
        string titleId = _titleIdBox.Text.Trim();
        if (!IsHex8(titleId))
        {
            MessageBox.Show(this, "Enter an 8-character hexadecimal Title ID first.", "Missing Title ID", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string? dbPath = LocateContentDb();
        if (dbPath is null) return;

        _x360DbStatusLabel.Text = "Checking Original Xbox metadata...";
        OriginalXboxGameInfo? originalInfo = null;
        X360DbGameInfo? x360Info = null;
        string? originalError = null;
        try
        {
            originalInfo = await _originalXbox.GetGameInfoAsync(titleId);
        }
        catch (Exception ex)
        {
            originalError = ex.Message;
        }

        // A Title ID match alone is not enough. The Original Xbox index may only have a title
        // and publisher, so ask x360db for any missing fields and merge the best available data.
        bool needsFallback = MetadataFallbackPolicy.ShouldQueryXbox360Fallback(originalInfo);
        if (needsFallback)
        {
            _x360DbStatusLabel.Text = "Checking x360db for missing metadata and ratings...";
            try { x360Info = await _x360Db.GetGameInfoAsync(titleId); }
            catch (Exception ex)
            {
                if (originalInfo is null)
                {
                    _x360DbStatusLabel.Text = $"Metadata lookup failed: {ex.Message}";
                    return;
                }
            }
        }

        if (originalInfo is null && x360Info is null)
        {
            _x360DbStatusLabel.Text = originalError is null
                ? $"Title ID {titleId} wasn't found by either metadata source."
                : $"Original Xbox lookup failed ({originalError}) and x360db had no match.";
            return;
        }

        string? titleName = MetadataFallbackPolicy.FirstAvailable(originalInfo?.TitleName, x360Info?.TitleFull);
        string? description = MetadataFallbackPolicy.FirstAvailable(originalInfo?.Description, x360Info?.DescriptionFull);
        string? publisher = MetadataFallbackPolicy.FirstAvailable(originalInfo?.Publisher, x360Info?.Publisher);
        string? developer = MetadataFallbackPolicy.FirstAvailable(originalInfo?.Developer, x360Info?.Developer);
        string? releaseDate = NormalizeReleaseDate(MetadataFallbackPolicy.FirstAvailable(originalInfo?.ReleaseDate, x360Info?.ReleaseDate));
        double? liveRating = ParseLiveRating(x360Info?.UserRating);

        List<ContentDbFieldChange> changes;
        try
        {
            changes = ContentDbUpdater.PreviewChanges(dbPath, titleId,
                titleName, description, publisher, developer, releaseDate, liveRating);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Failed to read content.db: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (changes.Count == 0)
        {
            _x360DbStatusLabel.Text = $"No changes to make for {titleId}. The available sources had no additional fields to apply, or the game isn't in ContentItems/DvdCache yet.";
            return;
        }

        var preview = new System.Text.StringBuilder();
        preview.AppendLine($"This will update content.db for Title ID {titleId}:");
        preview.AppendLine();
        foreach (var change in changes)
        {
            preview.AppendLine($"{FormatChangeLabel(change)}:");
            preview.AppendLine($"  From: {TruncateForPreview(change.OldValue)}");
            preview.AppendLine($"  To:   {TruncateForPreview(change.NewValue)}");
            preview.AppendLine();
        }
        if (x360Info is not null && liveRating is not null)
            preview.AppendLine("LiveRating uses x360db's average user rating. The current x360db schema does not provide a LiveRaters count, so that column will be left unchanged.");
        preview.AppendLine("Apply these changes to content.db now?");

        var confirm = MessageBox.Show(this, preview.ToString(), "Confirm content.db update",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes) { _x360DbStatusLabel.Text = "content.db update cancelled."; return; }

        try
        {
            string backupPath = ContentDbUpdater.BackupDatabase(dbPath);
            int updated = ContentDbUpdater.ApplyChanges(dbPath, titleId,
                titleName, description, publisher, developer, releaseDate, liveRating);
            _x360DbStatusLabel.Text =
                $"Updated {updated} row(s) in content.db. Backup: {Path.GetFileName(backupPath)}";
        }
        catch (Exception ex)
        {
            _x360DbStatusLabel.Text = $"Failed to update content.db: {ex.Message}";
        }
    }

    /// <summary>
    /// Looks up every Title ID in both metadata sources. Original Xbox is checked first using
    /// MobCat's exact Title ID index; IDs not found there fall back to x360db. All proposed
    /// changes are combined into one preview and written only after confirmation and backup.
    /// </summary>
    private async Task BatchApplyX360DbMetadataAsync()
    {
        string? dbPath = LocateContentDb();
        if (dbPath is null) return;

        _batchMetadataButton.Enabled = false;
        try
        {
            List<string> titleIds;
            try
            {
                titleIds = await Task.Run(() => ContentDbUpdater.GetAllTitleIdsHex(dbPath));
            }
            catch (Exception readEx)
            {
                MessageBox.Show(this, $"Failed to read content.db: {readEx.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (titleIds.Count == 0)
            {
                MessageBox.Show(this, "No games were found in content.db yet. Aurora adds them itself when it scans your drive.",
                    "Nothing to update", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // Warm the Original Xbox client's cached source files before concurrent lookups.
            // This avoids multiple first-run downloads racing to the same temporary cache file.
            var originalInfos = new OriginalXboxGameInfo?[titleIds.Count];
            var originalLookupFailed = new bool[titleIds.Count];
            try
            {
                originalInfos[0] = await _originalXbox.GetGameInfoAsync(titleIds[0]);
            }
            catch
            {
                originalLookupFailed[0] = true;
            }

            int originalCompleted = 1;
            using (var throttle = new SemaphoreSlim(3))
            {
                var originalLookups = titleIds.Skip(1).Select(async (titleId, offset) =>
                {
                    await throttle.WaitAsync();
                    try
                    {
                        originalInfos[offset + 1] = await _originalXbox.GetGameInfoAsync(titleId);
                    }
                    catch
                    {
                        originalLookupFailed[offset + 1] = true;
                    }
                    finally
                    {
                        throttle.Release();
                        int done = Interlocked.Increment(ref originalCompleted);
                        if (IsHandleCreated)
                            BeginInvoke((MethodInvoker)(() => _toolsStatusLabel.Text =
                                $"Checking Original Xbox metadata... {done}/{titleIds.Count}"));
                    }
                });
                await Task.WhenAll(originalLookups);
            }

            var x360Indexes = Enumerable.Range(0, titleIds.Count)
                .Where(i => MetadataFallbackPolicy.ShouldQueryXbox360Fallback(originalInfos[i]))
                .ToList();
            var x360Infos = new X360DbGameInfo?[titleIds.Count];
            var x360LookupFailed = new bool[titleIds.Count];
            int x360Completed = 0;
            using (var throttle = new SemaphoreSlim(5))
            {
                var x360Lookups = x360Indexes.Select(async index =>
                {
                    await throttle.WaitAsync();
                    try
                    {
                        x360Infos[index] = await _x360Db.GetGameInfoAsync(titleIds[index]);
                    }
                    catch
                    {
                        x360LookupFailed[index] = true;
                    }
                    finally
                    {
                        throttle.Release();
                        int done = Interlocked.Increment(ref x360Completed);
                        if (IsHandleCreated)
                            BeginInvoke((MethodInvoker)(() => _toolsStatusLabel.Text =
                                $"Checking Xbox 360 metadata... {done}/{x360Indexes.Count}"));
                    }
                });
                await Task.WhenAll(x360Lookups);
            }

            var items = new List<ContentDbBatchItem>();
            var metadataFound = new bool[titleIds.Count];
            var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int originalCount = 0;
            int x360Count = 0;
            int x360SupplementCount = 0;
            int ratedCount = 0;
            for (int i = 0; i < titleIds.Count; i++)
            {
                var originalInfo = originalInfos[i];
                var x360Info = x360Infos[i];
                if (originalInfo is null && x360Info is null) continue;
                metadataFound[i] = true;

                // Prefer Original Xbox values, then fill any gaps from x360db. x360db's
                // user_rating is an average score, not a rating count.
                double? liveRating = ParseLiveRating(x360Info?.UserRating);
                if (liveRating is not null) ratedCount++;

                var metadata = new ContentDbMetadata(
                    MetadataFallbackPolicy.FirstAvailable(originalInfo?.TitleName, x360Info?.TitleFull),
                    MetadataFallbackPolicy.FirstAvailable(originalInfo?.Description, x360Info?.DescriptionFull),
                    MetadataFallbackPolicy.FirstAvailable(originalInfo?.Publisher, x360Info?.Publisher),
                    MetadataFallbackPolicy.FirstAvailable(originalInfo?.Developer, x360Info?.Developer),
                    NormalizeReleaseDate(MetadataFallbackPolicy.FirstAvailable(originalInfo?.ReleaseDate, x360Info?.ReleaseDate)),
                    liveRating,
                    LiveRaters: null);

                items.Add(new ContentDbBatchItem(titleIds[i], metadata));

                if (originalInfo is not null)
                {
                    originalCount++;
                    sources[titleIds[i]] = x360Info is null ? "Original Xbox" : "Original Xbox + x360db";
                    if (x360Info is not null) x360SupplementCount++;
                }
                else
                {
                    x360Count++;
                    sources[titleIds[i]] = "Xbox 360";
                }
            }

            int originalLookupErrors = originalLookupFailed.Count(failed => failed);
            int x360LookupErrors = x360LookupFailed.Count(failed => failed);
            int lookupErrorGames = MetadataLookupDiagnostics.CountGamesWithErrors(originalLookupFailed, x360LookupFailed);
            int unresolvedErrorGames = MetadataLookupDiagnostics.CountUnresolvedGamesWithErrors(
                metadataFound, originalLookupFailed, x360LookupFailed);
            int notFound = MetadataLookupDiagnostics.CountNotFoundGames(
                metadataFound, originalLookupFailed, x360LookupFailed);
            if (items.Count == 0)
            {
                _toolsStatusLabel.Text = lookupErrorGames > 0
                    ? $"No metadata was returned for {titleIds.Count} games. {unresolvedErrorGames} game(s) had lookup errors, so absence from the databases could not be confirmed."
                    : $"Neither metadata source found these {titleIds.Count} games. If you're online, try again later.";
                return;
            }

            // Let users choose which metadata fields the batch operation is allowed to update.
            // All fields default to selected to preserve the previous one-click workflow.
            using var fieldDialog = new Form
            {
                Text = "Choose metadata fields",
                Width = 390,
                Height = 390,
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
            };
            var fieldLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(12),
            };
            fieldLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            fieldLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            fieldLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            fieldLayout.Controls.Add(new Label
            {
                Text = "Select the fields batch metadata is allowed to update. Unchecked fields will be left unchanged.",
                AutoSize = true,
                MaximumSize = new Size(340, 0),
                Margin = new Padding(0, 0, 0, 10),
            }, 0, 0);
            var fieldChecks = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
            };
            CheckBox AddField(string caption)
            {
                var check = new CheckBox { Text = caption, Checked = true, AutoSize = true, Margin = new Padding(3, 5, 3, 5) };
                fieldChecks.Controls.Add(check);
                return check;
            }
            var titleNameCheck = AddField("Title name");
            var descriptionCheck = AddField("Description");
            var publisherCheck = AddField("Publisher");
            var developerCheck = AddField("Developer");
            var releaseDateCheck = AddField("Release date");
            var liveRatingCheck = AddField("Live rating");
            var liveRatersCheck = AddField("Live raters");
            fieldLayout.Controls.Add(fieldChecks, 0, 1);
            var fieldButtons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0, 10, 0, 0),
            };
            var fieldCancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90 };
            var fieldContinue = new Button { Text = "Continue", DialogResult = DialogResult.OK, Width = 90 };
            fieldButtons.Controls.Add(fieldCancel);
            fieldButtons.Controls.Add(fieldContinue);
            fieldLayout.Controls.Add(fieldButtons, 0, 2);
            fieldDialog.Controls.Add(fieldLayout);
            fieldDialog.CancelButton = fieldCancel;
            fieldDialog.AcceptButton = fieldContinue;
            if (_darkMode)
            {
                fieldDialog.BackColor = Color.FromArgb(16, 16, 18);
                ApplyThemeToControls(fieldDialog.Controls, Color.FromArgb(16, 16, 18), Color.Gainsboro,
                    Color.FromArgb(26, 26, 30), Color.FromArgb(10, 10, 11), Color.FromArgb(55, 55, 92), Color.White, true);
            }
            if (fieldDialog.ShowDialog(this) != DialogResult.OK)
            {
                _toolsStatusLabel.Text = "Batch metadata update cancelled. Nothing was changed.";
                return;
            }
            if (!titleNameCheck.Checked && !descriptionCheck.Checked && !publisherCheck.Checked &&
                !developerCheck.Checked && !releaseDateCheck.Checked && !liveRatingCheck.Checked && !liveRatersCheck.Checked)
            {
                MessageBox.Show(this, "Select at least one metadata field to continue.", "No fields selected",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                _toolsStatusLabel.Text = "Batch metadata update cancelled. Nothing was changed.";
                return;
            }

            items = items.Select(item => item with
            {
                Metadata = new ContentDbMetadata(
                    titleNameCheck.Checked ? item.Metadata.TitleName : null,
                    descriptionCheck.Checked ? item.Metadata.Description : null,
                    publisherCheck.Checked ? item.Metadata.Publisher : null,
                    developerCheck.Checked ? item.Metadata.Developer : null,
                    releaseDateCheck.Checked ? item.Metadata.ReleaseDate : null,
                    liveRatingCheck.Checked ? item.Metadata.LiveRating : null,
                    liveRatersCheck.Checked ? item.Metadata.LiveRaters : null)
            }).ToList();

            _toolsStatusLabel.Text = "Comparing selected metadata fields with content.db...";
            List<ContentDbBatchChange> changes = await Task.Run(() => ContentDbUpdater.PreviewBatch(dbPath, items));

            if (changes.Count == 0)
            {
                _toolsStatusLabel.Text = $"No changes to make. Original Xbox: {originalCount}, Xbox 360: {x360Count}.";
                return;
            }

            int fieldCount = changes.Sum(c => c.Changes.Count);
            var report = new System.Text.StringBuilder();
            report.AppendLine($"Original Xbox database matched {originalCount} game(s).");
            report.AppendLine($"x360db matched {x360Count} additional Xbox 360 game(s) and supplemented {x360SupplementCount} Original Xbox match(es).");
            report.AppendLine($"x360db supplied an average LiveRating for {ratedCount} game(s).");
            report.AppendLine("LiveRaters is left unchanged because the current x360db data provides no rating-count field.");
            report.AppendLine($"{notFound} of {titleIds.Count} game(s) were not found by either source and will be left alone.");
            if (originalLookupErrors > 0)
                report.AppendLine($"Original Xbox lookup errors: {originalLookupErrors}.");
            if (x360LookupErrors > 0)
                report.AppendLine($"x360db lookup errors: {x360LookupErrors}. These may be temporary network or provider errors, not missing games.");
            if (lookupErrorGames > 0)
                report.AppendLine($"{lookupErrorGames} unique game(s) had at least one provider lookup error. {unresolvedErrorGames} had no metadata from either source.");
            report.AppendLine($"{changes.Count} game(s) would change, {fieldCount} field(s) in total.");
            report.AppendLine("A backup copy of content.db is saved next to it before anything is written.");
            report.AppendLine();
            foreach (var game in changes.OrderBy(c => c.CurrentTitleName ?? c.HexTitleId, StringComparer.OrdinalIgnoreCase))
            {
                report.AppendLine($"{game.CurrentTitleName ?? "(no name)"} ({game.HexTitleId}) [{sources.GetValueOrDefault(game.HexTitleId, "Unknown source")}]");
                foreach (var change in game.Changes)
                    report.AppendLine($"  {FormatChangeLabel(change)}: {TruncateForPreview(change.OldValue, 60)}  ->  {TruncateForPreview(change.NewValue, 60)}");
                report.AppendLine();
            }

            if (!ConfirmReportDialog("Apply metadata to all games", report.ToString(), $"Apply to {changes.Count} game(s)"))
            {
                _toolsStatusLabel.Text = "Batch metadata update cancelled. Nothing was changed.";
                return;
            }

            var changedIds = new HashSet<string>(changes.Select(c => c.HexTitleId), StringComparer.OrdinalIgnoreCase);
            var changedItems = items.Where(i => changedIds.Contains(i.HexTitleId)).ToList();

            _toolsStatusLabel.Text = "Saving a backup of content.db...";
            string backupPath = await Task.Run(() => ContentDbUpdater.BackupDatabase(dbPath));

            _toolsStatusLabel.Text = "Writing changes...";
            int rows = await Task.Run(() => ContentDbUpdater.ApplyBatch(dbPath, changedItems));

            _toolsStatusLabel.Text = $"Updated {changes.Count} game(s) ({rows} row(s)) in content.db.";
            MessageBox.Show(this,
                $"Updated {changes.Count} game(s) in content.db.\n\nA backup of the old database was saved as:\n{Path.GetFileName(backupPath)}\n(in the same folder as content.db). Delete it whenever you're happy with the result.",
                "Metadata applied", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            _toolsStatusLabel.Text = $"Batch metadata update failed: {ex.Message}";
        }
        finally
        {
            _batchMetadataButton.Enabled = true;
        }
    }

    /// <summary>Scrollable read-only report with an Apply/Cancel pair underneath. Returns true
    /// only if the user clicks Apply. Cancel is the default, so Enter/Esc never apply.</summary>
    private bool ConfirmReportDialog(string title, string text, string confirmText)
    {
        using var dialog = new Form
        {
            Text = title,
            Width = 700,
            Height = 560,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
        };
        var textBox = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            Text = text.Replace("\n", "\r\n"),
            Font = new Font("Consolas", 9),
        };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 46,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8, 7, 8, 7),
        };
        var cancelButton = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90, Height = 30 };
        var applyButton = new Button { Text = confirmText, DialogResult = DialogResult.Yes, AutoSize = true, MinimumSize = new Size(90, 30) };
        buttons.Controls.Add(cancelButton); // right-to-left: the first one added sits at the far right
        buttons.Controls.Add(applyButton);

        dialog.Controls.Add(textBox);
        dialog.Controls.Add(buttons);
        dialog.CancelButton = cancelButton;
        dialog.AcceptButton = cancelButton;
        dialog.ActiveControl = cancelButton;

        if (_darkMode)
        {
            Color back = Color.FromArgb(16, 16, 18);
            dialog.BackColor = back;
            ApplyThemeToControls(dialog.Controls, back, Color.Gainsboro, Color.FromArgb(26, 26, 30),
                Color.FromArgb(10, 10, 11), Color.FromArgb(55, 55, 92), Color.White, true);
        }

        return dialog.ShowDialog(this) == DialogResult.Yes;
    }

    /// <summary>content.db stores ReleaseDate as YYYY-MM-DD; x360db's format isn't independently
    /// verified, so this parses generously but only returns a value in the exact format
    /// content.db expects - anything that doesn't parse cleanly is dropped rather than risking
    /// a malformed date written into a real library database.</summary>
    /// <summary>
    /// Uses MobCat's Original Xbox Title ID database to resolve the exact game name, then
    /// enriches it from the XBMC4Gamers worldwide synopsis workbook. The existing content.db
    /// preview/backup-safe writer is reused, and only non-empty fields are proposed.
    /// </summary>
    private async Task ApplyOriginalXboxMetadataToContentDbAsync()
    {
        string titleId = _titleIdBox.Text.Trim();
        if (titleId.Length != 8 || !titleId.All(Uri.IsHexDigit))
        {
            MessageBox.Show(this, "Enter an 8-character hexadecimal Original Xbox Title ID first.",
                "Missing Title ID", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string? dbPath = LocateContentDb();
        if (dbPath is null) return;

        _x360DbStatusLabel.Text = "Fetching Original Xbox metadata (first run downloads the source databases)...";
        OriginalXboxGameInfo? info;
        try
        {
            info = await _originalXbox.GetGameInfoAsync(titleId);
        }
        catch (Exception ex)
        {
            _x360DbStatusLabel.Text = $"Original Xbox metadata lookup failed: {ex.Message}";
            return;
        }

        if (info is null)
        {
            _x360DbStatusLabel.Text = $"MobCat's Original Xbox database has no entry for Title ID {titleId}.";
            return;
        }

        string? normalizedDate = NormalizeReleaseDate(info.ReleaseDate);
        List<ContentDbFieldChange> changes;
        try
        {
            changes = ContentDbUpdater.PreviewChanges(dbPath, titleId,
                info.TitleName, info.Description, info.Publisher, info.Developer, normalizedDate);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Failed to read content.db: {ex.Message}", "Error",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (changes.Count == 0)
        {
            _x360DbStatusLabel.Text = $"No changes for {info.TitleName ?? titleId}. The game may already be populated, " +
                "or the synopsis workbook may not have a matching entry.";
            return;
        }

        var preview = new System.Text.StringBuilder();
        preview.AppendLine($"Original Xbox metadata for {info.TitleName ?? titleId}");
        preview.AppendLine($"Title ID: {titleId}");
        preview.AppendLine();
        foreach (var change in changes)
        {
            preview.AppendLine($"{FormatChangeLabel(change)}:");
            preview.AppendLine($"  From: {TruncateForPreview(change.OldValue)}");
            preview.AppendLine($"  To:   {TruncateForPreview(change.NewValue)}");
            preview.AppendLine();
        }
        preview.AppendLine("Apply these changes to content.db?");

        if (MessageBox.Show(this, preview.ToString(), "Confirm Original Xbox metadata update",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            _x360DbStatusLabel.Text = "Original Xbox metadata update cancelled.";
            return;
        }

        try
        {
            // Use SQLite's backup API so the copy remains consistent if the database is
            // using a journal/WAL file, and so repeated backups never overwrite each other.
            string backupPath = ContentDbUpdater.BackupDatabase(dbPath);

            int updated = ContentDbUpdater.ApplyChanges(dbPath, titleId,
                info.TitleName, info.Description, info.Publisher, info.Developer, normalizedDate);
            _x360DbStatusLabel.Text = $"Updated {updated} content.db row(s). Backup: {Path.GetFileName(backupPath)}";
        }
        catch (Exception ex)
        {
            _x360DbStatusLabel.Text = $"Failed to update content.db: {ex.Message}";
        }
    }

    private static double? ParseLiveRating(string? raw)
    {
        if (!double.TryParse(raw, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double rating) ||
            !double.IsFinite(rating) || rating < 0 || rating > 5)
            return null;
        return rating;    }

    private static string? NormalizeReleaseDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        // Excel stores dates as OLE Automation serial numbers in worksheet XML.
        if (double.TryParse(raw, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double serial) &&
            serial >= 1 && serial <= 100000)
        {
            try { return DateTime.FromOADate(serial).ToString("yyyy-MM-dd"); }
            catch (ArgumentException) { return null; }
        }

        return DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var date)
            ? date.ToString("yyyy-MM-dd")
            : null;
    }

    private static string FormatChangeLabel(ContentDbFieldChange change)
    {
        if (change.Table is null) return change.Field;
        string rowSuffix = change.RowId is long rowId ? $", rowid {rowId}" : "";
        return $"{change.Field} ({change.Table}{rowSuffix})";
    }

    private static string TruncateForPreview(string? s, int max = 150)
    {
        if (string.IsNullOrEmpty(s)) return "(empty)";
        s = s.Replace("\r\n", " ").Replace("\n", " ");
        return s.Length > max ? s[..max] + "..." : s;
    }

    // ---------------- Database (content.db) editor tab ----------------

    private TabPage BuildDatabaseTab()
    {
        var page = new TabPage("Database");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var topRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };

        var loadButton = new Button { Text = "Load content.db", AutoSize = true };
        loadButton.Click += (_, _) => LoadContentDatabase();
        topRow.Controls.Add(loadButton);

        topRow.Controls.Add(new Label { Text = "  Table:", AutoSize = true, Margin = new Padding(8, 6, 4, 0) });
        _dbTableSelector.DropDownStyle = ComboBoxStyle.DropDownList;
        _dbTableSelector.Width = 220;
        _dbTableSelector.SelectedIndexChanged += (_, _) => LoadSelectedTable();
        topRow.Controls.Add(_dbTableSelector);

        layout.Controls.Add(topRow, 0, 0);

        var noteLabel = new Label
        {
            AutoSize = true,
            Text = "Edits apply to cells directly in the grid. Nothing is written to content.db until you click Save Changes.",
            Margin = new Padding(0, 0, 0, 4),
        };
        layout.Controls.Add(noteLabel, 0, 1);

        _dbGrid.Dock = DockStyle.Fill;
        _dbGrid.AllowUserToAddRows = false;
        _dbGrid.AllowUserToDeleteRows = false;
        _dbGrid.RowHeadersVisible = false;
        // AutoSizeColumnsMode other than None locks columns to auto-fit continuously, which
        // disables manual resizing entirely - None + a one-time AutoResizeColumns() call after
        // loading data (see LoadSelectedTable) gives a sensible starting width per column while
        // still letting you drag column edges afterward, same as a real SQLite browser.
        _dbGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        _dbGrid.AllowUserToResizeColumns = true;
        // Lets you drag a column header (e.g. Title/Name) to the front so it's easier to tell
        // which row is which game while editing other columns further along.
        _dbGrid.AllowUserToOrderColumns = true;

        // Cell-range selection (click + drag, or click then Shift+click/Shift+arrows to extend)
        // plus copy/paste, similar to a real SQLite browser or spreadsheet.
        _dbGrid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _dbGrid.MultiSelect = true;
        _dbGrid.ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText;

        var dbContextMenu = new ContextMenuStrip();
        dbContextMenu.Items.Add(new ToolStripMenuItem("Copy", null, (_, _) => CopyDbSelectionToClipboard()) { ShortcutKeyDisplayString = "Ctrl+C" });
        dbContextMenu.Items.Add(new ToolStripMenuItem("Paste", null, (_, _) => PasteClipboardIntoDbGrid()) { ShortcutKeyDisplayString = "Ctrl+V" });
        _dbGrid.ContextMenuStrip = dbContextMenu;

        // Right-clicking a cell that isn't already part of the current selection selects just
        // that cell first, same as most spreadsheet/database tools - otherwise the context menu
        // would act on whatever was selected before, which is confusing.
        _dbGrid.CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var cell = _dbGrid.Rows[e.RowIndex].Cells[e.ColumnIndex];
            if (!cell.Selected)
            {
                _dbGrid.ClearSelection();
                cell.Selected = true;
                _dbGrid.CurrentCell = cell;
            }
        };

        _dbGrid.KeyDown += (_, e) =>
        {
            if (!e.Control) return;
            if (e.KeyCode == Keys.C) CopyDbSelectionToClipboard();
            else if (e.KeyCode == Keys.V) PasteClipboardIntoDbGrid();
        };

        layout.Controls.Add(_dbGrid, 0, 2);

        var bottomRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var saveButton = new Button { Text = "Save Changes", AutoSize = true };
        saveButton.Click += (_, _) => SaveDatabaseChanges();
        bottomRow.Controls.Add(saveButton);

        _dbStatusLabel.AutoSize = true;
        _dbStatusLabel.Margin = new Padding(12, 8, 0, 0);
        _dbStatusLabel.Text = "content.db lives at GameData's sibling folder: {AuroraRoot}\\Data\\Databases\\content.db.";
        bottomRow.Controls.Add(_dbStatusLabel);

        layout.Controls.Add(bottomRow, 0, 3);

        page.Controls.Add(layout);
        return page;
    }

    /// <summary>Finds content.db relative to the GameData folder (Databases is always a sibling
    /// of GameData under the Aurora root), or prompts to browse for it if that fails.</summary>
    private string? LocateContentDb()
    {
        string gameData = _gameDataPathBox.Text.Trim();
        if (string.IsNullOrEmpty(gameData))
        {
            MessageBox.Show(this, "Set a GameData folder first (content.db is found relative to it).",
                "Can't locate database", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }

        try
        {
            FileAttributes gameDataAttributes = File.GetAttributes(gameData);
            if ((gameDataAttributes & FileAttributes.Directory) == 0)
            {
                MessageBox.Show(this, "The selected GameData path is a file, not a folder.",
                    "Can't locate database", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "access the GameData folder", gameData),
                "Can't locate database", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }

        // GameData is at {AuroraRoot}\\Data\\GameData, so Databases is a sibling of GameData.
        string? dataDir = Path.GetDirectoryName(gameData.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string? dbPath = dataDir is null ? null : Path.Combine(dataDir, "Databases", "content.db");

        bool databaseExists = false;
        if (dbPath is not null)
        {
            try
            {
                FileAttributes databaseAttributes = File.GetAttributes(dbPath);
                if ((databaseAttributes & FileAttributes.Directory) != 0)
                {
                    MessageBox.Show(this, FileOperationError.Format(
                            new InvalidDataException("The expected content.db path points to a folder, not a database file."),
                            "access content.db", dbPath),
                        "Can't locate database", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return null;
                }
                databaseExists = true;
            }
            catch (FileNotFoundException)
            {
                // The database is not in Aurora's usual location. Offer the file picker below.
            }
            catch (DirectoryNotFoundException)
            {
                // The Databases folder may not exist. Confirm GameData is still reachable before prompting.
                try
                {
                    _ = File.GetAttributes(gameData);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, FileOperationError.Format(ex, "access the GameData folder", gameData),
                        "Can't locate database", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return null;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, FileOperationError.Format(ex, "access content.db", dbPath),
                    "Can't locate database", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return null;
            }
        }

        if (!databaseExists)
        {
            using var dialog = new OpenFileDialog { Filter = "SQLite database (*.db)|*.db|All files (*.*)|*.*", Title = "Locate content.db" };
            if (dialog.ShowDialog() != DialogResult.OK) return null;
            dbPath = dialog.FileName;
        }
        return dbPath;
    }

    private void LoadContentDatabase()
    {
        string? dbPath = LocateContentDb();
        if (dbPath is null) return;

        try
        {
            _dbEditor?.Dispose();
            _dbEditor = new SqliteTableEditor(dbPath);

            _dbTableSelector.Items.Clear();
            foreach (var name in _dbEditor.GetTableNames())
                _dbTableSelector.Items.Add(name);

            _dbStatusLabel.Text = $"Loaded {dbPath}";
            if (_dbTableSelector.Items.Count > 0)
                _dbTableSelector.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "open the database", dbPath), "Database open failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void LoadSelectedTable()
    {
        if (_dbEditor is null || _dbTableSelector.SelectedItem is not string tableName) return;

        try
        {
            _dbCurrentTable = _dbEditor.LoadTable(tableName);
            _dbGrid.DataSource = _dbCurrentTable;
            if (_dbGrid.Columns["rowid"] is { } rowIdColumn)
            {
                rowIdColumn.Visible = false;
                rowIdColumn.ReadOnly = true; // belt-and-braces - paste also skips hidden columns
            }
            // One-time fit-to-content so columns start at a sensible width, without locking
            // them there - AutoSizeColumnsMode stays None so you can still drag-resize after.
            _dbGrid.AutoResizeColumns(DataGridViewAutoSizeColumnsMode.DisplayedCells);
            _dbStatusLabel.Text = $"Loaded {_dbCurrentTable.Rows.Count} row(s) from '{tableName}'.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "load the database table"), "Table load failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>Copies the current cell selection to the clipboard as tab-separated text -
    /// pastes cleanly into Excel/Notepad, and is what PasteClipboardIntoDbGrid expects back.</summary>
    private void CopyDbSelectionToClipboard()
    {
        if (_dbGrid.GetCellCount(DataGridViewElementStates.Selected) == 0) return;
        var data = _dbGrid.GetClipboardContent();
        if (data != null) Clipboard.SetDataObject(data);
    }

    /// <summary>
    /// Pastes tab-separated clipboard text into the grid starting at the current cell, one row
    /// of clipboard text per grid row and one tab-separated value per column - matches how
    /// pasting a copied range from Excel or another instance of this grid behaves. Hidden
    /// (rowid) and read-only columns are skipped; anything that runs past the last real row or
    /// column is silently dropped rather than erroring.
    /// </summary>
    private void PasteClipboardIntoDbGrid()
    {
        if (_dbGrid.CurrentCell is null || !Clipboard.ContainsText()) return;

        string[] rows = Clipboard.GetText().Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        int startRow = _dbGrid.CurrentCell.RowIndex;
        int startCol = _dbGrid.CurrentCell.ColumnIndex;

        for (int r = 0; r < rows.Length; r++)
        {
            int targetRow = startRow + r;
            if (targetRow >= _dbGrid.Rows.Count) break;

            string[] cells = rows[r].Split('\t');
            for (int c = 0; c < cells.Length; c++)
            {
                int targetCol = startCol + c;
                if (targetCol >= _dbGrid.Columns.Count) break;

                var column = _dbGrid.Columns[targetCol];
                if (!column.Visible || column.ReadOnly) continue;

                _dbGrid.Rows[targetRow].Cells[targetCol].Value = cells[c];
            }
        }
    }

    private void SaveDatabaseChanges()
    {
        if (_dbEditor is null || _dbCurrentTable is null)
        {
            MessageBox.Show(this, "Load a table first.", "Nothing to save", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            int updated = _dbEditor.SaveChanges(_dbCurrentTable);
            _dbStatusLabel.Text = updated == 0 ? "No changes to save." : $"Saved {updated} changed row(s). Backup: {Path.GetFileName(_dbEditor.LastBackupPath ?? "content.db backup")}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "save database changes"), "Database save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _xboxUnity.Dispose();
            _x360Db.Dispose();
            _originalXbox.Dispose();
            _tooltips.Dispose();
            _igdb?.Dispose();
            _dbEditor?.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>SetWindowTheme(hwnd, "", "") turns off Windows visual-style theming for a
    /// specific control without affecting anything else - used on the TabControl so its
    /// BackColor actually governs the header strip instead of being silently overridden by the
    /// current OS theme.</summary>
    private static class NativeMethods
    {
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        internal static extern int SetWindowTheme(IntPtr hWnd, string? pszSubAppName, string? pszSubIdList);
    }
}