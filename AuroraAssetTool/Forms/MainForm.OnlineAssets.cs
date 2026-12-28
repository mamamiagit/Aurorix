using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Net.Http;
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
    private readonly Button _downloadAllArtworkButton = new();
    private readonly Button _getScreenshotsButton = new();
    private bool _downloadAllArtworkSucceeded;
    private readonly ToolTip _tooltips = new();
    // The Online Assets tab has ONE status line; these two names just point at it.
    private Label _x360DbStatusLabel => _metadataStatusLabel;
    private readonly XboxUnityClient _xboxUnity;
    private readonly X360DbClient _x360Db;
    private readonly OriginalXboxMetadataClient _originalXbox;
    private readonly OriginalXboxArtworkClient _originalXboxArtwork;
    private int _allArtworkDownloadRunning;
    private CancellationTokenSource? _artworkDownloadCts;
    private CancellationTokenSource? _coverSearchCts;
    private CancellationTokenSource? _sidebarThumbnailCts;
    private readonly HashSet<Button> _sidebarThumbnailLoadsStarted = new();
    private readonly Dictionary<Button, Task<bool>> _sidebarThumbnailLoadTasks = new();
    private CancellationTokenSource? _slidePreviewCts;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _artworkAssetFileLocks =
        new(StringComparer.OrdinalIgnoreCase);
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

        // Let the source actions wrap when the form is narrow so the batch action stays visible.
        // At wider sizes the controls naturally remain on one line.
        sourceRow.Controls.Add(Heading("Artwork Sources"));

        var searchButton = new Button { Name = "SearchCovers", Text = "Search Covers", AutoSize = true };
        SetCompactButtonIcon(searchButton, AurorixIcon.Search);
        searchButton.Click += async (_, _) => await SearchCoversAsync();
        tips.SetToolTip(searchButton, "Search XboxUnity for covers for the selected Title ID.");
        sourceRow.Controls.Add(searchButton);

        _downloadAllArtworkButton.Name = "DownloadAllArtwork";
        _downloadAllArtworkButton.Text = "Download All Artwork";
        _downloadAllArtworkButton.AutoSize = true;
        // The image list contributes to preferred width differently across Windows themes.
        // Keep enough horizontal room for the full label instead of clipping the final word.
        _downloadAllArtworkButton.MinimumSize = new Size(190, 0);
        SetCompactButtonIcon(_downloadAllArtworkButton, AurorixIcon.Download);
        _downloadAllArtworkButton.Click += async (_, _) => await DownloadAllArtworkAsync();
        tips.SetToolTip(_downloadAllArtworkButton,
            "Fetch missing Icon, Banner and Background artwork for the current Title ID. Existing valid images are kept.");
        sourceRow.Controls.Add(_downloadAllArtworkButton);

        _getScreenshotsButton.Name = "GetScreenshots";
        _getScreenshotsButton.Text = "Get Screenshots";
        _getScreenshotsButton.AutoSize = true;
        SetCompactButtonIcon(_getScreenshotsButton, AurorixIcon.Screenshot);
        _getScreenshotsButton.Click += async (_, _) => await FetchScreenshotsAsync();
        tips.SetToolTip(_getScreenshotsButton,
            "Fetch verified in-game screenshots by the selected platform's Title ID. IGDB is used as a fallback when configured.");
        sourceRow.Controls.Add(_getScreenshotsButton);

        layout.Controls.Add(sourceRow, 0, 0);

        _batchDownloadScreenshotsButton.Name = "BatchDownloadAllScreenshots";
        _batchDownloadScreenshotsButton.Text = "Batch Download All Games";
        _batchDownloadScreenshotsButton.AccessibleName = "Batch Download All Games";
        _batchDownloadScreenshotsButton.AutoSize = true;
        SetCompactButtonIcon(_batchDownloadScreenshotsButton, AurorixIcon.Screenshot);
        _batchDownloadScreenshotsButton.Click += async (_, _) => await BatchDownloadAllScreenshotsAsync();
        tips.SetToolTip(_batchDownloadScreenshotsButton,
            "Download and save screenshots for every valid game in the selected GameData folder. Existing screenshots are kept and duplicates are skipped.");
        sourceRow.Controls.Add(_batchDownloadScreenshotsButton);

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
        _coverSidebar.Scroll += async (_, _) =>
        {
            CancellationTokenSource? thumbnailCancellation = _sidebarThumbnailCts;
            if (thumbnailCancellation is null || thumbnailCancellation.IsCancellationRequested ||
                IsDisposed || Disposing)
                return;

            await LoadVisibleSidebarThumbnailsSafelyAsync(thumbnailCancellation.Token);
        };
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
        // Changing the selected Title ID invalidates the active provider search, not just
        // its eventual UI update. Cancel the network token so obsolete work releases slots.
        _coverSearchCts?.Cancel();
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
        using ArtworkNetworkOperationScope diagnosticScope =
            ArtworkNetworkDiagnostics.Begin(
                titleId,
                workflow: "GetArtCovers",
                startEvent: "GetArtCoversClicked");
        ArtworkNetworkOperation operation = diagnosticScope.Operation;
        string outcome = "failed";

        if (!IsHex8(titleId))
        {
            MessageBox.Show(this, "Enter an 8-character hexadecimal Title ID first.",
                "Missing Title ID", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            outcome = "invalid Title ID";
            await operation.CompleteAsync(outcome);
            return;
        }

        _coverSearchCts?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _coverSearchCts = cancellation;
        int searchGeneration = ++_coverSearchGeneration;

        var initializationTimer = Stopwatch.StartNew();
        _searchResults = new List<CoverInfo>();
        _searchTitleId = titleId;
        _currentCoverIndex = -1;
        var previousSlideImage = _slidePreview.Image;
        _slidePreview.Image = null;
        previousSlideImage?.Dispose();
        ClearSidebarThumbnails();
        _sidebarThumbnailCts = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        _slideCounterLabel.Text = "No covers loaded";
        _slideCaptionLabel.Text = "";
        _slidePrevButton.Enabled = false;
        _slideNextButton.Enabled = false;
        _useThisCoverButton.Enabled = false;
        _onlineStatusLabel.Text = "Searching...";
        initializationTimer.Stop();
        operation.Record("ArtworkOperationInitializationCompleted", new
        {
            durationMilliseconds = initializationTimer.Elapsed.TotalMilliseconds
        });

        try
        {
            var providerTimer = Stopwatch.StartNew();
            (List<CoverInfo> covers, bool usedArchive) =
                await _xboxUnity.GetCoversWithFallbackAsync(titleId, cancellation.Token);
            providerTimer.Stop();

            operation.Record("ArtworkCoverListReceived", new
            {
                provider = usedArchive ? "Internet Archive fallback" : "XboxUnity",
                coverCount = covers.Count,
                durationMilliseconds = providerTimer.Elapsed.TotalMilliseconds,
                usedArchive
            });

            cancellation.Token.ThrowIfCancellationRequested();
            if (searchGeneration != _coverSearchGeneration)
            {
                outcome = "superseded by a newer cover search";
                return;
            }
            if (!titleId.Equals(_titleIdBox.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                outcome = "cancelled because the selected game changed";
                _onlineStatusLabel.Text = "Game changed. Search cancelled.";
                _slideCounterLabel.Text = "Search cancelled";
                return;
            }
            if (covers.Count == 0)
            {
                outcome = "completed with no covers found";
                _onlineStatusLabel.Text = "No covers found.";
                _slideCounterLabel.Text = "No covers found";
                return;
            }

            _searchResults = covers;
            _onlineStatusLabel.Text = usedArchive
                ? $"XboxUnity images are unavailable. Showing {covers.Count} archived cover(s) from the Internet Archive."
                : $"Found {covers.Count} cover(s). Browse with Prev/Next or the list on the right.";

            // Load and display the selected large preview first. If its direct image URL
            // is also used by the first sidebar thumbnail, the bounded memory cache can satisfy
            // that thumbnail without a second network request.
            bool previewLoaded = await ShowSlide(0, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            Task<int> thumbnailTask = BuildSidebarThumbnailsAsync(cancellation.Token);

            // The operation is complete after the cover list, main preview and all sidebar
            // thumbnails requested by this search have either displayed or failed explicitly.
            int failedThumbnails = await thumbnailTask;
            cancellation.Token.ThrowIfCancellationRequested();

            if (!previewLoaded || failedThumbnails > 0)
            {
                outcome = $"completed with preview failures (mainPreviewLoaded={previewLoaded}, failedThumbnails={failedThumbnails})";
                if (!IsDisposed && !Disposing)
                {
                    _onlineStatusLabel.Text = !previewLoaded
                        ? $"Found {covers.Count} cover(s), but the selected cover preview could not be loaded. {failedThumbnails} sidebar thumbnail(s) unavailable."
                        : $"Found {covers.Count} cover(s). {failedThumbnails} sidebar thumbnail(s) could not be loaded.";
                }
            }
            else
            {
                outcome = "completed successfully";
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            outcome = searchGeneration == _coverSearchGeneration
                ? "cancelled by user or because the selected game changed"
                : "superseded by a newer cover search";
            if (searchGeneration == _coverSearchGeneration && !IsDisposed && !Disposing)
            {
                _onlineStatusLabel.Text = "Cover search cancelled. Completed previews were kept.";
                _slideCounterLabel.Text = "Search cancelled";
            }
        }
        catch (Exception ex)
        {
            if (searchGeneration == _coverSearchGeneration && !IsDisposed && !Disposing)
            {
                _onlineStatusLabel.Text = ex is OperationCanceledException
                    ? "The cover provider timed out. Check your connection and try again. Archive fallback is attempted automatically when available."
                    : $"Search failed: {ex.Message}";
                _slideCounterLabel.Text = "Search failed";
            }
            outcome = "failed: " + ex.GetType().Name;
        }
        finally
        {
            operation.Record("ArtworkOperationFinalized", new
            {
                outcome,
                diagnosticLog = ArtworkNetworkDiagnostics.DefaultLogPath
            });
            await operation.CompleteAsync(outcome);
            if (ReferenceEquals(_coverSearchCts, cancellation))
                _coverSearchCts = null;
            cancellation.Dispose();
        }
    }

    /// <summary>Builds one clickable thumbnail per search result in the sidebar; each loads its
    /// small-size image asynchronously and independently so the list appears immediately rather
    /// than waiting on every download.</summary>
    private async Task<int> BuildSidebarThumbnailsAsync(CancellationToken cancellationToken)
    {
        for (int i = 0; i < _searchResults.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int index = i;
            CoverInfo cover = _searchResults[i];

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
            bool selected = index == _currentCoverIndex;
            thumb.FlatAppearance.BorderSize = selected ? 2 : 1;
            thumb.FlatAppearance.BorderColor = selected
                ? SystemColors.Highlight
                : _darkMode ? Color.FromArgb(80, 80, 88) : SystemColors.ControlDark;
            var tip = new ToolTip();
            thumb.Disposed += (_, _) => tip.Dispose();
            tip.SetToolTip(thumb, cover.IsArchive ? "Internet Archive backup cover" :
                (cover.Official ? "Official" : $"by {cover.Username}") + $" - rating {cover.Rating}/5");
            thumb.Click += async (_, _) => await ShowSlide(index);

            _coverSidebar.Controls.Add(thumb);
            _sidebarThumbnails.Add(thumb);
        }

        _coverSidebar.PerformLayout();
        return await LoadVisibleSidebarThumbnailsAsync(cancellationToken);
    }

    /// <summary>
    /// Loads only thumbnails intersecting the sidebar viewport. Additional images are fetched
    /// when scrolling exposes their buttons, avoiding downloads for unseen results.
    /// </summary>
    private async Task<int> LoadVisibleSidebarThumbnailsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Rectangle viewport = _coverSidebar.ClientRectangle;
        if (viewport.Width <= 0 || viewport.Height <= 0)
            return 0;

        var visibleTasks = new List<Task<bool>>();
        for (int i = 0; i < _sidebarThumbnails.Count; i++)
        {
            Button thumbnail = _sidebarThumbnails[i];
            if (thumbnail.IsDisposed)
                continue;

            Rectangle visibleBounds = _coverSidebar.RectangleToClient(
                thumbnail.RectangleToScreen(thumbnail.ClientRectangle));
            if (!visibleBounds.IntersectsWith(viewport))
                continue;

            // A selected thumbnail can already be loading because ShowSlide starts it
            // immediately. Reuse and await that task instead of treating it as complete.
            visibleTasks.Add(StartSidebarThumbnailLoad(i, cancellationToken));
        }

        if (visibleTasks.Count == 0)
            return 0;

        bool[] results = await Task.WhenAll(visibleTasks);
        return results.Count(success => !success);
    }

    private async Task LoadVisibleSidebarThumbnailsSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await LoadVisibleSidebarThumbnailsAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A newer search or a cleared result list owns the sidebar now.
        }
    }

    private Task<bool> StartSidebarThumbnailLoad(int index, CancellationToken cancellationToken)
    {
        if (index < 0 || index >= _sidebarThumbnails.Count || index >= _searchResults.Count)
            return Task.FromResult(false);

        Button thumbnail = _sidebarThumbnails[index];
        if (thumbnail.IsDisposed)
            return Task.FromResult(false);

        if (_sidebarThumbnailLoadTasks.TryGetValue(thumbnail, out Task<bool>? existingTask))
            return existingTask;

        if (!_sidebarThumbnailLoadsStarted.Add(thumbnail))
            return Task.FromResult(thumbnail.BackgroundImage is not null);

        Task<bool> loadTask = LoadSidebarThumbnailSafelyAsync(
            thumbnail, _searchResults[index], cancellationToken);
        _sidebarThumbnailLoadTasks[thumbnail] = loadTask;
        return loadTask;
    }

    private async Task<bool> LoadSidebarThumbnailSafelyAsync(
        Button thumbnail,
        CoverInfo cover,
        CancellationToken cancellationToken)
    {
        try
        {
            return await LoadSidebarThumbnailAsync(thumbnail, cover, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A newer search or a cleared result list owns this thumbnail now.
            return false;
        }
    }

    private void QueueVisibleSidebarThumbnailLoad()
    {
        if (IsDisposed || Disposing || !IsHandleCreated)
            return;

        try
        {
            BeginInvoke((Action)(() =>
            {
                CancellationTokenSource? thumbnailCancellation = _sidebarThumbnailCts;
                if (thumbnailCancellation is not null && !thumbnailCancellation.IsCancellationRequested)
                    _ = LoadVisibleSidebarThumbnailsSafelyAsync(thumbnailCancellation.Token);
            }));
        }
        catch (InvalidOperationException)
        {
            // The form may close between the handle check and BeginInvoke.
        }
    }

    /// <summary>Disposes the detached bitmaps owned by the XboxUnity sidebar thumbnails.</summary>
    private void ClearSidebarThumbnails()
    {
        _sidebarThumbnailCts?.Cancel();
        _slidePreviewCts?.Cancel();
        _sidebarThumbnailCts?.Dispose();
        _sidebarThumbnailCts = null;
        _sidebarThumbnailLoadsStarted.Clear();
        _sidebarThumbnailLoadTasks.Clear();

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

    private async Task<bool> LoadSidebarThumbnailAsync(
        Button box,
        CoverInfo cover,
        CancellationToken cancellationToken)
    {
        if (IsDisposed || Disposing || box.IsDisposed) return false;

        bool entered = false;
        var processingTimer = Stopwatch.StartNew();
        try
        {
            await _sidebarThumbnailThrottle.WaitAsync(cancellationToken);
            entered = true;
            if (IsDisposed || Disposing || box.IsDisposed) return false;

            byte[] bytes = await _xboxUnity.DownloadCoverAsync(cover, "small", cancellationToken);
            var image = await Task.Run(() => ImageIO.LoadBitmap(bytes), cancellationToken);
            processingTimer.Stop();
            ArtworkNetworkDiagnostics.Current?.Record("ArtworkThumbnailProcessed", new
            {
                coverId = cover.CoverId,
                processingAndDownloadMilliseconds = processingTimer.Elapsed.TotalMilliseconds,
                responseBytes = bytes.LongLength
            });

            if (box.IsDisposed || IsDisposed || Disposing)
            {
                image.Dispose();
                return false;
            }
            var previous = box.BackgroundImage;
            box.BackgroundImage = image;
            previous?.Dispose();
            ArtworkNetworkDiagnostics.Current?.Record("ArtworkThumbnailDisplayed", new
            {
                coverId = cover.CoverId,
                displayedAtUtc = DateTimeOffset.UtcNow
            });
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing && !box.IsDisposed)
            {
                box.BackColor = _darkMode ? Color.FromArgb(26, 26, 30) : Color.WhiteSmoke;
                box.AccessibleDescription = $"Cover thumbnail unavailable: {ex.Message}";
                _tooltips.SetToolTip(box, box.AccessibleDescription);

                // A transient provider or decode failure must not permanently suppress this
                // thumbnail. Keep it eligible for a later retry when the viewport scan runs again
                // or the user selects it. Do not re-arm work owned by a cancelled search.
                if (!cancellationToken.IsCancellationRequested)
                {
                    _sidebarThumbnailLoadsStarted.Remove(box);
                    _sidebarThumbnailLoadTasks.Remove(box);
                }
            }
            ArtworkNetworkDiagnostics.Current?.Record("ArtworkThumbnailFailed", new
            {
                coverId = cover.CoverId,
                failureReason = ArtworkNetworkDiagnostics.SafeFailureMessage(ex),
                retryEligible = !cancellationToken.IsCancellationRequested && !box.IsDisposed
            });
            return false;
        }
        finally
        {
            if (entered)
                _sidebarThumbnailThrottle.Release();
        }
    }

    private async Task<bool> ShowSlide(int index, CancellationToken cancellationToken = default)
    {
        if (index < 0 || index >= _searchResults.Count) return false;

        // Navigation should not leave obsolete preview downloads consuming provider slots.
        // Link the current slide to both its caller and the active search/sidebar lifetime.
        _slidePreviewCts?.Cancel();
        var slideCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _sidebarThumbnailCts?.Token ?? CancellationToken.None);
        _slidePreviewCts = slideCancellation;
        cancellationToken = slideCancellation.Token;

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
                ? AurorixThemeColors.Xbox360Green
                : _darkMode ? Color.FromArgb(80, 80, 88) : SystemColors.ControlDark;
        }
        if (index < _sidebarThumbnails.Count)
        {
            _coverSidebar.ScrollControlIntoView(_sidebarThumbnails[index]);
            CancellationTokenSource? thumbnailCancellation = _sidebarThumbnailCts;
            if (thumbnailCancellation is not null && !thumbnailCancellation.IsCancellationRequested)
            {
                // The selected cover is guaranteed to be in the viewport after scrolling.
                // Start it directly, then queue a viewport scan after WinForms applies the
                // new AutoScrollPosition so adjacent visible thumbnails are picked up too.
                _ = StartSidebarThumbnailLoad(index, thumbnailCancellation.Token);
                QueueVisibleSidebarThumbnailLoad();
            }
        }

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
            byte[] bytes = await _xboxUnity.DownloadCoverAsync(cover, "large", cancellationToken);
            var processingTimer = Stopwatch.StartNew();
            var image = await Task.Run(() => ImageIO.LoadBitmap(bytes), cancellationToken);
            processingTimer.Stop();
            ArtworkNetworkDiagnostics.Current?.Record("ArtworkImageProcessingCompleted", new
            {
                coverId = cover.CoverId,
                durationMilliseconds = processingTimer.Elapsed.TotalMilliseconds,
                responseBytes = bytes.LongLength
            });
            if (searchGeneration != _coverSearchGeneration || _currentCoverIndex != index ||
                IsDisposed || Disposing)
            {
                image.Dispose();
                return false;
            }
            _slidePreview.Image = image;
            _useThisCoverButton.Enabled = true;
            ArtworkNetworkDiagnostics.Current?.Record("ArtworkDisplayedInApplication", new
            {
                coverId = cover.CoverId,
                displayedAtUtc = DateTimeOffset.UtcNow,
                imageBytes = bytes.LongLength
            });
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            if (searchGeneration == _coverSearchGeneration && _currentCoverIndex == index &&
                !IsDisposed && !Disposing)
            {
                _slidePreview.BackColor = _darkMode ? Color.FromArgb(10, 10, 11) : Color.WhiteSmoke;
                _onlineStatusLabel.Text = ex is UriFormatException
                    ? $"XboxUnity returned an invalid image URL or redirect for cover {cover.CoverId}. The provider response needs correction."
                    : $"Failed to load cover {cover.CoverId}: {ex.Message}";
            }
            ArtworkNetworkDiagnostics.Current?.Record("ArtworkMainPreviewFailed", new
            {
                coverId = cover.CoverId,
                failureReason = ArtworkNetworkDiagnostics.SafeFailureMessage(ex)
            });
            return false;
        }
        finally
        {
            if (ReferenceEquals(_slidePreviewCts, slideCancellation))
                _slidePreviewCts = null;
            slideCancellation.Dispose();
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
            // Validate every target inside the guarded operation. A damaged asset must
            // produce a normal status message, not escape the async button handler.
            foreach (string targetFolder in targetFolders)
                _ = AssetFile.LoadOrCreatePreservingExisting(
                    Path.Combine(targetFolder, $"GC{titleId}.asset"));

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
        catch (InvalidDataException ex)
        {
            _onlineStatusLabel.Text =
                $"Cannot save this cover because an existing asset file is damaged. Restore that file from a backup, then try again. {ex.Message}";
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

    private enum ArtworkPlatform
    {
        Xbox360,
        OriginalXbox,
    }

    private sealed record ArtworkGameMatch(
        ArtworkPlatform Platform,
        string DisplayName,
        IReadOnlyList<string>? AlternateNames = null,
        string? ProviderTitleId = null,
        X360DbGameInfo? Xbox360Info = null);

    private sealed record ArtworkSlotResult(
        string Label,
        int SavedFolders,
        int TargetFolders,
        int SkippedFolders,
        string Source,
        string? Error)
    {
        public bool Succeeded =>
            Error is null && TargetFolders > 0 && SavedFolders + SkippedFolders == TargetFolders;
    }

    /// <summary>
    /// Uses exact platform-specific Title ID indexes. If the same ID exists in both archives,
    /// the user must choose the intended platform. A title-name guess is never used to decide
    /// between an Xbox 360 game and an Original Xbox game.
    /// </summary>
    private async Task<ArtworkGameMatch?> ResolveArtworkGameAsync(
        string titleId,
        string? fallbackGameName = null,
        bool allowInteractivePlatformChoice = true,
        CancellationToken cancellationToken = default)
    {
        X360DbGameInfo? xbox360 = null;
        IReadOnlyList<string> originalNames = Array.Empty<string>();
        string? originalXbox = null;
        Exception? xbox360Error = null;
        Exception? originalError = null;
        bool skipOriginalMetadata = AppSettings.IsUiTestMode &&
            string.Equals(Environment.GetEnvironmentVariable("AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA"), "1", StringComparison.Ordinal);

        async Task LookupXbox360Async()
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                xbox360 = await _x360Db.GetGameInfoAsync(titleId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                xbox360Error = ex;
            }
        }

        async Task LookupOriginalXboxAsync()
        {
            if (skipOriginalMetadata)
                return;
            try
            {
                originalNames = await _originalXbox.GetTitleNamesAsync(titleId, cancellationToken);
                originalXbox = originalNames.FirstOrDefault();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                originalError = ex;
            }
        }

        // Platform indexes are independent. Run both lookups at once so one slow endpoint
        // does not delay the other platform's metadata result.
        await Task.WhenAll(LookupXbox360Async(), LookupOriginalXboxAsync());

        bool has360 = !string.IsNullOrWhiteSpace(xbox360?.TitleFull);
        bool hasOriginal = !string.IsNullOrWhiteSpace(originalXbox);

        if (has360 && hasOriginal)
        {
            if (!allowInteractivePlatformChoice)
            {
                _onlineStatusLabel.Text =
                    $"Title ID {titleId} appears in both Xbox 360 and Original Xbox archives. " +
                    "This game was skipped in batch mode because its platform needs to be chosen manually.";
                return null;
            }

            var choice = MessageBox.Show(this,
                $"Title ID {titleId} appears in both platform archives:{Environment.NewLine}{Environment.NewLine}" +
                $"Yes: Xbox 360 - {xbox360!.TitleFull}{Environment.NewLine}" +
                $"No: Original Xbox - {originalXbox}{Environment.NewLine}" +
                "Cancel: stop without downloading.",
                "Choose game platform",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);
            return choice switch
            {
                DialogResult.Yes => new ArtworkGameMatch(
                    ArtworkPlatform.Xbox360, xbox360!.TitleFull!,
                    string.IsNullOrWhiteSpace(xbox360.TitleReduced) ? Array.Empty<string>() : new[] { xbox360.TitleReduced! },
                    Xbox360Info: xbox360),
                DialogResult.No => new ArtworkGameMatch(ArtworkPlatform.OriginalXbox, originalXbox!, originalNames),
                _ => null,
            };
        }

        if (has360)
            return new ArtworkGameMatch(
                ArtworkPlatform.Xbox360, xbox360!.TitleFull!,
                string.IsNullOrWhiteSpace(xbox360.TitleReduced) ? Array.Empty<string>() : new[] { xbox360.TitleReduced! },
                Xbox360Info: xbox360);
        if (hasOriginal)
            return new ArtworkGameMatch(ArtworkPlatform.OriginalXbox, originalXbox!, originalNames);

        // The Title ID remains the first choice. If both ID indexes miss, use only an
        // already-resolved exact title name. Batch mode supplies this without changing selection.
        string? selectedName = fallbackGameName;
        if (!string.IsNullOrWhiteSpace(selectedName))
        {
            string suffix = $" ({titleId})";
            if (selectedName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                selectedName = selectedName[..^suffix.Length];
        }

        if (string.IsNullOrWhiteSpace(selectedName) &&
            _gameSelector.SelectedItem is GameEntry selected &&
            selected.TitleId.Equals(titleId, StringComparison.OrdinalIgnoreCase) &&
            !selected.DisplayName.StartsWith("Unknown Title", StringComparison.OrdinalIgnoreCase))
        {
            int split = selected.DisplayName.LastIndexOf(" (", StringComparison.Ordinal);
            selectedName = split > 0 ? selected.DisplayName[..split] : selected.DisplayName;
        }

        if (!string.IsNullOrWhiteSpace(selectedName))
        {
            try
            {
                var nameMatches = await _originalXbox.FindTitleIdsByNameAsync(selectedName, cancellationToken);
                if (nameMatches.Count == 1)
                {
                    var fallback = nameMatches[0];
                    IReadOnlyList<string> aliases = await _originalXbox.GetTitleNamesAsync(fallback.TitleId, cancellationToken);
                    _onlineStatusLabel.Text =
                        $"Title ID {titleId} was not indexed. Exact game-name match resolved to Original Xbox Title ID {fallback.TitleId}.";
                    return new ArtworkGameMatch(
                        ArtworkPlatform.OriginalXbox,
                        aliases.FirstOrDefault() ?? fallback.Name,
                        aliases,
                        fallback.TitleId);
                }

                if (nameMatches.Count > 1)
                {
                    _onlineStatusLabel.Text =
                        $"Title ID {titleId} was not indexed. The exact name '{selectedName}' matches multiple Original Xbox IDs: " +
                        string.Join(", ", nameMatches.Select(match => match.TitleId)) +
                        ". Select or verify the correct Title ID before downloading.";
                    return null;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _onlineStatusLabel.Text =
                    $"Title ID {titleId} was not indexed, and Original Xbox name lookup failed: {ex.Message}";
                return null;
            }
        }

        if (xbox360Error is not null || originalError is not null)
        {
            string detail = string.Join(" | ", new[]
            {
                xbox360Error is null ? null : $"x360db: {xbox360Error.Message}",
                originalError is null ? null : $"MobCat: {originalError.Message}"
            }.Where(value => value is not null));
            _onlineStatusLabel.Text = $"Platform lookup failed for {titleId}. {detail}";
        }
        else
        {
            _onlineStatusLabel.Text =
                $"Title ID {titleId} was not found in the Xbox 360 or Original Xbox title indexes. No artwork was requested.";
        }

        return null;
    }

    private static string ArtworkFileName(string titleId, AssetType type) => type switch
    {
        AssetType.Background => $"BK{titleId}.asset",
        AssetType.Icon or AssetType.Banner => $"GL{titleId}.asset",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Only Icon, Banner and Background can be downloaded here.")
    };

    private static string ArtworkLabel(AssetType type) => type switch
    {
        AssetType.Icon => "Icon",
        AssetType.Banner => "Banner",
        AssetType.Background => "Background",
        _ => type.ToString()
    };

    private static bool HasValidArtworkSlot(string path, AssetType type)
    {
        if (!File.Exists(path))
            return false;

        var asset = AssetFile.LoadOrCreatePreservingExisting(path);
        using var image = asset.GetImage(type);
        return image is not null;
    }

    private async Task<ArtworkSlotResult> DownloadArtworkSlotAsync(
        string titleId,
        string providerTitleId,
        ArtworkPlatform platform,
        IReadOnlyList<string> folders,
        AssetType type,
        int stepNumber,
        string? providerGameName = null,
        IReadOnlyList<string>? alternateNames = null,
        X360DbGameInfo? cachedXbox360Info = null,
        CancellationToken cancellationToken = default)
    {
        string label = ArtworkLabel(type);
        string fileName = ArtworkFileName(titleId, type);
        var missingFolders = new List<string>();
        int skipped = 0;
        ArtworkNetworkOperation? operation = ArtworkNetworkDiagnostics.Current;

        foreach (string folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = Path.Combine(folder, fileName);
            try
            {
                bool hasValidArtwork = await Task.Run(
                    () => HasValidArtworkSlot(path, type),
                    cancellationToken);
                if (hasValidArtwork)
                {
                    skipped++;
                    operation?.LocalArtworkCacheHit(label);
                    continue;
                }

                missingFolders.Add(folder);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new ArtworkSlotResult(label, 0, folders.Count, skipped, "local cache",
                    $"Cannot verify the existing {label.ToLowerInvariant()} in {Path.GetFileName(folder)}: {ex.Message}");
            }
        }

        if (missingFolders.Count == 0)
            return new ArtworkSlotResult(label, 0, folders.Count, skipped, "local cache", null);

        ArtworkNetworkDiagnostics.Current?.Record("ArtworkDownloadStarted", new
        {
            titleId,
            providerTitleId,
            assetType = label,
            platform = platform.ToString(),
            targetFolders = missingFolders.Count
        });

        var downloadTimer = Stopwatch.StartNew();
        byte[]? bytes = null;
        string source = string.Empty;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (platform == ArtworkPlatform.Xbox360)
            {
                string providerType = type switch
                {
                    AssetType.Icon => "icon",
                    AssetType.Banner => "banner",
                    AssetType.Background => "background",
                    _ => throw new ArgumentOutOfRangeException(nameof(type))
                };

                Exception? x360DbFailure = null;
                try
                {
                    bytes = await _x360Db.DownloadArtworkAsync(
                        providerTitleId,
                        providerType,
                        cachedXbox360Info,
                        cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    x360DbFailure = ex;
                }

                source = "x360db / Xbox Marketplace archive";
                if ((bytes is null || x360DbFailure is not null) && type == AssetType.Icon)
                {
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        bytes = await _xboxUnity.DownloadIconAsync(providerTitleId, cancellationToken);
                        source = "XboxUnity fallback";
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        string x360Detail = x360DbFailure is null
                            ? "x360db had no icon"
                            : $"x360db failed: {x360DbFailure.Message}";
                        downloadTimer.Stop();
                        operation?.Record("ArtworkDownloadFailed", new
                        {
                            provider = source,
                            assetType = label,
                            durationMilliseconds = downloadTimer.Elapsed.TotalMilliseconds,
                            reason = ArtworkNetworkDiagnostics.SafeFailureMessage(ex)
                        });
                        return new ArtworkSlotResult(label, 0, folders.Count, skipped, source,
                            $"{x360Detail}; XboxUnity fallback failed: {ex.Message}");
                    }
                }
                else if (x360DbFailure is not null)
                {
                    downloadTimer.Stop();
                    operation?.Record("ArtworkDownloadFailed", new
                    {
                        provider = source,
                        assetType = label,
                        durationMilliseconds = downloadTimer.Elapsed.TotalMilliseconds,
                        reason = ArtworkNetworkDiagnostics.SafeFailureMessage(x360DbFailure)
                    });
                    return new ArtworkSlotResult(label, 0, folders.Count, skipped, source,
                        $"x360db could not retrieve {label.ToLowerInvariant()}: {x360DbFailure.Message}");
                }
            }
            else
            {
                source = type == AssetType.Banner
                    ? "LaunchBox Games Database"
                    : "MobCat Original Xbox archive with LaunchBox fallback";
                bytes = await _originalXboxArtwork.DownloadArtworkAsync(
                    providerTitleId,
                    type,
                    providerGameName,
                    alternateNames,
                    cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            downloadTimer.Stop();
            operation?.Record("ArtworkDownloadFailed", new
            {
                provider = source,
                assetType = label,
                durationMilliseconds = downloadTimer.Elapsed.TotalMilliseconds,
                reason = ArtworkNetworkDiagnostics.SafeFailureMessage(ex)
            });
            return new ArtworkSlotResult(label, 0, folders.Count, skipped, source, ex.Message);
        }

        downloadTimer.Stop();
        operation?.Record(bytes is null ? "ArtworkDownloadCompletedEmpty" : "ArtworkDownloadCompleted", new
        {
            provider = source,
            assetType = label,
            durationMilliseconds = downloadTimer.Elapsed.TotalMilliseconds,
            responseBytes = bytes?.LongLength ?? 0
        });

        if (bytes is null)
        {
            string error = platform == ArtworkPlatform.OriginalXbox && type == AssetType.Banner
                ? "No exact-platform Original Xbox banner was found in the LaunchBox Games Database. No cover or disc scan was substituted."
                : $"No {label.ToLowerInvariant()} image is listed by the available {platform} artwork sources.";
            return new ArtworkSlotResult(label, 0, folders.Count, skipped, source, error);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var processingTimer = Stopwatch.StartNew();
        try
        {
            await Task.Run(() =>
            {
                using var decoded = ImageIO.LoadBitmap(bytes);
                if (decoded.Width <= 0 || decoded.Height <= 0)
                    throw new InvalidDataException("The provider response decoded to an empty image.");
            }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            processingTimer.Stop();
            operation?.Record("ArtworkImageProcessingFailed", new
            {
                assetType = label,
                durationMilliseconds = processingTimer.Elapsed.TotalMilliseconds,
                reason = ArtworkNetworkDiagnostics.SafeFailureMessage(ex)
            });
            return new ArtworkSlotResult(label, 0, folders.Count, skipped, source, ex.Message);
        }
        processingTimer.Stop();
        operation?.Record("ArtworkImageProcessingCompleted", new
        {
            assetType = label,
            durationMilliseconds = processingTimer.Elapsed.TotalMilliseconds,
            responseBytes = bytes.LongLength
        });

        int saved = 0;
        var failures = new List<string>();
        foreach (string folder in missingFolders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = Path.Combine(folder, fileName);
            SemaphoreSlim fileLock = _artworkAssetFileLocks.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
            await fileLock.WaitAsync(cancellationToken);
            try
            {
                // Icon and Banner share GL{TitleId}.asset. The lock and second check prevent
                // parallel downloads from overwriting each other's newly-written image slot.
                bool alreadyWritten = await Task.Run(
                    () => HasValidArtworkSlot(path, type),
                    cancellationToken);
                if (alreadyWritten)
                {
                    skipped++;
                    operation?.LocalArtworkCacheHit(label);
                    operation?.Record("ArtworkLocalCacheHitAfterConcurrentWrite", new { assetType = label });
                    continue;
                }

                var writeTimer = Stopwatch.StartNew();
                await Task.Run(() =>
                {
                    var target = AssetFile.LoadOrCreatePreservingExisting(path);
                    using var image = ImageIO.LoadBitmap(bytes);
                    target.ReplaceImage(type, image, _useCompression);
                    target.Save(path);
                }, cancellationToken);
                writeTimer.Stop();

                saved++;
                operation?.Record("ArtworkSavedToCache", new
                {
                    assetType = label,
                    assetFileName = fileName,
                    durationMilliseconds = writeTimer.Elapsed.TotalMilliseconds,
                    responseBytes = bytes.LongLength
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add($"{Path.GetFileName(folder)} ({ex.Message})");
            }
            finally
            {
                fileLock.Release();
            }
        }

        string? detail = failures.Count == 0
            ? null
            : $"Failed: {string.Join("; ", failures.Take(3))}";
        return new ArtworkSlotResult(label, saved, folders.Count, skipped, source, detail);
    }

    private async Task DownloadAllArtworkAsync()
    {
        if (Interlocked.CompareExchange(ref _allArtworkDownloadRunning, 1, 0) != 0)
        {
            _artworkDownloadCts?.Cancel();
            _onlineStatusLabel.Text = "Cancelling artwork downloads...";
            return;
        }

        string clickedTitleId = _titleIdBox.Text.Trim();
        using var cancellation = new CancellationTokenSource();
        _artworkDownloadCts = cancellation;
        ArtworkNetworkOperationScope diagnosticScope = ArtworkNetworkDiagnostics.Begin(
            clickedTitleId,
            workflow: "DownloadAllArtwork",
            startEvent: "DownloadAllArtworkClicked");
        ArtworkNetworkOperation operation = diagnosticScope.Operation;
        string outcome = "failed";
        _downloadAllArtworkSucceeded = false;
        bool showSuccessState = false;

        _downloadAllArtworkButton.Enabled = true;
        _downloadAllArtworkButton.Text = "Cancel Download";
        _getScreenshotsButton.Enabled = false;

        try
        {
            var initializationTimer = Stopwatch.StartNew();
            string titleId = clickedTitleId;
            if (!IsHex8(titleId))
            {
                _onlineStatusLabel.Text = "Enter an 8-character hexadecimal Title ID before downloading artwork.";
                outcome = "invalid Title ID";
                return;
            }

            cancellation.Token.ThrowIfCancellationRequested();
            var folders = FindAllGameFolders(out string error);
            if (folders.Count == 0)
            {
                _onlineStatusLabel.Text = error;
                outcome = "no GameData folders";
                return;
            }

            initializationTimer.Stop();
            operation.Record("ArtworkOperationInitializationCompleted", new
            {
                durationMilliseconds = initializationTimer.Elapsed.TotalMilliseconds,
                targetFolderCount = folders.Count
            });

            _onlineStatusLabel.Text = $"Checking Xbox platform and artwork providers for {titleId}...";
            var match = await ResolveArtworkGameAsync(titleId, cancellationToken: cancellation.Token);
            if (match is null)
            {
                outcome = "provider lookup failed or title was ambiguous";
                return;
            }

            AssetType[] slots = { AssetType.Icon, AssetType.Banner, AssetType.Background };
            _onlineStatusLabel.Text = $"Downloading 3 artwork types for {match.DisplayName} ({titleId})...";
            int completedSlots = 0;

            async Task<ArtworkSlotResult> DownloadSlotAsync(AssetType type, int index)
            {
                try
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    ArtworkSlotResult result = await DownloadArtworkSlotAsync(
                        titleId,
                        match.ProviderTitleId ?? titleId,
                        match.Platform,
                        folders,
                        type,
                        index,
                        match.DisplayName,
                        match.AlternateNames,
                        match.Xbox360Info,
                        cancellation.Token);

                    int completed = Interlocked.Increment(ref completedSlots);
                    operation.Record("ArtworkSlotCompleted", new
                    {
                        assetType = result.Label,
                        savedFolders = result.SavedFolders,
                        skippedFolders = result.SkippedFolders,
                        targetFolders = result.TargetFolders,
                        source = result.Source,
                        error = ArtworkNetworkDiagnostics.SafeFailureText(result.Error),
                        completedSlots = completed,
                        totalSlots = slots.Length
                    });

                    if (!IsDisposed && !Disposing)
                    {
                        _onlineStatusLabel.Text = result.Error is null
                            ? $"{result.Label}: {(result.SavedFolders > 0 ? $"saved to {result.SavedFolders} folder(s)" : "already valid")}. {completed}/{slots.Length} complete."
                            : $"{result.Label}: {result.Error} ({completed}/{slots.Length}).";
                    }
                    return result;
                }
                catch (OperationCanceledException) when (cancellation.Token.IsCancellationRequested)
                {
                    return new ArtworkSlotResult(
                        ArtworkLabel(type), 0, folders.Count, 0, "cancelled", "Cancelled.");
                }
                catch (Exception ex)
                {
                    int completed = Interlocked.Increment(ref completedSlots);
                    operation.Record("ArtworkSlotFailed", new
                    {
                        assetType = ArtworkLabel(type),
                        reason = ArtworkNetworkDiagnostics.SafeFailureMessage(ex),
                        completedSlots = completed,
                        totalSlots = slots.Length
                    });
                    if (!IsDisposed && !Disposing)
                        _onlineStatusLabel.Text = $"{ArtworkLabel(type)} failed: {ex.Message} ({completed}/{slots.Length}).";
                    return new ArtworkSlotResult(
                        ArtworkLabel(type), 0, folders.Count, 0, "", ex.Message);
                }
            }

            // The three artwork types are independent. GL files are protected by a per-file
            // save lock inside DownloadArtworkSlotAsync because Icon and Banner share the same
            // asset container.
            ArtworkSlotResult[] results = await Task.WhenAll(
                slots.Select((type, index) => DownloadSlotAsync(type, index + 1)));

            if (!IsDisposed && !Disposing)
            {
                var displayTimer = Stopwatch.StartNew();
                LoadBackgroundAsset(createIfMissing: false);
                LoadIconBannerAsset(createIfMissing: false);
                displayTimer.Stop();
                operation.Record("ArtworkDisplayedInApplication", new
                {
                    displayedAtUtc = DateTimeOffset.UtcNow,
                    durationMilliseconds = displayTimer.Elapsed.TotalMilliseconds,
                    loadedAssetTypes = results
                        .Where(result => result.SavedFolders > 0 || result.SkippedFolders > 0)
                        .Select(result => result.Label)
                        .ToArray()
                });
            }

            int savedSlots = results.Count(result => result.SavedFolders > 0);
            int skippedSlots = results.Count(result =>
                result.TargetFolders > 0 && result.SavedFolders == 0 &&
                result.SkippedFolders == result.TargetFolders);
            int failedSlots = results.Count(result => !result.Succeeded);
            showSuccessState = !cancellation.IsCancellationRequested &&
                results.Length == slots.Length &&
                failedSlots == 0;
            string summary = $"Download All Artwork finished for {match.DisplayName} ({titleId}): " +
                $"{savedSlots} downloaded, {skippedSlots} already valid, {failedSlots} unavailable or failed.";
            var failures = results.Where(result => !result.Succeeded)
                .Select(result => $"{result.Label}: {result.Error ?? "No valid image was saved."}")
                .ToArray();

            if (cancellation.IsCancellationRequested)
            {
                bool titleChanged = !titleId.Equals(_titleIdBox.Text.Trim(), StringComparison.OrdinalIgnoreCase);
                outcome = titleChanged ? "cancelled because the selected Title ID changed" : "cancelled by user";
                _onlineStatusLabel.Text =
                    $"Artwork downloads {outcome}. {savedSlots} artwork type(s) downloaded, " +
                    $"{skippedSlots} were already valid, and {failedSlots} were unavailable or cancelled. " +
                    "Completed downloads were kept.";
            }
            else
            {
                outcome = failures.Length == 0 ? "completed successfully" : "completed with provider or save failures";
                _onlineStatusLabel.Text = failures.Length == 0
                    ? summary
                    : summary + " " + string.Join(" | ", failures);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            showSuccessState = false;
            bool titleChanged = !clickedTitleId.Equals(_titleIdBox.Text.Trim(), StringComparison.OrdinalIgnoreCase);
            outcome = titleChanged ? "cancelled because the selected Title ID changed" : "cancelled by user";
            if (!IsDisposed && !Disposing)
                _onlineStatusLabel.Text = $"Artwork downloads {outcome}. Any completed artwork was kept.";
        }
        catch (Exception ex)
        {
            showSuccessState = false;
            outcome = "failed: " + ex.GetType().Name;
            if (!IsDisposed && !Disposing)
                _onlineStatusLabel.Text = FileOperationError.Format(ex, "download all artwork");
        }
        finally
        {
            operation.Record("ArtworkOperationFinalized", new
            {
                outcome,
                diagnosticLog = ArtworkNetworkDiagnostics.DefaultLogPath
            });
            await operation.CompleteAsync(outcome);
            diagnosticScope.Dispose();

            if (ReferenceEquals(_artworkDownloadCts, cancellation))
                _artworkDownloadCts = null;
            cancellation.Dispose();

            Interlocked.Exchange(ref _allArtworkDownloadRunning, 0);
            if (!IsDisposed && !Disposing)
            {
                _downloadAllArtworkSucceeded = showSuccessState;
                _downloadAllArtworkButton.Enabled = true;
                _downloadAllArtworkButton.Text = showSuccessState
                    ? "Download Complete"
                    : "Download All Artwork";
                ApplyButtonTheme(_downloadAllArtworkButton);
                _getScreenshotsButton.Enabled = true;
            }
        }

        if (showSuccessState)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1800));
            if (!IsDisposed && !Disposing)
            {
                _downloadAllArtworkSucceeded = false;
                _downloadAllArtworkButton.Text = "Download All Artwork";
                ApplyButtonTheme(_downloadAllArtworkButton);
            }
        }
    }

    private void CancelArtworkDownloadForTitleChange()
    {
        bool cancelled = false;
        CancellationTokenSource? downloadCancellation = _artworkDownloadCts;
        if (downloadCancellation is not null && !downloadCancellation.IsCancellationRequested)
        {
            downloadCancellation.Cancel();
            cancelled = true;
        }

        CancellationTokenSource? coverSearchCancellation = _coverSearchCts;
        if (coverSearchCancellation is not null && !coverSearchCancellation.IsCancellationRequested)
        {
            coverSearchCancellation.Cancel();
            cancelled = true;
        }

        if (cancelled && !IsDisposed && !Disposing)
            _onlineStatusLabel.Text = "Cancelling artwork retrieval because the selected game changed...";
    }

    private async Task<string?> ResolveGameNameAsync(string titleId, ArtworkPlatform platform)
    {
        if (_gameSelector.SelectedItem is GameEntry entry &&
            entry.TitleId.Equals(titleId, StringComparison.OrdinalIgnoreCase) &&
            !entry.DisplayName.StartsWith("Unknown Title", StringComparison.OrdinalIgnoreCase))
        {
            int splitIndex = entry.DisplayName.LastIndexOf(" (", StringComparison.Ordinal);
            return splitIndex > 0 ? entry.DisplayName[..splitIndex] : entry.DisplayName;
        }

        if (platform == ArtworkPlatform.Xbox360)
        {
            var info = await _x360Db.GetGameInfoAsync(titleId);
            return info?.TitleFull;
        }

        return await _originalXbox.GetTitleNameAsync(titleId);
    }

    /// <summary>
    /// Uses the platform-specific screenshot archive first (x360db/Marketplace gallery or
    /// MobCat Original Xbox screenshot archive). IGDB is a credentialed fallback, not the
    /// primary Xbox screenshot provider.
    /// </summary>
    private async Task FetchScreenshotsAsync(
        string? requestedTitleId = null,
        IReadOnlyList<string>? requestedFolders = null,
        Action<ScreenshotBatchProgressUpdate>? reportProgress = null,
        CancellationToken cancellationToken = default,
        string? fallbackGameName = null)
    {
        string titleId = requestedTitleId ?? _titleIdBox.Text.Trim();
        bool batchMode = reportProgress is not null;
        bool batchProgressFinished = false;

        void ReportBatchProgress(
            string stage,
            int percent,
            int processedItems = 0,
            int totalItems = 0,
            string? detail = null,
            bool terminal = false)
        {
            if (reportProgress is null)
                return;

            reportProgress(new ScreenshotBatchProgressUpdate(
                titleId,
                stage,
                Math.Clamp(percent, 0, 100),
                processedItems,
                totalItems,
                detail ?? stage));
            if (terminal)
                batchProgressFinished = true;
        }

        if (!IsHex8(titleId))
        {
            _onlineStatusLabel.Text = "Enter an 8-character hexadecimal Title ID before fetching screenshots.";
            ReportBatchProgress("Failed", 100, detail: _onlineStatusLabel.Text, terminal: true);
            return;
        }

        List<string> folders;
        if (requestedFolders is not null)
        {
            folders = requestedFolders.ToList();
        }
        else
        {
            folders = FindAllGameFolders(out string error);
            if (folders.Count == 0)
            {
                _onlineStatusLabel.Text = error;
                ReportBatchProgress("Failed", 100, detail: error, terminal: true);
                return;
            }
        }

        if (folders.Count == 0)
        {
            _onlineStatusLabel.Text = $"No GameData folders were found for {titleId}.";
            ReportBatchProgress("Failed", 100, detail: _onlineStatusLabel.Text, terminal: true);
            return;
        }

        var foldersNeedingScreenshots = new List<string>();
        var expectedScreenshotCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int existingScreenshotFolders = 0;
        int checkedFolders = 0;
        foreach (string folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = Path.Combine(folder, $"SS{titleId}.asset");
            if (!File.Exists(path))
            {
                expectedScreenshotCounts[folder] = 0;
                foldersNeedingScreenshots.Add(folder);
                continue;
            }

            try
            {
                var existing = AssetFile.LoadOrCreatePreservingExisting(path);
                int screenshotCount = CountScreenshotSlots(existing);
                expectedScreenshotCounts[folder] = screenshotCount;

                // A folder is complete only when all 20 slots contain decodable images.
                // Keep partial assets in the update list so missing screenshots are filled.
                if (screenshotCount == 20)
                    existingScreenshotFolders++;
                else
                    foldersNeedingScreenshots.Add(folder);

                checkedFolders++;
                ReportBatchProgress(
                    "Checking existing screenshot assets",
                    2 + (int)Math.Round(3d * checkedFolders / folders.Count),
                    checkedFolders,
                    folders.Count,
                    $"Checking screenshot assets {checkedFolders}/{folders.Count} folders");
            }
            catch (Exception ex)
            {
                _onlineStatusLabel.Text = $"Existing screenshot asset could not be verified in {Path.GetFileName(folder)}: {ex.Message}";
                ReportBatchProgress("Failed", 100, detail: _onlineStatusLabel.Text, terminal: true);
                return;
            }
        }

        if (foldersNeedingScreenshots.Count == 0)
        {
            if (!batchMode)
                LoadScreenshotsAsset(createIfMissing: false);
            int visibleCount = !batchMode && _loadedScreenshotsFile is not null
                ? CountScreenshotSlots(_loadedScreenshotsFile)
                : 20;
            _onlineStatusLabel.Text = batchMode
                ? $"All 20 screenshot slots are already populated for {titleId}."
                : $"All 20 screenshot slots are populated in all {existingScreenshotFolders} matching folders. " +
                    $"The Screenshot tab reopened {visibleCount} screenshot(s).";
            ReportBatchProgress("Already complete", 100, 20, 20, _onlineStatusLabel.Text, terminal: true);
            return;
        }

        if (!batchMode)
            _getScreenshotsButton.Enabled = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _onlineStatusLabel.Text = $"Resolving platform for {titleId}...";
            ReportBatchProgress("Resolving platform", 6, detail: _onlineStatusLabel.Text);
            var match = await ResolveArtworkGameAsync(
                titleId,
                fallbackGameName,
                allowInteractivePlatformChoice: !batchMode,
                cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (match is null)
                return;

            var images = new List<byte[]>();
            string source = "Primary screenshot provider";
            int invalidImages = 0;
            int? primaryGalleryCount = null;
            string? primaryProviderIssue = null;
            int igdbImagesDownloaded = 0;
            bool igdbSupplementAttempted = false;
            string? igdbSupplementIssue = null;

            try
            {
                if (match.Platform == ArtworkPlatform.Xbox360)
                {
                    source = "x360db Xbox Marketplace gallery";
                    X360DbGameInfo? info = await _x360Db.GetGameInfoAsync(titleId, cancellationToken);
                    var gallery = info?.Artwork?.Gallery ?? Array.Empty<string>();
                    primaryGalleryCount = gallery.Count;
                    string[] galleryUrls = gallery.Take(20).ToArray();
                    _onlineStatusLabel.Text = $"Downloading Xbox 360 screenshots for {match.DisplayName} from x360db...";
                    ReportBatchProgress(
                        "Downloading screenshots",
                        8,
                        0,
                        galleryUrls.Length,
                        galleryUrls.Length == 0 ? "No x360db gallery images were listed." : $"Downloading screenshots 0/{galleryUrls.Length}");
                    using var downloadThrottle = new SemaphoreSlim(4, 4);
                    int galleryDownloadsCompleted = 0;
                    var galleryDownloads = galleryUrls.Select(async imageUrl =>
                    {
                        bool entered = false;
                        try
                        {
                            await downloadThrottle.WaitAsync(cancellationToken);
                            entered = true;
                            cancellationToken.ThrowIfCancellationRequested();
                            byte[]? bytes = await Task.Run(() => _x360Db.DownloadGalleryImageAsync(imageUrl, cancellationToken), cancellationToken);
                            return (Bytes: bytes, Failed: false);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception)
                        {
                            // One failed gallery item must not prevent the remaining requests from completing.
                            return (Bytes: (byte[]?)null, Failed: true);
                        }
                        finally
                        {
                            if (entered)
                                downloadThrottle.Release();
                            int completed = Interlocked.Increment(ref galleryDownloadsCompleted);
                            int percent = galleryUrls.Length == 0
                                ? 53
                                : 8 + (int)Math.Round(45d * completed / galleryUrls.Length);
                            ReportBatchProgress(
                                "Downloading screenshots",
                                percent,
                                completed,
                                galleryUrls.Length,
                                $"Downloading screenshots {completed}/{galleryUrls.Length}");
                        }
                    }).ToArray();

                    // Task.WhenAll returns results in task-array order, preserving the provider's gallery order.
                    foreach (var result in await Task.WhenAll(galleryDownloads))
                    {
                        if (result.Bytes is not null)
                            images.Add(result.Bytes);
                        if (result.Failed)
                            invalidImages++;
                    }
                }
                else
                {
                    source = "MobCat Original Xbox screenshot archive";
                    _onlineStatusLabel.Text = $"Downloading Original Xbox screenshots for {match.DisplayName} from MobCat...";
                    ReportBatchProgress("Downloading screenshots", 8, detail: "Downloading the Original Xbox screenshot archive...");
                    var batch = await Task.Run(
                        () => _originalXboxArtwork.DownloadScreenshotsAsync(
                            match.ProviderTitleId ?? titleId, 20, cancellationToken),
                        cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    images.AddRange(batch.Images);
                    invalidImages += batch.InvalidImages + batch.FailedRequests;
                    ReportBatchProgress(
                        "Downloading screenshots",
                        53,
                        batch.Images.Count,
                        batch.Images.Count,
                        $"Downloaded screenshots {batch.Images.Count}/{batch.Images.Count}");
                }

            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // A primary archive outage must not prevent the configured IGDB fallback
                // from supplying screenshots for the already-resolved platform and title.
                primaryProviderIssue = $"{match.Platform} primary screenshot provider failed: {ex.Message}";
            }

            // Supplement short primary galleries with IGDB when configured. Its results are
            // still restricted to the selected Xbox platform and exact provider-backed names.
            var igdb = GetIgdbClient();
            bool igdbHasCredentials = igdb.HasCredentials;
            if (images.Count < 20 && igdbHasCredentials)
            {
                string gameName = match.DisplayName;
                if (string.IsNullOrWhiteSpace(gameName))
                {
                    igdbSupplementIssue =
                        $"The {match.Platform} title name could not be resolved for IGDB supplemental screenshots.";
                }
                else
                {
                    igdbSupplementAttempted = true;
                    _onlineStatusLabel.Text = $"Searching IGDB for additional {match.Platform} screenshots of {gameName}...";
                    int platformId = match.Platform == ArtworkPlatform.Xbox360
                        ? IgdbClient.Xbox360PlatformId
                        : IgdbClient.OriginalXboxPlatformId;
                    var candidateNames = new List<string> { gameName };
                    if (match.AlternateNames is not null)
                        candidateNames.AddRange(match.AlternateNames);

                    try
                    {
                        var igdbResults = await igdb.SearchScreenshotsAsync(
                            gameName,
                            maxResults: 20,
                            platformId: platformId,
                            candidateNames: candidateNames,
                            cancellationToken: cancellationToken);

                        using var igdbThrottle = new SemaphoreSlim(4, 4);
                        int igdbDownloadsCompleted = 0;
                        var igdbDownloads = igdbResults.Select(async shot =>
                        {
                            bool entered = false;
                            try
                            {
                                await igdbThrottle.WaitAsync(cancellationToken);
                                entered = true;
                                cancellationToken.ThrowIfCancellationRequested();
                                byte[] bytes = await igdb.DownloadImageAsync(shot.ImageId, cancellationToken: cancellationToken);
                                return (Bytes: (byte[]?)bytes, Failed: false);
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception)
                            {
                                // One unavailable IGDB image must not discard valid gallery results.
                                return (Bytes: (byte[]?)null, Failed: true);
                            }
                            finally
                            {
                                if (entered)
                                    igdbThrottle.Release();
                                int completed = Interlocked.Increment(ref igdbDownloadsCompleted);
                                int percent = igdbResults.Count == 0
                                    ? 68
                                    : 53 + (int)Math.Round(15d * completed / igdbResults.Count);
                                ReportBatchProgress(
                                    "Downloading supplemental screenshots",
                                    percent,
                                    completed,
                                    igdbResults.Count,
                                    $"Downloading supplemental screenshots {completed}/{igdbResults.Count}");
                            }
                        }).ToArray();

                        foreach (var result in await Task.WhenAll(igdbDownloads))
                        {
                            if (result.Bytes is not null)
                            {
                                images.Add(result.Bytes);
                                igdbImagesDownloaded++;
                            }
                            if (result.Failed)
                                invalidImages++;
                        }

                        if (igdbImagesDownloaded > 0)
                            source += " + IGDB supplemental screenshots";
                        else
                            igdbSupplementIssue = "IGDB returned no additional verified screenshots.";
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // Keep valid primary-provider screenshots when IGDB is unavailable,
                        // returns malformed data, or cannot decode a supplemental image.
                        igdbSupplementIssue = ex switch
                        {
                            HttpRequestException => "IGDB supplemental lookup failed. Check its credentials and connection.",
                            OperationCanceledException => "IGDB supplemental lookup timed out.",
                            _ => $"IGDB supplemental lookup failed: {ex.Message}"
                        };
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (images.Count == 0)
            {
                string providerIssues = string.Join(" ", new[] { primaryProviderIssue, igdbSupplementIssue }
                    .Where(issue => !string.IsNullOrWhiteSpace(issue)));
                _onlineStatusLabel.Text = invalidImages > 0
                    ? $"No usable screenshots were found from {source}. {invalidImages} image download(s) failed validation. {providerIssues}".Trim()
                    : !string.IsNullOrWhiteSpace(providerIssues)
                        ? $"No screenshots are available for {match.DisplayName}. {providerIssues}"
                        : !igdbHasCredentials
                            ? $"No screenshots were available from {source}. IGDB fallback requires a Client ID and Secret in Settings."
                            : $"No screenshots are available for {match.DisplayName} from the configured providers.";
                return;
            }

            if (requestedTitleId is null &&
                !titleId.Equals(_titleIdBox.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                _onlineStatusLabel.Text = "The selected game changed while screenshots were downloading. Nothing was saved.";
                return;
            }

            if (images.Count == 0)
            {
                _onlineStatusLabel.Text = invalidImages > 0
                    ? $"No usable screenshots were found for {match.DisplayName}. {invalidImages} image download(s) failed validation."
                    : $"No screenshots are available for {match.DisplayName} from the configured providers.";
                return;
            }

            ReportBatchProgress(
                "Formatting screenshots",
                68,
                0,
                images.Count,
                $"Preparing {images.Count} downloaded screenshot image(s)...");
            var preparedScreenshotImages = await Task.Run(
                () => PrepareScreenshotImages(
                    images,
                    _useCompression,
                    (processed, total) =>
                    {
                        int percent = total == 0
                            ? 88
                            : 68 + (int)Math.Round(20d * processed / total);
                        ReportBatchProgress(
                            "Formatting screenshots",
                            percent,
                            processed,
                            total,
                            $"Formatting screenshots {processed}/{total}");
                    },
                    cancellationToken),
                cancellationToken);
            invalidImages += preparedScreenshotImages.InvalidImages;
            if (preparedScreenshotImages.Count == 0)
            {
                _onlineStatusLabel.Text =
                    $"The screenshot provider returned {images.Count} image response(s), but none could be converted into Aurora textures.";
                return;
            }

            int savedFolders = 0;
            int screenshotsAdded = 0;
            int duplicateScreenshotsSkipped = preparedScreenshotImages.DuplicateImages;
            var saveFailures = new List<string>();
            ReportBatchProgress(
                "Saving screenshot assets",
                90,
                0,
                foldersNeedingScreenshots.Count,
                $"Saving screenshots to {foldersNeedingScreenshots.Count} matching folder(s)...");
            await Task.Run(() =>
            {
            int completedFolders = 0;
            foreach (string folder in foldersNeedingScreenshots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = Path.Combine(folder, $"SS{titleId}.asset");
                bool folderSaved = false;

                // Read and merge the latest asset instead of comparing it with a fingerprint
                // captured after the network request. This preserves screenshots added while
                // the provider was downloading and avoids rejecting a valid merge as stale.
                for (int attempt = 1; attempt <= 3 && !folderSaved; attempt++)
                {
                    try
                    {
                        string? fingerprintBeforeMerge = FileFingerprint.Compute(path);
                        var asset = AssetFile.LoadOrCreatePreservingExisting(path);
                        ScreenshotMergeResult merge = AppendPreparedScreenshotImages(
                            asset,
                            preparedScreenshotImages.Asset,
                            preparedScreenshotImages.Fingerprints);
                        int expectedCount = merge.TotalCount;

                        // If another process changed the file while it was being read/merged,
                        // discard this in-memory copy and retry from the new on-disk contents.
                        string? fingerprintBeforeSave = FileFingerprint.Compute(path);
                        if (!string.Equals(fingerprintBeforeMerge, fingerprintBeforeSave, StringComparison.Ordinal))
                        {
                            if (attempt < 3)
                                continue;

                            throw new IOException(
                                "The screenshot asset kept changing while Aurorix prepared the update. " +
                                "No screenshots were written to this folder. Retry after the other write finishes.");
                        }

                        if (merge.AddedCount > 0)
                            asset.Save(path);

                        // Reopen the destination and decode every populated screenshot slot,
                        // including screenshots that existed before this fetch.
                        var persisted = AssetFile.Load(path);
                        if (persisted.HadDamage)
                            throw new InvalidDataException("The saved screenshot asset was reported as damaged when reopened.");

                        int reopenedCount = CountScreenshotSlots(persisted);
                        if (reopenedCount != expectedCount)
                            throw new InvalidDataException($"Expected {expectedCount} valid screenshot(s) after saving, but reopened {reopenedCount}.");

                        expectedScreenshotCounts[folder] = expectedCount;
                        screenshotsAdded += merge.AddedCount;
                        duplicateScreenshotsSkipped += merge.DuplicateCount;
                        savedFolders++;
                        folderSaved = true;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        saveFailures.Add($"{Path.GetFileName(folder)} ({ex.Message})");
                        break;
                    }
                }

                completedFolders++;
                ReportBatchProgress(
                    "Saving screenshot assets",
                    90 + (int)Math.Round(9d * completedFolders / foldersNeedingScreenshots.Count),
                    completedFolders,
                    foldersNeedingScreenshots.Count,
                    $"Saved and verified folders {completedFolders}/{foldersNeedingScreenshots.Count}");
            }
            }, CancellationToken.None);

            string tabReadStatus = "";
            if (!batchMode)
            {
                string? firstGameFolder = FindGameFolder(out _);
                LoadScreenshotsAsset(createIfMissing: false);
                int screenshotsVisibleInTab = _loadedScreenshotsFile is null
                    ? 0
                    : CountScreenshotSlots(_loadedScreenshotsFile);
                string expectedTabAssetPath = firstGameFolder is null
                    ? ""
                    : Path.Combine(firstGameFolder, $"SS{titleId}.asset");

                // Verify the exact file read by the Screenshot tab, even if that folder
                // originally had a partial set and was not considered empty.
                if (firstGameFolder is not null &&
                    !string.Equals(_loadedScreenshotsPath, expectedTabAssetPath, StringComparison.OrdinalIgnoreCase))
                {
                    saveFailures.Add(
                        $"The Screenshot tab is reading '{_loadedScreenshotsPath ?? "(no asset loaded)"}' instead of '{expectedTabAssetPath}'.");
                }
                else if (firstGameFolder is not null &&
                    expectedScreenshotCounts.TryGetValue(firstGameFolder, out int expectedTabCount) &&
                    screenshotsVisibleInTab != expectedTabCount)
                {
                    saveFailures.Add(
                        $"The Screenshot tab reopened {screenshotsVisibleInTab} screenshot(s), but {expectedTabCount} were expected from {Path.GetFileName(firstGameFolder)}.");
                }

                tabReadStatus = _loadedScreenshotsPath is null
                    ? " The Screenshot tab could not reopen an asset."
                    : $" The Screenshot tab reopened {screenshotsVisibleInTab} screenshot(s) from {Path.GetFileName(Path.GetDirectoryName(_loadedScreenshotsPath))}.";
            }
            var sourceNotes = new List<string>();
            if (!string.IsNullOrWhiteSpace(primaryProviderIssue))
                sourceNotes.Add(primaryProviderIssue);
            if (primaryGalleryCount is int galleryCount && galleryCount < 20)
                sourceNotes.Add($"x360db currently lists {galleryCount} Xbox Marketplace gallery screenshot(s)");
            if (igdbImagesDownloaded > 0)
                sourceNotes.Add($"IGDB supplied {igdbImagesDownloaded} supplemental image(s)");
            else if (images.Count < 20 && !igdbHasCredentials)
                sourceNotes.Add("IGDB supplemental screenshots are not configured in Settings");
            else if (igdbSupplementAttempted && igdbImagesDownloaded == 0 && !string.IsNullOrWhiteSpace(igdbSupplementIssue))
                sourceNotes.Add(igdbSupplementIssue);
            if (invalidImages > 0)
                sourceNotes.Add($"{invalidImages} screenshot download or validation failure(s)");
            if (duplicateScreenshotsSkipped > 0)
                sourceNotes.Add($"skipped {duplicateScreenshotsSkipped} duplicate image(s)");

            string sourceNote = sourceNotes.Count > 0
                ? " " + string.Join(". ", sourceNotes) + "."
                : "";
            string savedSummary = screenshotsAdded > 0
                ? $"Added and verified {screenshotsAdded} new screenshot slot(s) from {source}."
                : "No new screenshot slots were needed because the downloaded images were already present.";

            _onlineStatusLabel.Text = savedFolders == foldersNeedingScreenshots.Count && saveFailures.Count == 0
                ? savedSummary + $" Verified {savedFolders} folder(s)." +
                    (existingScreenshotFolders > 0 ? $" Kept complete screenshot sets in {existingScreenshotFolders} other folder(s)." : "") +
                    sourceNote + tabReadStatus
                : savedSummary + $" Verified {savedFolders}/{foldersNeedingScreenshots.Count} folders." +
                    (existingScreenshotFolders > 0 ? $" Kept complete screenshot sets in {existingScreenshotFolders} other folder(s)." : "") +
                    " " + string.Join("; ", saveFailures.Take(3)) + sourceNote + tabReadStatus;

            ReportBatchProgress(
                saveFailures.Count == 0 && savedFolders == foldersNeedingScreenshots.Count ? "Complete" : "Failed",
                100,
                images.Count,
                images.Count,
                _onlineStatusLabel.Text,
                terminal: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _onlineStatusLabel.Text = $"Screenshot retrieval for {titleId} was cancelled.";
            ReportBatchProgress("Cancelled", 100, detail: _onlineStatusLabel.Text, terminal: true);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            _onlineStatusLabel.Text =
                "IGDB authentication failed. Check the Twitch Client ID and Client Secret in Settings, then retry screenshots.";
            ReportBatchProgress("Failed", 100, detail: _onlineStatusLabel.Text, terminal: true);
        }
        catch (HttpRequestException ex)
        {
            _onlineStatusLabel.Text = $"A screenshot provider could not be reached: {ex.Message}";
            ReportBatchProgress("Failed", 100, detail: _onlineStatusLabel.Text, terminal: true);
        }
        catch (TaskCanceledException ex)
        {
            _onlineStatusLabel.Text = $"Screenshot retrieval timed out: {ex.Message}";
            ReportBatchProgress("Failed", 100, detail: _onlineStatusLabel.Text, terminal: true);
        }
        catch (Exception ex)
        {
            _onlineStatusLabel.Text = FileOperationError.Format(ex, "fetch and save screenshots");
            ReportBatchProgress("Failed", 100, detail: _onlineStatusLabel.Text, terminal: true);
        }
        finally
        {
            if (reportProgress is not null && !batchProgressFinished)
                ReportBatchProgress("Failed", 100, detail: _onlineStatusLabel.Text, terminal: true);

            if (!batchMode && !IsDisposed && !Disposing)
                _getScreenshotsButton.Enabled = true;
        }
    }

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
