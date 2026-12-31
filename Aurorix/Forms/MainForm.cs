using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Aurorix.AssetFormat;

namespace Aurorix.Forms;

public sealed partial class MainForm : Form
{
    // Shared across all tabs
    private readonly TextBox _gameDataPathBox = new() { Name = "GameDataPath" };
    private readonly TextBox _titleIdBox = new() { Name = "TitleId" };
    private readonly GameSelectorComboBox _gameSelector = new();
    private readonly Button _scanGamesButton = new();
    private readonly Label _gameScanStatusLabel = new();
    private readonly Button _detectGameDataButton = new();
    private readonly Button _checkMissingArtworkButton = new();
    private readonly Button _batchDownloadButton = new();
    private readonly Button _batchDownloadScreenshotsButton = new();
    private readonly Label _toolsStatusLabel = new();
    private readonly Label _metadataStatusLabel = new();
    private readonly Button _batchMetadataButton = new();

    // Settings toggles (Settings menu) - persisted via AppSettings, loaded from Program.cs
    private readonly AppSettings _settings;
    private readonly GameTitleDatabase _gameTitleDatabase;
    private bool _darkMode;
    private bool _autoResizeCoverArt;
    private bool _useCompression;
    private bool _settingsSaveWarningShown;

    private const string DamagedFileNote =
        "This asset file is damaged. Aurorix can display surviving artwork. Replacing an image will ask before rebuilding the file, preserve readable artwork, and create a .bak backup. Unreadable artwork cannot be recovered.";

    // Top-level menu / tab tracking
    private readonly ThemedTabControl _tabs = new();
    private readonly ImageList _buttonImages = new() { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit, TransparentColor = Color.Transparent };
    private readonly ImageList _compactButtonImages = new() { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit, TransparentColor = Color.Transparent };
    private readonly ImageList _tabSizingImages = new() { ImageSize = new Size(20, 20), ColorDepth = ColorDepth.Depth32Bit, TransparentColor = Color.Transparent };
    private Bitmap? _tabSizingImage;
    private readonly List<Bitmap> _imageListBitmaps = new();
    private readonly List<Bitmap> _toolbarBitmaps = new();
    private readonly Dictionary<Button, (AurorixIcon Icon, ImageList Images, int Index, int Size)> _buttonIconControls = new();
    private readonly HashSet<Button> _activeButtonIcons = new();
    private readonly HashSet<ToolStripItem> _hoveredToolbarItems = new();
    private readonly Dictionary<ToolStripItem, AurorixIcon> _toolbarIconKinds = new();
    private readonly HashSet<Button> _buttonsWithFocusHandlers = new();
    private readonly HashSet<Button> _buttonsWithFocus = new();
    private ToolStrip? _mainToolbar;
    private ToolStripButton? _themeToggleButton;
    private ToolStripMenuItem? _darkModeMenuItem;
    private Bitmap? _themeToggleBitmap;


    public MainForm(
        AppSettings settings,
        XboxUnityClient? xboxUnityClient = null,
        X360DbClient? x360DbClient = null,
        OriginalXboxMetadataClient? originalXboxMetadataClient = null,
        OriginalXboxArtworkClient? originalXboxArtworkClient = null,
        string? settingsLoadWarning = null)
    {
        _settings = settings;
        if (!string.IsNullOrWhiteSpace(settingsLoadWarning))
        {
            Shown += (_, _) => MessageBox.Show(
                this,
                settingsLoadWarning,
                "Settings could not be loaded",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }

        string? uiTestGameListDirectory = AppSettings.IsUiTestMode
            ? Environment.GetEnvironmentVariable("AURORIX_UI_TEST_GAME_LIST_DIRECTORY")
            : null;

        _gameTitleDatabase = new GameTitleDatabase(
            string.IsNullOrWhiteSpace(uiTestGameListDirectory) ? null : uiTestGameListDirectory);
        _titleIdBox.TextChanged += (_, _) => CancelArtworkDownloadForTitleChange();

        Uri? uiTestXboxUnityBase = GetUiTestLoopbackUri("AURORIX_UI_TEST_XBOXUNITY_BASE_URL");
        Uri? uiTestXboxUnityArchive = GetUiTestLoopbackUri("AURORIX_UI_TEST_ARCHIVE_BASE_URL");
        Uri? uiTestX360DbBase = GetUiTestLoopbackUri("AURORIX_UI_TEST_X360DB_BASE_URL");

        _xboxUnity = xboxUnityClient ?? (uiTestXboxUnityBase is not null && uiTestXboxUnityArchive is not null
            ? new XboxUnityClient(baseUri: uiTestXboxUnityBase, archiveBaseUri: uiTestXboxUnityArchive)
            : new XboxUnityClient());
        _x360Db = x360DbClient ?? (uiTestX360DbBase is not null
            ? new X360DbClient(primaryBaseUri: uiTestX360DbBase, fallbackBaseUri: uiTestX360DbBase)
            : new X360DbClient());
        _originalXbox = originalXboxMetadataClient ?? new OriginalXboxMetadataClient();
        _originalXboxArtwork = originalXboxArtworkClient ?? new OriginalXboxArtworkClient();
        var onlineArtworkProviders = new OnlineArtworkProviderGateway(
            _x360Db,
            _originalXbox,
            _originalXboxArtwork,
            _xboxUnity);
        _artworkGameResolver = new ArtworkGameResolver(onlineArtworkProviders);
        _artworkSlotDownloader = new ArtworkSlotDownloader(onlineArtworkProviders);
        _screenshotProviderService = new ScreenshotProviderService(onlineArtworkProviders);
        _darkMode = settings.DarkMode;
        _autoResizeCoverArt = settings.AutoResizeCoverArt;
        _useCompression = settings.UseCompression;

        Text = "Aurorix";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        Width = 920;
        Height = 700;
        MinimumSize = new Size(820, 580);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9F);

        BuildLayout();
        ApplyDesktopMetrics(Controls);
        ApplyTheme(); // reflect a loaded Dark Mode setting immediately, not just on toggle

        // Refresh the local title lists in the background. GameData scanning uses the
        // existing cache immediately, so the UI remains useful when the PC is offline.
        if (!AppSettings.IsUiTestMode)
            Shown += async (_, _) => await UpdateOfflineGameListsAsync(silent: true);
    }

    private static Uri? GetUiTestLoopbackUri(string variableName)
    {
        if (!AppSettings.IsUiTestMode)
            return null;

        string? value = Environment.GetEnvironmentVariable(variableName);
        return Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) && uri.IsLoopback
            ? uri
            : null;
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _mainToolbar = BuildMainToolbar();
        root.Controls.Add(_mainToolbar, 0, 0);
        root.Controls.Add(BuildSharedHeader(), 0, 1);

        _tabs.Dock = DockStyle.Fill;
        // Let each item size to its label and icon instead of forcing every tab to 128 px.
        // The transparent image reserves the same icon column used by the custom renderer.
        _tabSizingImage = new Bitmap(20, 20);
        using (Graphics graphics = Graphics.FromImage(_tabSizingImage))
            graphics.Clear(Color.Transparent);
        _tabSizingImages.Images.Add(_tabSizingImage);
        _tabs.ImageList = _tabSizingImages;
        _tabs.SizeMode = TabSizeMode.Normal;
        _tabs.Padding = new Point(12, 8);
        _tabs.Multiline = false;
        // Owner-drawing only paints the individual tab rectangles - the leftover strip to the
        // right of the last tab (and the header bar's own native chrome) is still rendered by
        // Windows visual styles and ignores BackColor entirely. Turning theming off for just
        // this control is what actually lets BackColor govern that leftover area.
        _tabs.HandleCreated += (_, _) => NativeMethods.SetWindowTheme(_tabs.Handle, "", "");
        AddTab(BuildBoxartTab(), AurorixIcon.CoverArt);
        AddTab(BuildBackgroundTab(), AurorixIcon.Preview);
        AddTab(BuildIconBannerTab(), AurorixIcon.GameLibrary);
        AddTab(BuildScreenshotsTab(), AurorixIcon.Screenshot);
        AddTab(BuildOnlineAssetsTab(), AurorixIcon.Download);
        AddTab(BuildAdvancedTab(), AurorixIcon.Database);
        _tabs.Selecting += (_, e) =>
        {
            if (!ConfirmDatabaseTableTransition())
                e.Cancel = true;
        };
        _tabs.SelectedIndexChanged += (_, _) =>
        {
            RefreshTabIcons();
            RefreshSelectedGameTab();
        };
        FormClosing += (_, e) =>
        {
            if (!ConfirmDatabaseTableTransition())
            {
                e.Cancel = true;
                return;
            }

            _artworkDownloadCts?.Cancel();
            _coverSearchCts?.Cancel();
        };
        RefreshIconImages();
        root.Controls.Add(_tabs, 0, 2);

        // Dock=Fill content is added first, then the Dock=Top menu strip - this order is what
        // makes the menu strip actually sit above the content instead of being squeezed out.
        Controls.Add(root);

        var menuStrip = BuildMenuStrip();
        Controls.Add(menuStrip);
        MainMenuStrip = menuStrip;
    }

    private ToolStrip BuildMainToolbar()
    {
        var toolbar = new ToolStrip
        {
            Name = "MainToolbar",
            Dock = DockStyle.Top,
            Margin = Padding.Empty,
            GripStyle = ToolStripGripStyle.Hidden,
            LayoutStyle = ToolStripLayoutStyle.HorizontalStackWithOverflow,
            ImageScalingSize = new Size(20, 20),
            AutoSize = true,
            Padding = new Padding(4, 1, 4, 1),
            ShowItemToolTips = true,
            CanOverflow = true,
        };

        void AddButton(
            string name,
            string tooltip,
            AurorixIcon icon,
            EventHandler action,
            ToolStripItemAlignment alignment = ToolStripItemAlignment.Left,
            string? actionUrl = null)
        {
            Bitmap image = AurorixIcons.CreateBitmap(icon, 20, GetIconForeground());
            _toolbarBitmaps.Add(image);
            var item = new ToolStripButton
            {
                Name = name,
                AccessibleName = tooltip,
                AccessibleDescription = actionUrl ?? tooltip,
                ToolTipText = tooltip,
                Alignment = alignment,
                DisplayStyle = ToolStripItemDisplayStyle.Image,
                Image = image,
                ImageScaling = ToolStripItemImageScaling.None,
                AutoSize = false,
                Size = new Size(34, 32),
                Margin = new Padding(2, 1, 2, 1),
                Padding = new Padding(5, 4, 5, 4),
            };
            item.Click += action;
            item.MouseEnter += (_, _) =>
            {
                _hoveredToolbarItems.Add(item);
                RefreshToolbarIcon(item, selected: true);
            };
            item.MouseLeave += (_, _) =>
            {
                _hoveredToolbarItems.Remove(item);
                RefreshToolbarIcon(item, selected: false);
            };
            item.MouseDown += (_, _) => RefreshToolbarIcon(item, selected: true);
            item.MouseUp += (_, _) => RefreshToolbarIcon(item, _hoveredToolbarItems.Contains(item));
            _toolbarIconKinds[item] = icon;
            toolbar.Items.Add(item);
        }

        AddButton("ToolbarBrowseGameData", "Browse for GameData folder", AurorixIcon.Folder, (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "Select the Aurora GameData folder" };
            if (dialog.ShowDialog() == DialogResult.OK)
                _gameDataPathBox.Text = dialog.SelectedPath;
        });
        AddButton("ToolbarScanGames", "Scan GameData for games", AurorixIcon.Search, async (_, _) => await ScanGamesAsync());
        AddButton("ToolbarCheckArtwork", "Check missing artwork", AurorixIcon.Warning, async (_, _) => await CheckMissingArtworkAsync());
        AddButton("ToolbarBatchDownload", "Batch download all artwork", AurorixIcon.Download, async (_, _) => await BatchDownloadAllArtworkAsync());
        toolbar.Items.Add(new ToolStripSeparator());
        AddButton("ToolbarLoadCover", "Load cover asset", AurorixIcon.CoverArt, (_, _) => LoadCoverAsset());
        AddButton("ToolbarLoadBackground", "Load background asset", AurorixIcon.Preview, (_, _) => LoadBackgroundAsset());
        AddButton("ToolbarLoadIconBanner", "Load icon and banner assets", AurorixIcon.IconBanner, (_, _) => LoadIconBannerAsset());
        AddButton("ToolbarLoadScreenshots", "Load screenshot assets", AurorixIcon.Screenshot, (_, _) => LoadScreenshotsAsset());

        toolbar.Items.Add(new ToolStripSeparator { Name = "ToolbarCommunitySeparator", Alignment = ToolStripItemAlignment.Right });
        AddButton("ToolbarGitHub", "Open Aurorix GitHub repository", AurorixIcon.GitHub,
            (_, _) => OpenExternalUrl("https://github.com/mamamiagit/Aurorix"),
            ToolStripItemAlignment.Right, "https://github.com/mamamiagit/Aurorix");
        AddButton("ToolbarCredits", "Open Aurorix credits", AurorixIcon.Information,
            (_, _) => ShowCreditsDialog(), ToolStripItemAlignment.Right);
        AddButton("ToolbarFeedback", "Send feedback or report an issue", AurorixIcon.Feedback,
            (_, _) => OpenExternalUrl("https://github.com/mamamiagit/Aurorix/issues/new/choose"),
            ToolStripItemAlignment.Right, "https://github.com/mamamiagit/Aurorix/issues/new/choose");

        _themeToggleButton = new ToolStripButton
        {
            Name = "ToolbarThemeToggle",
            Alignment = ToolStripItemAlignment.Right,
            DisplayStyle = ToolStripItemDisplayStyle.Image,
            ImageScaling = ToolStripItemImageScaling.None,
            ImageAlign = ContentAlignment.MiddleCenter,
            AutoSize = false,
            Size = new Size(34, 32),
            Margin = new Padding(2, 1, 2, 1),
            Padding = new Padding(7, 6, 7, 6),
            AccessibleDescription = "Switch between Aurorix Light and Dark themes.",
        };
        _themeToggleButton.Click += (_, _) => SetDarkMode(!_darkMode);
        toolbar.Items.Add(_themeToggleButton);
        RefreshThemeToggleButton();

        return toolbar;
    }

    private void ApplyDesktopMetrics(Control.ControlCollection controls)
    {
        // Extra vertical room prevents Segoe UI glyphs from clipping in native single-line inputs.
        int inputHeight = Math.Max(28, Font.Height + 8);
        const int buttonHeight = 30;
        var inputMargin = new Padding(3, 2, 3, 2);
        var buttonMargin = new Padding(3, 1, 3, 1);
        var buttonPadding = new Padding(8, 0, 8, 0);

        foreach (Control control in controls)
        {
            if (control is TabPage page)
            {
                foreach (Control child in page.Controls)
                {
                    if (child is TableLayoutPanel tabLayout)
                    {
                        tabLayout.Padding = new Padding(10);
                        tabLayout.Margin = Padding.Empty;
                    }
                }
            }

            if (control is FlowLayoutPanel row && row.Parent is TableLayoutPanel && row.AutoSize)
            {
                row.Margin = new Padding(0, 0, 0, 6);
                row.Padding = Padding.Empty;
            }

            // Keep editable controls on one shared baseline across tabs. Width remains
            // workflow-specific, while height and surrounding spacing stay consistent.
            switch (control)
            {
                case TextBox textBox when !textBox.Multiline:
                    textBox.AutoSize = false;
                    textBox.Height = inputHeight;
                    textBox.Margin = inputMargin;
                    break;
                case GameSelectorComboBox gameSelector:
                    gameSelector.Height = inputHeight;
                    gameSelector.Margin = inputMargin;
                    break;
                case ComboBox combo:
                    combo.Height = inputHeight;
                    combo.Margin = inputMargin;
                    break;
                case NumericUpDown numeric:
                    numeric.Height = inputHeight;
                    numeric.Margin = inputMargin;
                    break;
                case DateTimePicker datePicker:
                    datePicker.Height = inputHeight;
                    datePicker.Margin = inputMargin;
                    break;
                case GroupBox groupBox:
                    groupBox.Margin = new Padding(4, 6, 4, 6);
                    groupBox.Padding = new Padding(10, Font.Height + 5, 10, 8);
                    break;
                case Button button when !button.Name.StartsWith("CoverThumbnail_", StringComparison.Ordinal):
                    bool measuredAutoWidth = button.AutoSize;
                    int minimumWidth = button.MinimumSize.Width;
                    button.Padding = buttonPadding;
                    Size preferred = button.GetPreferredSize(Size.Empty);
                    int width = measuredAutoWidth ? preferred.Width : button.Width;
                    width = Math.Max(minimumWidth, width);
                    button.AutoSize = false;
                    button.Size = new Size(width, buttonHeight);
                    button.MinimumSize = new Size(minimumWidth, buttonHeight);
                    button.Margin = buttonMargin;
                    button.TextAlign = ContentAlignment.MiddleCenter;
                    break;
            }

            if (control.HasChildren)
                ApplyDesktopMetrics(control.Controls);
        }
    }

    private void AddTab(TabPage page, AurorixIcon icon)
    {
        // The custom tab renderer reads this tag and paints the icon for the current
        // selection/theme directly. It avoids stale ImageList copies after rapid tab changes.
        page.Tag = icon;
        page.ImageIndex = 0; // invisible sizing image reserves the icon column in normal-size tabs
        _tabs.TabPages.Add(page);
    }

    private void SetButtonIcon(Button button, AurorixIcon icon) =>
        RegisterButtonIcon(button, _buttonImages, icon);

    private void SetCompactButtonIcon(Button button, AurorixIcon icon) =>
        RegisterButtonIcon(button, _compactButtonImages, icon);

    private void RegisterButtonIcon(Button button, ImageList images, AurorixIcon icon)
    {
        int imageIndex = images.Images.Count;
        Bitmap image = AurorixIcons.CreateBitmap(icon, 16, GetIconForeground());
        _imageListBitmaps.Add(image);
        images.Images.Add(image);

        button.ImageList = images;
        button.ImageIndex = imageIndex;
        button.ImageAlign = ContentAlignment.MiddleLeft;
        button.TextImageRelation = TextImageRelation.ImageBeforeText;
        button.TextAlign = ContentAlignment.MiddleCenter;
        button.Padding = new Padding(8, 0, 8, 0);
        _buttonIconControls[button] = (icon, images, imageIndex, 16);

        button.MouseEnter += (_, _) =>
        {
            _activeButtonIcons.Add(button);
            RefreshButtonIcon(button, selected: true);
        };
        button.MouseLeave += (_, _) =>
        {
            // Hover styling must end when the pointer leaves, even if the button
            // retains keyboard focus after a click.
            _activeButtonIcons.Remove(button);
            RefreshButtonIcon(button, selected: false);
            if (button.Name == "UseThisCover")
            {
                button.BackColor = _darkMode ? Color.FromArgb(16, 16, 18) : SystemColors.Control;
                button.ForeColor = _darkMode ? Color.Gainsboro : SystemColors.ControlText;
            }
        };
        button.MouseDown += (_, _) =>
        {
            _activeButtonIcons.Add(button);
            RefreshButtonIcon(button, selected: true);
        };
        button.MouseUp += (_, _) =>
        {
            bool pointerOver = button.IsHandleCreated &&
                button.ClientRectangle.Contains(button.PointToClient(Cursor.Position));
            if (!button.Focused && !pointerOver)
                _activeButtonIcons.Remove(button);
            RefreshButtonIcon(button, selected: button.Focused || pointerOver);
        };
        button.GotFocus += (_, _) =>
        {
            _activeButtonIcons.Add(button);
            RefreshButtonIcon(button, selected: true);
            if (button.Name == "UseThisCover")
            {
                button.BackColor = AurorixThemeColors.SelectedSurface(_darkMode);
                button.ForeColor = AurorixThemeColors.SelectedSurfaceForeground(_darkMode);
            }
        };
        button.LostFocus += (_, _) =>
        {
            bool pointerOver = button.IsHandleCreated &&
                button.ClientRectangle.Contains(button.PointToClient(Cursor.Position));
            if (!pointerOver)
                _activeButtonIcons.Remove(button);
            RefreshButtonIcon(button, selected: pointerOver);
            if (button.Name == "UseThisCover" && !pointerOver)
            {
                button.BackColor = _darkMode ? Color.FromArgb(16, 16, 18) : SystemColors.Control;
                button.ForeColor = _darkMode ? Color.Gainsboro : SystemColors.ControlText;
            }
        };
    }

    private void RefreshButtonIcon(Button button, bool selected)
    {
        if (IsDisposed || Disposing || button.IsDisposed || button.Disposing ||
            !_buttonIconControls.TryGetValue(button, out var iconInfo))
            return;

        // ImageList.Images is emptied when its owner is disposed. WinForms can still
        // deliver a final LostFocus event while child controls are being torn down.
        // Ignore stale callbacks instead of indexing an already-disposed image list.
        if (iconInfo.Index < 0 || iconInfo.Index >= iconInfo.Images.Images.Count)
            return;

        Bitmap image = AurorixIcons.CreateBitmap(
            iconInfo.Icon,
            iconInfo.Size,
            selected ? AurorixThemeColors.SelectedIcon : GetIconForeground(),
            filled: selected);
        _imageListBitmaps.Add(image);
        iconInfo.Images.Images[iconInfo.Index] = image;
    }

    private void RefreshToolbarIcon(ToolStripItem item, bool selected)
    {
        if (!_toolbarIconKinds.TryGetValue(item, out AurorixIcon icon))
            return;

        Bitmap image = AurorixIcons.CreateBitmap(
            icon,
            20,
            selected ? AurorixThemeColors.SelectedIcon : GetIconForeground(),
            filled: selected);
        _toolbarBitmaps.Add(image);
        item.Image = image;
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
        fileMenu.DropDownItems.Add(new ToolStripMenuItem(
            "Import Offline Game Lists...", null, (_, _) => ImportOfflineGameLists()));
        fileMenu.DropDownItems.Add(new ToolStripMenuItem(
            "Update Offline Game Lists", null, async (_, _) => await UpdateOfflineGameListsAsync(silent: false)));
        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(new ToolStripMenuItem("Exit", null, (_, _) => Close()));
        menuStrip.Items.Add(fileMenu);

        var settingsMenu = new ToolStripMenuItem("Settings");
        var resizeItem = new ToolStripMenuItem("Auto-Resize Cover Art (900x600)")
        {
            CheckOnClick = true,
            Checked = _autoResizeCoverArt
        };
        resizeItem.CheckedChanged += (_, _) =>
        {
            _autoResizeCoverArt = resizeItem.Checked;
            _settings.AutoResizeCoverArt = _autoResizeCoverArt;
            SaveSettings();
        };
        settingsMenu.DropDownItems.Add(resizeItem);

        var compressionItem = new ToolStripMenuItem("Use BC3 Compression")
        {
            CheckOnClick = true,
            Checked = _useCompression
        };
        compressionItem.CheckedChanged += (_, _) =>
        {
            _useCompression = compressionItem.Checked;
            _settings.UseCompression = _useCompression;
            SaveSettings();
        };
        settingsMenu.DropDownItems.Add(compressionItem);
        menuStrip.Items.Add(settingsMenu);

        var viewMenu = new ToolStripMenuItem("View");
        _darkModeMenuItem = new ToolStripMenuItem("Dark Mode")
        {
            CheckOnClick = true,
            Checked = _darkMode
        };
        _darkModeMenuItem.CheckedChanged += (_, _) => SetDarkMode(_darkModeMenuItem.Checked);
        viewMenu.DropDownItems.Add(_darkModeMenuItem);
        menuStrip.Items.Add(viewMenu);

        return menuStrip;
    }

    private Color GetIconForeground(bool selected = false) => selected
        ? AurorixThemeColors.SelectedIcon
        : AurorixThemeColors.DefaultIcon(_darkMode);

    private void SetToolbarButtonEnabled(string name, bool enabled)
    {
        ToolStripItem? item = _mainToolbar?.Items.Cast<ToolStripItem>()
            .FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal));
        if (item is not null)
            item.Enabled = enabled;
    }

    private void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"Could not open the requested page.\r\n\r\n{ex.Message}",
                "Open link failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowCreditsDialog()
    {
        using var dialog = new CreditsForm(_darkMode);
        dialog.ShowDialog(this);
    }

    private void RefreshTabIcons() => _tabs.Invalidate();

    private void RefreshIconImages()
    {
        RefreshTabIcons();

        foreach (var (button, iconInfo) in _buttonIconControls)
        {
            if (button.IsDisposed || button.Disposing ||
                iconInfo.Index < 0 || iconInfo.Index >= iconInfo.Images.Images.Count)
                continue;

            bool selected = _activeButtonIcons.Contains(button) || button.Focused;
            Bitmap image = AurorixIcons.CreateBitmap(
                iconInfo.Icon,
                iconInfo.Size,
                selected ? AurorixThemeColors.SelectedIcon : GetIconForeground(),
                filled: selected);
            _imageListBitmaps.Add(image);
            iconInfo.Images.Images[iconInfo.Index] = image;
        }

        foreach ((ToolStripItem item, AurorixIcon icon) in _toolbarIconKinds)
            RefreshToolbarIcon(item, _hoveredToolbarItems.Contains(item) || item.Selected);

        RefreshThemeToggleButton();
    }

    private void RefreshThemeToggleButton()
    {
        if (_themeToggleButton is null)
            return;

        Bitmap next = CreateThemeToggleBitmap();
        Bitmap? previous = _themeToggleBitmap;
        _themeToggleBitmap = next;
        _themeToggleButton.Image = next;
        previous?.Dispose();

        string action = _darkMode ? "Switch to Light Mode" : "Switch to Dark Mode";
        _themeToggleButton.AccessibleName = action;
        _themeToggleButton.ToolTipText = action;
    }

    private Bitmap CreateThemeToggleBitmap()
    {
        const int size = 20;
        var bitmap = new Bitmap(size, size);
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;

        Color foreground = GetIconForeground();
        using var iconBrush = new SolidBrush(foreground);
        using var iconPen = new Pen(foreground, 1.6f)
        {
            StartCap = System.Drawing.Drawing2D.LineCap.Round,
            EndCap = System.Drawing.Drawing2D.LineCap.Round,
        };

        if (_darkMode)
        {
            // Show a sun as the action that switches the current dark theme to light.
            const float center = 10f;
            for (int ray = 0; ray < 8; ray++)
            {
                double angle = Math.PI * ray / 4d;
                float x1 = center + (float)Math.Cos(angle) * 6f;
                float y1 = center + (float)Math.Sin(angle) * 6f;
                float x2 = center + (float)Math.Cos(angle) * 8.2f;
                float y2 = center + (float)Math.Sin(angle) * 8.2f;
                graphics.DrawLine(iconPen, x1, y1, x2, y2);
            }
            graphics.FillEllipse(iconBrush, 7f, 7f, 6f, 6f);
        }
        else
        {
            // Subtract a second round shape from the first to form a clean crescent.
            // Region exclusion keeps the cutout transparent instead of painting over the
            // toolbar surface, so it remains correct in both light and dark themes.
            using var outerMoon = new System.Drawing.Drawing2D.GraphicsPath();
            outerMoon.AddEllipse(2f, 1.5f, 16.5f, 17f);
            using var moonCutout = new System.Drawing.Drawing2D.GraphicsPath();
            moonCutout.AddEllipse(6.5f, -1f, 16.5f, 17f);
            using var moonRegion = new System.Drawing.Region(outerMoon);
            moonRegion.Exclude(moonCutout);
            graphics.FillRegion(iconBrush, moonRegion);
        }

        return bitmap;
    }

    private void SaveSettings()
    {
        if (_settings.Save(out string? error))
        {
            _settingsSaveWarningShown = false;
            return;
        }

        // Keep the in-memory preference active. Avoid repeated modal dialogs while
        // the settings location remains unavailable.
        if (_settingsSaveWarningShown)
            return;

        _settingsSaveWarningShown = true;
        MessageBox.Show(
            this,
            $"Your preference change is active for this session, but Aurorix could not save it. " +
            $"It may be lost when the application closes. Check that the settings folder is writable.\n\nDetails: {error}",
            "Settings could not be saved",
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning);
    }

    private void SetDarkMode(bool enabled)
    {
        if (_darkMode == enabled)
            return;

        _darkMode = enabled;
        _settings.DarkMode = enabled;
        SaveSettings();

        if (_darkModeMenuItem is not null && _darkModeMenuItem.Checked != enabled)
            _darkModeMenuItem.Checked = enabled;

        ApplyTheme();
    }

    private void RegisterButtonFocusStyling(Button button)
    {
        if (!_buttonsWithFocusHandlers.Add(button))
            return;

        button.GotFocus += (_, _) =>
        {
            _buttonsWithFocus.Add(button);
            ApplyButtonTheme(button);
        };
        button.LostFocus += (_, _) =>
        {
            _buttonsWithFocus.Remove(button);
            ApplyButtonTheme(button);
        };
        button.EnabledChanged += (_, _) => ApplyButtonTheme(button);
    }

    private void ApplyButtonTheme(Button button)
    {
        bool darkMode = _darkMode;
        bool focused = _buttonsWithFocus.Contains(button);
        bool primarySave = button.Name == "SaveDatabaseChanges";
        bool useThisCover = button.Name == "UseThisCover";
        bool artworkDownloadSuccess = button.Name == "DownloadAllArtwork" && _downloadAllArtworkSucceeded;
        bool accentAction = primarySave || useThisCover;

        Color back = darkMode ? Color.FromArgb(16, 16, 18) : SystemColors.Control;
        Color fore = darkMode ? Color.Gainsboro : SystemColors.ControlText;
        Color selectedBack = AurorixThemeColors.SelectedSurface(darkMode);
        Color selectedFore = AurorixThemeColors.SelectedSurfaceForeground(darkMode);
        Color neutralBorder = darkMode
            ? Color.FromArgb(58, 58, 64)
            : Color.FromArgb(194, 199, 205);
        Color focusBorder = darkMode
            ? Color.FromArgb(226, 226, 218)
            : Color.FromArgb(75, 80, 75);

        button.UseVisualStyleBackColor = false;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = focused || primarySave || artworkDownloadSuccess ? 2 : 1;
        button.FlatAppearance.BorderColor = artworkDownloadSuccess
            ? AurorixThemeColors.Xbox360Green
            : focused
                ? focusBorder
                : accentAction ? AurorixThemeColors.Xbox360Green : neutralBorder;
        button.FlatAppearance.MouseOverBackColor = accentAction
            ? selectedBack
            : darkMode ? Color.FromArgb(38, 38, 42) : Color.FromArgb(235, 237, 239);
        button.FlatAppearance.MouseDownBackColor = accentAction
            ? (darkMode ? Color.FromArgb(35, 58, 26) : Color.FromArgb(210, 230, 183))
            : darkMode ? Color.FromArgb(48, 48, 53) : Color.FromArgb(220, 223, 226);

        if (!button.Enabled)
        {
            button.BackColor = darkMode ? Color.FromArgb(27, 27, 30) : Color.FromArgb(239, 240, 242);
            button.ForeColor = darkMode ? Color.FromArgb(112, 112, 118) : Color.FromArgb(145, 149, 154);
            button.FlatAppearance.BorderColor = neutralBorder;
            button.FlatAppearance.BorderSize = 1;
            return;
        }

        if (artworkDownloadSuccess)
        {
            button.BackColor = darkMode ? Color.FromArgb(43, 68, 32) : Color.FromArgb(226, 240, 211);
            button.ForeColor = darkMode ? Color.White : Color.FromArgb(22, 38, 14);
            return;
        }

        button.BackColor = primarySave
            ? (darkMode ? Color.FromArgb(43, 68, 32) : Color.FromArgb(226, 240, 211))
            : useThisCover && focused ? selectedBack : back;
        button.ForeColor = primarySave || (useThisCover && focused) ? selectedFore : fore;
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
        Color selectedBack = AurorixThemeColors.SelectedSurface(_darkMode);
        Color selectedFore = AurorixThemeColors.SelectedSurfaceForeground(_darkMode);
        Color gridLine = _darkMode ? Color.FromArgb(50, 50, 56) : SystemColors.ControlDark;

        BackColor = back;
        ApplyTitleBarTheme();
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
            : new ToolStripProfessionalRenderer(new LightMenuColorTable());
        if (MainMenuStrip is not null)
        {
            MainMenuStrip.BackColor = back;
            MainMenuStrip.ForeColor = fore;
            ApplyThemeToToolStripItems(MainMenuStrip.Items, fore);
        }

        _tabs.DarkMode = _darkMode;
        RefreshIconImages();
        _tabs.Invalidate(); // re-paint the tab strip with the new colors

        RefreshThemeToggleButton();

        if (_mainToolbar is not null)
        {
            _mainToolbar.BackColor = back;
            _mainToolbar.ForeColor = fore;
            _mainToolbar.Renderer = new BorderlessToolStripRenderer(
                _darkMode ? new DarkMenuColorTable() : new LightMenuColorTable());
            foreach (ToolStripItem item in _mainToolbar.Items)
                item.ForeColor = fore;
            _mainToolbar.Invalidate();
        }
    }

    private void ApplyThemeToControls(Control.ControlCollection controls, Color back, Color fore,
        Color inputBack, Color previewBack, Color selectedBack, Color selectedFore, bool darkMode)
    {
        foreach (Control control in controls)
        {
            // Apply the theme foreground to every control before specialized styling.
            // Native-backed controls such as LinkLabel otherwise retain their black defaults.
            control.ForeColor = fore;

            if (control is LinkLabel link)
            {
                link.LinkColor = darkMode ? Color.LightSkyBlue : SystemColors.HotTrack;
                link.ActiveLinkColor = darkMode ? Color.White : SystemColors.HotTrack;
                link.VisitedLinkColor = darkMode ? Color.Plum : Color.Purple;
            }

            switch (control)
            {
                case ThemedTabControl themedTabs:
                    themedTabs.DarkMode = darkMode;
                    themedTabs.Invalidate();
                    break;
                case ComboBox combo:
                    combo.BackColor = inputBack;
                    combo.ForeColor = fore;
                    combo.FlatStyle = darkMode ? FlatStyle.Popup : FlatStyle.Standard;
                    if (combo is ThemedComboBox themedCombo)
                        themedCombo.DarkMode = darkMode;
                    ApplyNativeControlTheme(combo);
                    if (combo is not GameSelectorComboBox && combo.DrawMode != DrawMode.OwnerDrawFixed)
                    {
                        combo.DrawMode = DrawMode.OwnerDrawFixed;
                        combo.ItemHeight = Math.Max(18, combo.Font.Height + 6);
                        combo.DrawItem += ComboBoxOnDrawItem;
                    }
                    break;
                case TextBox textBox:
                    textBox.BackColor = inputBack;
                    textBox.ForeColor = fore;
                    textBox.BorderStyle = darkMode ? BorderStyle.FixedSingle : BorderStyle.Fixed3D;
                    ApplyNativeControlTheme(textBox);
                    break;
                case Button button:
                    RegisterButtonFocusStyling(button);
                    ApplyButtonTheme(button);
                    break;
                case Label:
                    control.ForeColor = fore;
                    break;
                case ThemedPreviewBox preview:
                    preview.BackColor = previewBack;
                    preview.DarkMode = darkMode;
                    break;
                case ThemedBorderPanel borderedPanel:
                    borderedPanel.DarkMode = darkMode;
                    borderedPanel.BackColor = back;
                    break;
                case ThemedGroupBox groupBox:
                    groupBox.DarkMode = darkMode;
                    groupBox.BackColor = back;
                    groupBox.ForeColor = fore;
                    break;
                case PictureBox picture:
                    picture.BackColor = previewBack;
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
        Color selectedBack = AurorixThemeColors.SelectedSurface(_darkMode);
        Color selectedFore = AurorixThemeColors.SelectedSurfaceForeground(_darkMode);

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
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool DarkMode { get; set; }

        public ThemedTabControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                      ControlStyles.OptimizedDoubleBuffer, true);
            HandleCreated += (_, _) => NativeMethods.SetWindowTheme(Handle, "", "");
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
            Color selectedBack = AurorixThemeColors.SelectedSurface(DarkMode);
            Color fore = AurorixThemeColors.DefaultIcon(DarkMode);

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

                Rectangle textBounds = tabBounds;
                if (TabPages[i].Tag is AurorixIcon tabIcon)
                {
                    const int imageSize = 20;
                    int imageX = tabBounds.Left + 8;
                    int imageY = tabBounds.Top + (tabBounds.Height - imageSize) / 2;
                    Color iconColor = selected
                        ? AurorixThemeColors.SelectedIcon
                        : AurorixThemeColors.DefaultIcon(DarkMode);
                    using Bitmap iconImage = AurorixIcons.CreateBitmap(
                        tabIcon, imageSize, iconColor, filled: selected);
                    g.DrawImageUnscaled(iconImage, imageX, imageY);

                    textBounds = new Rectangle(
                        tabBounds.Left + imageSize + 8,
                        tabBounds.Top,
                        Math.Max(0, tabBounds.Width - imageSize - 16),
                        tabBounds.Height);
                }
                else if (ImageList is not null && TabPages[i].ImageIndex >= 0 &&
                         TabPages[i].ImageIndex < ImageList.Images.Count)
                {
                    int imageSize = ImageList.ImageSize.Width;
                    int imageX = tabBounds.Left + 7;
                    int imageY = tabBounds.Top + (tabBounds.Height - imageSize) / 2;
                    ImageList.Draw(g, imageX, imageY, TabPages[i].ImageIndex);
                    textBounds = new Rectangle(
                        tabBounds.Left + imageSize + 8,
                        tabBounds.Top,
                        Math.Max(0, tabBounds.Width - imageSize - 16),
                        tabBounds.Height);
                }

                if (selected)
                {
                    Color accentColor = AurorixThemeColors.Xbox360Green;
                    using var accent = new Pen(accentColor, 2f);
                    g.DrawLine(accent, tabBounds.Left + 1, tabBounds.Bottom - 2, tabBounds.Right - 2, tabBounds.Bottom - 2);
                }

                TextRenderer.DrawText(g, TabPages[i].Text, Font, textBounds, fore,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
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

    /// <summary>
    /// The toolbar shares the window surface and has no raised edge. Suppress the one-pixel
    /// native-looking border some Professional renderers paint around the control.
    /// </summary>
    private sealed class BorderlessToolStripRenderer : ToolStripProfessionalRenderer
    {
        public BorderlessToolStripRenderer(ProfessionalColorTable colorTable) : base(colorTable) { }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            // Intentionally no border.
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var brush = new SolidBrush(e.ToolStrip.BackColor);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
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
        private static readonly Color Selected = AurorixThemeColors.SelectedSurface(darkMode: true);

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
        public override Color ToolStripBorder => Back;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => BackLight;
        public override Color ButtonSelectedHighlight => Selected;
        public override Color ButtonSelectedGradientBegin => Selected;
        public override Color ButtonSelectedGradientEnd => Selected;
        public override Color ButtonPressedGradientBegin => Selected;
        public override Color ButtonPressedGradientEnd => Selected;
    }


    /// <summary>Neutral light palette for menus and toolbar hover/pressed states.</summary>
    private sealed class LightMenuColorTable : ProfessionalColorTable
    {
        private static readonly Color Surface = SystemColors.Control;
        private static readonly Color DropDown = SystemColors.Window;
        private static readonly Color Border = Color.FromArgb(201, 205, 211);
        private static readonly Color Selected = Color.FromArgb(234, 237, 240);
        private static readonly Color Pressed = Color.FromArgb(220, 223, 226);

        public override Color ToolStripDropDownBackground => DropDown;
        public override Color ImageMarginGradientBegin => DropDown;
        public override Color ImageMarginGradientMiddle => DropDown;
        public override Color ImageMarginGradientEnd => DropDown;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Border;
        public override Color ToolStripGradientBegin => Surface;
        public override Color ToolStripGradientMiddle => Surface;
        public override Color ToolStripGradientEnd => Surface;
        public override Color MenuStripGradientBegin => Surface;
        public override Color MenuStripGradientEnd => Surface;
        public override Color MenuItemSelected => Selected;
        public override Color MenuItemSelectedGradientBegin => Selected;
        public override Color MenuItemSelectedGradientEnd => Selected;
        public override Color MenuItemPressedGradientBegin => Selected;
        public override Color MenuItemPressedGradientMiddle => Pressed;
        public override Color MenuItemPressedGradientEnd => Selected;
        public override Color ToolStripBorder => Surface;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => DropDown;
        public override Color ButtonSelectedHighlight => Selected;
        public override Color ButtonSelectedGradientBegin => Selected;
        public override Color ButtonSelectedGradientEnd => Selected;
        public override Color ButtonPressedGradientBegin => Pressed;
        public override Color ButtonPressedGradientEnd => Pressed;
    }

    /// <summary>Replaces a PictureBox image and releases the previous decoded bitmap.</summary>
    private static void SetPreviewImage(PictureBox preview, Image? image)
    {
        Image? previous = preview.Image;
        preview.Image = image;
        if (!ReferenceEquals(previous, image))
            previous?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SetPreviewImage(_coverPreview, null);
            SetPreviewImage(_backgroundPreview, null);
            SetPreviewImage(_iconPreview, null);
            SetPreviewImage(_bannerPreview, null);
            SetPreviewImage(_screenshotPreview, null);
            SetPreviewImage(_slidePreview, null);
            ClearSidebarThumbnails();
            _xboxUnity.Dispose();
            _x360Db.Dispose();
            _originalXbox.Dispose();
            _originalXboxArtwork.Dispose();
            _gameTitleDatabase.Dispose();
            _tooltips.Dispose();
            _dbEditor?.Dispose();
        }

        // Dispose child controls before their ImageLists and backing bitmaps. During
        // disposal, WinForms may raise LostFocus on a child button.
        base.Dispose(disposing);

        if (disposing)
        {
            _tabSizingImages.Dispose();
            _tabSizingImage?.Dispose();
            _buttonImages.Dispose();
            _compactButtonImages.Dispose();
            if (_themeToggleButton is not null)
                _themeToggleButton.Image = null;
            _themeToggleBitmap?.Dispose();
            _themeToggleBitmap = null;
            foreach (Bitmap image in _imageListBitmaps)
                image.Dispose();
            _imageListBitmaps.Clear();

            foreach (Bitmap image in _toolbarBitmaps)
                image.Dispose();
            _toolbarBitmaps.Clear();
        }
    }

    /// <summary>SetWindowTheme(hwnd, "", "") turns off Windows visual-style theming for a
    /// specific control without affecting anything else - used on the TabControl so its
    /// BackColor actually governs the header strip instead of being silently overridden by the
    /// current OS theme.</summary>
    private void ApplyNativeControlTheme(Control control)
    {
        control.HandleCreated -= NativeControlHandleCreated;
        control.HandleCreated += NativeControlHandleCreated;
        if (control.IsHandleCreated)
            NativeMethods.SetWindowTheme(control.Handle, _darkMode ? "" : null, null);
    }

    private void NativeControlHandleCreated(object? sender, EventArgs e)
    {
        if (sender is Control control && control.IsHandleCreated)
            NativeMethods.SetWindowTheme(control.Handle, _darkMode ? "" : null, null);
    }

    /// <summary>
    /// Keeps the native Windows caption bar in sync with Aurorix's explicit Dark Mode setting.
    /// This does not follow the system theme, so Light Mode always restores the normal caption.
    /// </summary>
    private void ApplyTitleBarTheme()
    {
        if (!IsHandleCreated)
            return;

        int enabled = _darkMode ? 1 : 0;
        const uint immersiveDarkModeWindows11 = 20;
        const uint immersiveDarkModeWindows10 = 19;

        // Attribute 20 is the current value. Attribute 19 is retained for older Windows 10 builds.
        // DWM returns an HRESULT, so unsupported attributes can be ignored safely.
        int result = NativeMethods.DwmSetWindowAttribute(
            Handle, immersiveDarkModeWindows11, ref enabled, sizeof(int));
        if (result < 0)
            _ = NativeMethods.DwmSetWindowAttribute(
                Handle, immersiveDarkModeWindows10, ref enabled, sizeof(int));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTitleBarTheme();
    }

    private static class NativeMethods
    {
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        internal static extern int SetWindowTheme(IntPtr hWnd, string? pszSubAppName, string? pszSubIdList);

        [DllImport("dwmapi.dll", PreserveSig = true)]
        internal static extern int DwmSetWindowAttribute(
            IntPtr hwnd, uint attribute, ref int attributeValue, int attributeSize);
    }
}