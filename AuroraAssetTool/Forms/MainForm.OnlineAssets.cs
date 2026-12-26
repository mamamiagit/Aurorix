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
    private readonly Button _getArtworkButton = new();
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
                var searchButton = new Button { Name = "SearchCovers", Text = "Search Covers", AutoSize = true };
        SetCompactButtonIcon(searchButton, AurorixIcon.Search);
        searchButton.Click += async (_, _) => await SearchCoversAsync();
        tips.SetToolTip(searchButton, "Finds covers for the Title ID above. Browse them below, then click \"Use this cover\".");
        searchRow.Controls.Add(searchButton);
        layout.Controls.Add(searchRow, 0, 0);

        // --- slideshow ---
        var slideArea = new ThemedBorderPanel { Dock = DockStyle.Fill };

        _slidePreview.Name = "CoverPreview";
        _slidePreview.SizeMode = PictureBoxSizeMode.Zoom;
        _slidePreview.BackColor = Color.WhiteSmoke;
        _slidePreview.Dock = DockStyle.Fill;
        slideArea.Controls.Add(_slidePreview);

        // Sidebar of every cover found, so you can jump straight to one instead of stepping
        // through with Prev/Next. AutoScroll gives a vertical scrollbar automatically once the
        // thumbnails overflow the panel's height.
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

        var navRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };

        _slidePrevButton.Name = "PreviousCover";
        _slidePrevButton.Text = "< Prev";
        _slidePrevButton.AutoSize = true;
        _slidePrevButton.Enabled = false;
        _slidePrevButton.Click += async (_, _) => await ShowSlide(_currentCoverIndex - 1);
        navRow.Controls.Add(_slidePrevButton);

        _slideCounterLabel.Name = "CoverCounter";
        _slideCounterLabel.AutoSize = true;
        _slideCounterLabel.Margin = new Padding(8, 8, 8, 0);
        _slideCounterLabel.Text = "No covers loaded";
        navRow.Controls.Add(_slideCounterLabel);

        _slideNextButton.Name = "NextCover";
        _slideNextButton.Text = "Next >";
        _slideNextButton.AutoSize = true;
        _slideNextButton.Enabled = false;
        _slideNextButton.Click += async (_, _) => await ShowSlide(_currentCoverIndex + 1);
        navRow.Controls.Add(_slideNextButton);

        _slideCaptionLabel.Name = "CoverCaption";
        _slideCaptionLabel.AutoSize = true;
        _slideCaptionLabel.Margin = new Padding(20, 8, 8, 0);
        navRow.Controls.Add(_slideCaptionLabel);

        _useThisCoverButton.Name = "UseThisCover";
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

        _getArtworkButton.Name = "GetX360DbArtwork";
        _getArtworkButton.Text = "Get Background, Icon + Banner";
        SetCompactButtonIcon(_getArtworkButton, AurorixIcon.Download);
        _getArtworkButton.AutoSize = true;
        _getArtworkButton.Click += async (_, _) => await FetchAllX360DbArtworkAsync();
        tips.SetToolTip(_getArtworkButton, "Downloads the Background, Icon and Banner for the Title ID above from x360db and saves them. " +
            "If x360db has no icon, XboxUnity's icon is used.");
        x360DbRow.Controls.Add(_getArtworkButton);

        layout.Controls.Add(x360DbRow, 0, 3);

        // --- Screenshots (IGDB) ---
        var igdbRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        igdbRow.Controls.Add(Heading("Screenshots (IGDB)"));        var screenshotsButton = new Button { Text = "Get Screenshots", AutoSize = true };
        SetCompactButtonIcon(screenshotsButton, AurorixIcon.Screenshot);
        screenshotsButton.Name = "GetIgdbScreenshots";
        screenshotsButton.Click += async (_, _) => await FetchIgdbScreenshotsAsync();
        tips.SetToolTip(screenshotsButton, "Downloads screenshots from IGDB. Needs a free Twitch Client ID/Secret (Settings > IGDB API Credentials...) " +
            "and works best after \"Scan For Games\", so IGDB has a real game name to search for.");
        igdbRow.Controls.Add(screenshotsButton);
        layout.Controls.Add(igdbRow, 0, 4);

        // --- The one status line for this whole tab: always says what just happened ---
        _onlineStatusLabel.Name = "OnlineAssetsStatus";
        _onlineStatusLabel.AutoSize = false;
        _onlineStatusLabel.Dock = DockStyle.Fill;
        _onlineStatusLabel.Margin = new Padding(0, 8, 0, 0);
        _onlineStatusLabel.Text = "Select a game to search.";
        layout.Controls.Add(_onlineStatusLabel, 0, 5);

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
        if (!ConfirmArtworkOverwrite(targetFolders, $"BK{titleId}.asset", AssetType.Background) ||
            !ConfirmArtworkOverwrite(targetFolders, $"GL{titleId}.asset", AssetType.Icon, AssetType.Banner))
        {
            _onlineStatusLabel.Text = "Cancelled. Existing artwork kept.";
            return;
        }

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
                        var file = AssetFile.LoadOrCreatePreservingExisting(path);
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
                        var file = AssetFile.LoadOrCreatePreservingExisting(path);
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
