using System.Data;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using AuroraAssetTool.AssetFormat;

namespace AuroraAssetTool.Forms;

public sealed partial class MainForm
{
    // Online Assets tab (slideshow cover browser)
    private readonly ThemedPreviewBox _slidePreview = new();
    private readonly FlowLayoutPanel _coverSidebar = new();
    private readonly List<Button> _sidebarThumbnails = new();
    private readonly Label _slideCaptionLabel = new();
    private readonly Label _slideCounterLabel = new();
    private readonly Button _slidePrevButton = new();
    private readonly Button _slideNextButton = new();
    private readonly Button _useThisCoverButton = new();
    private readonly Label _onlineStatusLabel = new();
    private readonly Button _getBackgroundButton = new();
    private readonly Button _getIconButton = new();
    private readonly Button _getBannerButton = new();
    private readonly Button _getScreenshotsButton = new();
    private readonly ToolTip _tooltips = new();
    // The Online Assets tab has ONE status line; these two names just point at it.
    private Label _x360DbStatusLabel => _metadataStatusLabel;
    private readonly XboxUnityClient _xboxUnity;
    private readonly X360DbClient _x360Db;
    private readonly OriginalXboxMetadataClient _originalXbox = new();
    private Label _igdbStatusLabel => _onlineStatusLabel;
    private IgdbClient? _igdb;
    private List<CoverInfo> _searchResults = new();
    private readonly SemaphoreSlim _sidebarThumbnailThrottle = new(4, 4);
    private string? _searchTitleId;
    private int _coverSearchGeneration;
    private int _currentCoverIndex = -1;

    // ---------------- Online Assets tab (search XboxUnity, browse as a slideshow, save) ----------------

    private TabPage BuildOnlineAssetsTab()
    {
        var page = new TabPage("Online Assets");
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(10),
            Margin = Padding.Empty,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // source actions
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); // cover viewer
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // slideshow controls
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // status

        var tips = _tooltips;
        var headingFont = new Font(Font, FontStyle.Bold);
        Label Heading(string text) => new Label
        {
            Text = text,
            Font = headingFont,
            AutoSize = true,
            Margin = new Padding(0, 6, 6, 0),
        };

        var sourceRow = new FlowLayoutPanel
        {
            Name = "OnlineSourceActions",
            AutoSize = true,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Padding(0, 0, 0, 6),
            Padding = Padding.Empty,
        };

        FlowLayoutPanel AddSourceGroup(string name, string title)
        {
            var group = new FlowLayoutPanel
            {
                Name = name,
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                Margin = new Padding(0, 0, 12, 3),
                Padding = Padding.Empty,
            };
            group.Controls.Add(Heading(title));
            sourceRow.Controls.Add(group);
            return group;
        }

        // Keep every artwork source action together at the top of the workspace.
        // Each X360DB slot remains independently fetchable and preserves the other GL slots.
        var coversGroup = AddSourceGroup("XboxUnitySourceGroup", "Covers (XboxUnity)");
        var searchButton = new Button { Name = "SearchCovers", Text = "Search Covers", AutoSize = true };
        SetCompactButtonIcon(searchButton, AurorixIcon.Search);
        searchButton.Click += async (_, _) => await SearchCoversAsync();
        tips.SetToolTip(searchButton, "Finds covers for the Title ID above. Browse them below, then click Use this cover.");
        coversGroup.Controls.Add(searchButton);

        var x360DbGroup = AddSourceGroup("X360DbSourceGroup", "x360db");
        _getBackgroundButton.Name = "GetX360DbBackground";
        _getBackgroundButton.Text = "Background";
        _getBackgroundButton.AutoSize = true;
        SetCompactButtonIcon(_getBackgroundButton, AurorixIcon.Preview);
        _getBackgroundButton.Click += async (_, _) => await FetchX360DbArtworkAsync(AssetType.Background);
        tips.SetToolTip(_getBackgroundButton, "Fetch and save the Background slot for the selected Title ID from x360db.");
        x360DbGroup.Controls.Add(_getBackgroundButton);

        _getIconButton.Name = "GetX360DbIcon";
        _getIconButton.Text = "Icon";
        _getIconButton.AutoSize = true;
        SetCompactButtonIcon(_getIconButton, AurorixIcon.GameLibrary);
        _getIconButton.Click += async (_, _) => await FetchX360DbArtworkAsync(AssetType.Icon);
        tips.SetToolTip(_getIconButton, "Fetch and save the Icon slot for the selected Title ID from x360db. XboxUnity is used if x360db has no icon.");
        x360DbGroup.Controls.Add(_getIconButton);

        _getBannerButton.Name = "GetX360DbBanner";
        _getBannerButton.Text = "Banner";
        _getBannerButton.AutoSize = true;
        SetCompactButtonIcon(_getBannerButton, AurorixIcon.IconBanner);
        _getBannerButton.Click += async (_, _) => await FetchX360DbArtworkAsync(AssetType.Banner);
        tips.SetToolTip(_getBannerButton, "Fetch and save the Banner slot for the selected Title ID from x360db.");
        x360DbGroup.Controls.Add(_getBannerButton);

        var igdbGroup = AddSourceGroup("IgdbSourceGroup", "Screenshots (IGDB)");
        _getScreenshotsButton.Name = "GetIgdbScreenshots";
        _getScreenshotsButton.Text = "Get Screenshots";
        _getScreenshotsButton.AutoSize = true;
        SetCompactButtonIcon(_getScreenshotsButton, AurorixIcon.Screenshot);
        _getScreenshotsButton.Click += async (_, _) => await FetchIgdbScreenshotsAsync();
        tips.SetToolTip(_getScreenshotsButton, "Downloads screenshots from IGDB. Needs a free Twitch Client ID/Secret (Settings > IGDB API Credentials...) and works best after Scan For Games.");
        igdbGroup.Controls.Add(_getScreenshotsButton);

        layout.Controls.Add(sourceRow, 0, 0);

        var slideArea = new ThemedBorderPanel { Name = "CoverSlideArea", Dock = DockStyle.Fill };
        _slidePreview.Name = "CoverPreview";
        _slidePreview.SizeMode = PictureBoxSizeMode.Zoom;
        _slidePreview.BackColor = Color.WhiteSmoke;
        _slidePreview.Dock = DockStyle.Fill;
        slideArea.Controls.Add(_slidePreview);

        _coverSidebar.Name = "CoverSidebar";
        _coverSidebar.Dock = DockStyle.Right;
        _coverSidebar.Width = 130;
        _coverSidebar.AutoScroll = true;
        _coverSidebar.WrapContents = false;
        _coverSidebar.FlowDirection = FlowDirection.TopDown;
        _coverSidebar.Padding = new Padding(4);
        _coverSidebar.BackColor = Color.Gainsboro;
        slideArea.Controls.Add(_coverSidebar);
        layout.Controls.Add(slideArea, 0, 1);

        var navRow = new TableLayoutPanel
        {
            Name = "CoverNavigationRow",
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Height = 36,
            Margin = new Padding(0, 4, 0, 4),
            Padding = Padding.Empty,
        };
        navRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        navRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        navRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        navRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var navigationButtons = new FlowLayoutPanel
        {
            Name = "CoverNavigationButtons",
            AutoSize = true,
            Dock = DockStyle.Fill,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        _slidePrevButton.Name = "PreviousCover";
        _slidePrevButton.Text = "< Prev";
        _slidePrevButton.AutoSize = true;
        _slidePrevButton.Enabled = false;
        _slidePrevButton.Click += async (_, _) => await ShowSlide(_currentCoverIndex - 1);
        navigationButtons.Controls.Add(_slidePrevButton);

        _slideCounterLabel.Name = "CoverCounter";
        _slideCounterLabel.AutoSize = true;
        _slideCounterLabel.Margin = new Padding(8, 8, 8, 0);
        _slideCounterLabel.Text = "No covers loaded";
        navigationButtons.Controls.Add(_slideCounterLabel);

        _slideNextButton.Name = "NextCover";
        _slideNextButton.Text = "Next >";
        _slideNextButton.AutoSize = true;
        _slideNextButton.Enabled = false;
        _slideNextButton.Click += async (_, _) => await ShowSlide(_currentCoverIndex + 1);
        navigationButtons.Controls.Add(_slideNextButton);
        navRow.Controls.Add(navigationButtons, 0, 0);

        _slideCaptionLabel.Name = "CoverCaption";
        _slideCaptionLabel.AutoSize = false;
        _slideCaptionLabel.Dock = DockStyle.Fill;
        _slideCaptionLabel.TextAlign = ContentAlignment.MiddleLeft;
        _slideCaptionLabel.Margin = new Padding(8, 0, 8, 0);
        _slideCaptionLabel.AutoEllipsis = true;
        navRow.Controls.Add(_slideCaptionLabel, 1, 0);

        var coverActionPanel = new FlowLayoutPanel
        {
            Name = "CoverActionPanel",
            AutoSize = true,
            Dock = DockStyle.Fill,
            WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        _useThisCoverButton.Name = "UseThisCover";
        _useThisCoverButton.Text = "Use this cover";
        _useThisCoverButton.AutoSize = true;
        _useThisCoverButton.Margin = Padding.Empty;
        _useThisCoverButton.Enabled = false;
        SetCompactButtonIcon(_useThisCoverButton, AurorixIcon.CoverArt);
        _useThisCoverButton.Click += async (_, _) => await UseCurrentSlideAsync();
        coverActionPanel.Controls.Add(_useThisCoverButton);
        navRow.Controls.Add(coverActionPanel, 2, 0);

        layout.Controls.Add(navRow, 0, 2);

        _onlineStatusLabel.Name = "OnlineAssetsStatus";
        _onlineStatusLabel.AutoSize = true;
        _onlineStatusLabel.MaximumSize = new Size(860, 0);
        _onlineStatusLabel.Margin = new Padding(0, 2, 0, 0);
        _onlineStatusLabel.Text = "Select a game to search.";
        layout.Controls.Add(_onlineStatusLabel, 0, 3);

        page.Controls.Add(layout);
        return page;
    }

    private void ResetOnlineAssetsForGameChange()
    {
        _coverSearchGeneration++;
        _searchResults.Clear();
        _searchTitleId = null;
        _currentCoverIndex = -1;
        SetPreviewImage(_slidePreview, null);
        ClearSidebarThumbnails();
        _slideCounterLabel.Text = "No covers loaded";
        _slideCaptionLabel.Text = string.Empty;
        _slidePrevButton.Enabled = false;
        _slideNextButton.Enabled = false;
        _useThisCoverButton.Enabled = false;
        _onlineStatusLabel.Text = IsHex8(_titleIdBox.Text.Trim())
            ? "Search again to find covers for the selected game."
            : "Select a game to search.";
    }

    private async Task SearchCoversAsync()
    {
        string titleId = _titleIdBox.Text.Trim();
        if (titleId.Length != 8)
        {
            MessageBox.Show(this, "Enter an 8-character Title ID first.", "Missing Title ID", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        int searchGeneration = ++_coverSearchGeneration;
        _searchResults = new List<CoverInfo>();
        _searchTitleId = titleId;
        _currentCoverIndex = -1;
        var previousSlideImage = _slidePreview.Image;
        _slidePreview.Image = null;
        previousSlideImage?.Dispose();
        ClearSidebarThumbnails();
        // Keep progress in the single status line below. The counter is reserved for results.
        _slideCounterLabel.Text = "No covers loaded";
        _slideCaptionLabel.Text = "";
        _slidePrevButton.Enabled = false;
        _slideNextButton.Enabled = false;
        _useThisCoverButton.Enabled = false;
        _onlineStatusLabel.Text = "Searching...";

        try
        {
            var (covers, usedArchive) = await _xboxUnity.GetCoversWithFallbackAsync(titleId);
            if (searchGeneration != _coverSearchGeneration) return;
            if (!titleId.Equals(_titleIdBox.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                _onlineStatusLabel.Text = "Game changed. Search cancelled.";
                _slideCounterLabel.Text = "Search cancelled";
                return;
            }
            if (covers.Count == 0)
            {
                _onlineStatusLabel.Text = "No covers found.";
                _slideCounterLabel.Text = "No covers found";
                return;
            }

            _searchResults = covers;
            _onlineStatusLabel.Text = usedArchive
                ? $"XboxUnity images are unavailable. Showing {covers.Count} archived cover(s) from the Internet Archive."
                : $"Found {covers.Count} cover(s). Browse with Prev/Next or the list on the right.";
            BuildSidebarThumbnails();
            await ShowSlide(0);
        }
        catch (Exception ex)
        {
            if (searchGeneration != _coverSearchGeneration) return;
            if (!titleId.Equals(_titleIdBox.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                _onlineStatusLabel.Text = "Game changed. Search cancelled.";
                _slideCounterLabel.Text = "Search cancelled";
                return;
            }
            _onlineStatusLabel.Text = ex is OperationCanceledException
                ? "XboxUnity cover search timed out after 60 seconds. Check your connection and try again."
                : $"Search failed: {ex.Message}";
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

            var thumb = new Button
            {
                Name = $"CoverThumbnail_{index + 1}",
                AccessibleName = $"Cover thumbnail {index + 1}",
                AccessibleDescription = $"Select cover {index + 1}",
                Width = 84,
                Height = 108,
                Text = "",
                Padding = Padding.Empty,
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                BackgroundImageLayout = ImageLayout.Zoom,
                Margin = new Padding(4),
                Cursor = Cursors.Hand,
                BackColor = _darkMode ? Color.FromArgb(26, 26, 30) : Color.WhiteSmoke,
            };
            thumb.FlatAppearance.BorderSize = 1;
            thumb.FlatAppearance.BorderColor = _darkMode ? Color.FromArgb(80, 80, 88) : SystemColors.ControlDark;
            var tip = new ToolTip();
            thumb.Disposed += (_, _) => tip.Dispose();
            tip.SetToolTip(thumb, cover.IsArchive ? "Internet Archive backup cover" :
                (cover.Official ? "Official" : $"by {cover.Username}") + $" - rating {cover.Rating}/5");
            thumb.Click += async (_, _) => await ShowSlide(index);

            _coverSidebar.Controls.Add(thumb);
            _sidebarThumbnails.Add(thumb);

            _ = LoadSidebarThumbnailAsync(thumb, cover);
        }
    }

    /// <summary>Disposes the detached bitmaps owned by the XboxUnity sidebar thumbnails.</summary>
    private void ClearSidebarThumbnails()
    {
        foreach (Button thumbnail in _sidebarThumbnails)
        {
            Image? image = thumbnail.BackgroundImage;
            thumbnail.BackgroundImage = null;
            image?.Dispose();
            thumbnail.Dispose();
        }

        _sidebarThumbnails.Clear();
        _coverSidebar.Controls.Clear();
    }

    private async Task LoadSidebarThumbnailAsync(Button box, CoverInfo cover)
    {
        if (IsDisposed || box.IsDisposed) return;

        bool entered = false;
        try
        {
            await _sidebarThumbnailThrottle.WaitAsync();
            entered = true;
            if (IsDisposed || box.IsDisposed) return;

            byte[] bytes = await _xboxUnity.DownloadCoverAsync(cover, "small");
            var image = await Task.Run(() => ImageIO.LoadBitmap(bytes));
            if (box.IsDisposed || IsDisposed)
            {
                image.Dispose();
                return;
            }
            var previous = box.BackgroundImage;
            box.BackgroundImage = image;
            previous?.Dispose();
        }
        catch (Exception ex)
        {
            // Keep failed previews visibly integrated with the active theme and expose the
            // failure on hover instead of leaving a bright, unexplained white placeholder.
            if (!IsDisposed && !box.IsDisposed)
            {
                box.BackColor = _darkMode ? Color.FromArgb(26, 26, 30) : Color.WhiteSmoke;
                box.AccessibleDescription = $"Cover thumbnail unavailable: {ex.Message}";
                _tooltips.SetToolTip(box, box.AccessibleDescription);
            }
        }
        finally
        {
            if (entered)
                _sidebarThumbnailThrottle.Release();
        }
    }

    private async Task ShowSlide(int index)
    {
        if (index < 0 || index >= _searchResults.Count) return;
        int searchGeneration = _coverSearchGeneration;
        _currentCoverIndex = index;

        // Highlight the matching sidebar thumbnail and make sure it's scrolled into view -
        // keeps the sidebar in sync whether you got here via a thumbnail click or Prev/Next.
        for (int i = 0; i < _sidebarThumbnails.Count; i++)
        {
            Button thumbnail = _sidebarThumbnails[i];
            bool selected = i == index;
            thumbnail.FlatAppearance.BorderSize = selected ? 2 : 1;
            thumbnail.FlatAppearance.BorderColor = selected
                ? SystemColors.Highlight
                : _darkMode ? Color.FromArgb(80, 80, 88) : SystemColors.ControlDark;
        }
        if (index < _sidebarThumbnails.Count)
            _coverSidebar.ScrollControlIntoView(_sidebarThumbnails[index]);

        var cover = _searchResults[index];
        _slideCounterLabel.Text = $"{index + 1} of {_searchResults.Count}";
        _slideCaptionLabel.Text = cover.IsArchive ? "Internet Archive backup" :
            (cover.Official ? "Official" : $"by {cover.Username}") + $" - rating {cover.Rating}/5";
        _slidePrevButton.Enabled = index > 0;
        _slideNextButton.Enabled = index < _searchResults.Count - 1;
        _useThisCoverButton.Enabled = false;
        var previousSlideImage = _slidePreview.Image;
        _slidePreview.Image = null;
        previousSlideImage?.Dispose();

        try
        {
            byte[] bytes = await _xboxUnity.DownloadCoverAsync(cover, "large");
            var image = await Task.Run(() => ImageIO.LoadBitmap(bytes));
            if (searchGeneration != _coverSearchGeneration || _currentCoverIndex != index || IsDisposed)
            {
                image.Dispose();
                return;
            }
            _slidePreview.Image = image;
            _useThisCoverButton.Enabled = true;
        }
        catch (Exception ex)
        {
            if (searchGeneration == _coverSearchGeneration && _currentCoverIndex == index && !IsDisposed)
            {
                _slidePreview.BackColor = _darkMode ? Color.FromArgb(10, 10, 11) : Color.WhiteSmoke;
                _onlineStatusLabel.Text = ex is UriFormatException
                    ? $"XboxUnity returned an invalid image URL or redirect for cover {cover.CoverId}. The provider response needs correction."
                    : $"Failed to load cover {cover.CoverId}: {ex.Message}";
            }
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
        foreach (string targetFolder in targetFolders)
            _ = AssetFile.LoadOrCreatePreservingExisting(
                Path.Combine(targetFolder, $"GC{titleId}.asset"));

        _onlineStatusLabel.Text = "Saving cover...";
        _useThisCoverButton.Enabled = false;
        try
        {
            byte[] bytes = await _xboxUnity.DownloadCoverAsync(cover, "large");
            using var bitmap = await Task.Run(() => ImageIO.LoadBitmap(bytes));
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
                        var assetFile = AssetFile.LoadOrCreatePreservingExisting(path);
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
            var screenshotSlots = Enumerable.Range(0, Math.Min(screenshots.Count, 20)).Select(ScreenshotTypeForIndex).ToArray();
            if (!ConfirmArtworkOverwrite(targetFolders, fileName, screenshotSlots))
            {
                _igdbStatusLabel.Text = "Cancelled. Existing screenshots kept.";
                return;
            }
            string assetPath = Path.Combine(folder, fileName);
            var expectedFingerprints = targetFolders.ToDictionary(
                targetFolder => Path.Combine(targetFolder, fileName),
                targetPath => FileFingerprint.Compute(targetPath),
                StringComparer.OrdinalIgnoreCase);

            var downloadedImages = new List<byte[]>();
            for (int i = 0; i < screenshots.Count && i < 20; i++)
                downloadedImages.Add(await igdb.DownloadImageAsync(screenshots[i].ImageId));
            int saved = downloadedImages.Count;

            foreach (var (targetPath, expectedFingerprint) in expectedFingerprints)
            {
                if (!string.Equals(expectedFingerprint, FileFingerprint.Compute(targetPath), StringComparison.Ordinal))
                {
                    _igdbStatusLabel.Text =
                        $"Screenshot asset {Path.GetFileName(targetPath)} changed while IGDB was downloading. " +
                        "The downloaded screenshots were not saved. Retry the download to avoid overwriting newer artwork.";
                    return;
                }
            }

            // Load the current asset only after confirming it has not changed during network awaits.
            var assetFile = AssetFile.LoadOrCreatePreservingExisting(assetPath);
            for (int i = 0; i < saved; i++)
            {
                using var bitmap = ImageIO.LoadBitmap(downloadedImages[i]);
                assetFile.ReplaceImage(ScreenshotTypeForIndex(i), bitmap, _useCompression);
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

    private async Task FetchX360DbArtworkAsync(AssetType type)
    {
        (string label, string providerType, string prefix, Button actionButton) = type switch
        {
            AssetType.Background => ("Background", "background", "BK", _getBackgroundButton),
            AssetType.Icon => ("Icon", "icon", "GL", _getIconButton),
            AssetType.Banner => ("Banner", "banner", "GL", _getBannerButton),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Only Background, Icon, and Banner can be fetched from x360db.")
        };

        var targetFolders = FindAllGameFolders(out string error);
        if (targetFolders.Count == 0)
        {
            MessageBox.Show(this, error, "Can't save", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string titleId = _titleIdBox.Text.Trim();
        string fileName = $"{prefix}{titleId}.asset";
        if (!ConfirmArtworkOverwrite(targetFolders, fileName, type))
        {
            _onlineStatusLabel.Text = $"Cancelled. Existing {label.ToLowerInvariant()} kept.";
            return;
        }

        actionButton.Enabled = false;
        _onlineStatusLabel.Text = $"Downloading {label} for {titleId} from x360db...";
        try
        {
            // Validate existing destinations before making the network request. Do not create
            // empty asset files when the provider has no artwork for this slot.
            foreach (string folder in targetFolders)
            {
                string existingPath = Path.Combine(folder, fileName);
                if (File.Exists(existingPath))
                    _ = AssetFile.LoadOrCreatePreservingExisting(existingPath);
            }

            byte[]? imageBytes = await TryDownloadX360DbAsync(titleId, providerType);
            bool usedXboxUnityFallback = false;
            if (imageBytes is null && type == AssetType.Icon)
            {
                try
                {
                    imageBytes = await _xboxUnity.DownloadIconAsync(titleId);
                    usedXboxUnityFallback = imageBytes is not null;
                }
                catch
                {
                    // XboxUnity has no icon either.
                }
            }

            if (imageBytes is null)
            {
                _onlineStatusLabel.Text = $"No {label.ToLowerInvariant()} artwork was available for {titleId}.";
                return;
            }

            using (var validationImage = ImageIO.LoadBitmap(imageBytes))
            {
                if (validationImage.Width <= 0 || validationImage.Height <= 0)
                    throw new InvalidDataException($"The downloaded {label.ToLowerInvariant()} image is empty.");
            }

            int saved = 0;
            var failures = new List<string>();
            foreach (string folder in targetFolders)
            {
                string path = Path.Combine(folder, fileName);
                try
                {
                    var asset = AssetFile.LoadOrCreatePreservingExisting(path);
                    if (!TryReplaceImage(asset, type, imageBytes))
                    {
                        failures.Add($"{Path.GetFileName(folder)} (invalid image)");
                        continue;
                    }

                    asset.Save(path);
                    saved++;
                }
                catch (Exception ex)
                {
                    failures.Add($"{Path.GetFileName(folder)} ({ex.Message})");
                }
            }

            string source = usedXboxUnityFallback ? "XboxUnity fallback" : "x360db";
            _onlineStatusLabel.Text = saved == 0
                ? $"Couldn't save {label.ToLowerInvariant()} for {titleId}. {string.Join("; ", failures.Take(3))}"
                : $"Saved {label.ToLowerInvariant()} for {titleId} from {source} to {saved}/{targetFolders.Count} folder(s)." +
                    (failures.Count > 0 ? $" Failed: {string.Join("; ", failures.Take(3))}" : "");
        }
        catch (Exception ex)
        {
            _onlineStatusLabel.Text = FileOperationError.Format(ex, $"fetch and save {label.ToLowerInvariant()} artwork");
        }
        finally
        {
            actionButton.Enabled = true;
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
            using var bitmap = ImageIO.LoadBitmap(imageBytes);
            file.ReplaceImage(type, bitmap, _useCompression);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
