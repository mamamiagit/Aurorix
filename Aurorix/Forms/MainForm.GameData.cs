using System.Collections.Concurrent;
using System.Data;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Aurorix.AssetFormat;

namespace Aurorix.Forms;

public sealed partial class MainForm
{
    private string? _selectedGameTitleId;
    private bool _suppressGameSelectionChanged;
    private int _missingArtworkScanRunning;
    private int _gameScanRunning;
    private int _batchScreenshotDownloadRunning;

    private Control BuildSharedHeader()
    {
        var container = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(12, 8, 12, 8), Margin = Padding.Empty };

        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };

        row.Controls.Add(new Label { Text = "GameData folder:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        _gameDataPathBox.Width = 320;
        row.Controls.Add(_gameDataPathBox);
        var browseGameData = new Button { Name = "BrowseGameDataFolder", Text = "Browse", AutoSize = true };
        SetCompactButtonIcon(browseGameData, AurorixIcon.Folder);
        browseGameData.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "Select the Aurora GameData folder" };
            if (dialog.ShowDialog() == DialogResult.OK)
                _gameDataPathBox.Text = dialog.SelectedPath;
        };
        row.Controls.Add(browseGameData);

        _detectGameDataButton.Text = "Auto-detect (USB)";
        SetCompactButtonIcon(_detectGameDataButton, AurorixIcon.UsbDrive);
        _detectGameDataButton.AutoSize = true;
        _detectGameDataButton.Margin = new Padding(4, 1, 0, 1);
        _detectGameDataButton.Click += async (_, _) => await DetectGameDataFolderAsync();
        row.Controls.Add(_detectGameDataButton);

        row.Controls.Add(new Label { Text = "Title ID:", AutoSize = true, Margin = new Padding(8, 5, 4, 0) });
        _titleIdBox.Width = 116;
        _titleIdBox.Font = Font;
        _titleIdBox.MaxLength = 8;
        _titleIdBox.CharacterCasing = CharacterCasing.Upper;
        _titleIdBox.TextAlign = HorizontalAlignment.Left;
        _titleIdBox.BorderStyle = BorderStyle.FixedSingle;
        _titleIdBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            CommitTitleIdLookup();
        };
        _titleIdBox.Leave += (_, _) => CommitTitleIdLookup();
        row.Controls.Add(_titleIdBox);

        container.Controls.Add(row, 0, 0);

        var gamesRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
        gamesRow.Controls.Add(new Label { Text = "Games:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });

        _gameSelector.Name = "GameSelector";
        _gameSelector.DropDownStyle = ComboBoxStyle.DropDownList;
        _gameSelector.Width = 260;
        _gameSelector.DropDownWidth = 640;
        _gameSelector.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressGameSelectionChanged || _gameSelector.SelectedItem is not GameEntry entry)
                return;

            if (_selectedGameTitleId is not null &&
                _selectedGameTitleId.Equals(entry.TitleId, StringComparison.OrdinalIgnoreCase))
                return;

            if (!ConfirmDatabaseTableTransition())
            {
                RestoreGameSelectorSelection();
                return;
            }

            ApplySelectedGame(entry, requireConfirmation: false);
        };
        gamesRow.Controls.Add(_gameSelector);

        _scanGamesButton.Name = "ScanForGames";
        _scanGamesButton.Text = "Scan For Games";
        SetCompactButtonIcon(_scanGamesButton, AurorixIcon.Search);
        _scanGamesButton.AutoSize = true;
        _scanGamesButton.Click += async (_, _) => await ScanGamesAsync();
        gamesRow.Controls.Add(_scanGamesButton);

        _checkMissingArtworkButton.Name = "CheckMissingArtwork";
        _checkMissingArtworkButton.Text = "Check Missing Artwork";
        SetCompactButtonIcon(_checkMissingArtworkButton, AurorixIcon.Warning);
        _checkMissingArtworkButton.AutoSize = true;
        _checkMissingArtworkButton.Click += async (_, _) => await CheckMissingArtworkAsync();
        gamesRow.Controls.Add(_checkMissingArtworkButton);

        _batchDownloadButton.Name = "BatchDownloadArtwork";
        _batchDownloadButton.Text = "Batch Download All Artwork";
        SetButtonIcon(_batchDownloadButton, AurorixIcon.Download);
        _batchDownloadButton.AutoSize = true;
        _batchDownloadButton.Click += async (_, _) => await BatchDownloadAllArtworkAsync();
        gamesRow.Controls.Add(_batchDownloadButton);

        container.Controls.Add(gamesRow, 0, 1);

        // Keep scan and tool messages on separate lines. Long folder paths or error
        // messages must never run into the game-count/status text beside them.
        var toolsRow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Margin = Padding.Empty,
        };
        _gameScanStatusLabel.Name = "GameScanStatus";
        _gameScanStatusLabel.AutoSize = true;
        _gameScanStatusLabel.MaximumSize = new Size(860, 0);
        _gameScanStatusLabel.Margin = new Padding(2, 5, 0, 0);
        toolsRow.Controls.Add(_gameScanStatusLabel);

        _toolsStatusLabel.Name = "ToolsStatus";
        _toolsStatusLabel.AutoSize = true;
        _toolsStatusLabel.MaximumSize = new Size(860, 0);
        _toolsStatusLabel.Margin = new Padding(2, 2, 0, 0);
        toolsRow.Controls.Add(_toolsStatusLabel);

        container.Controls.Add(toolsRow, 0, 2);

        return container;
    }

    /// <summary>Looks for GameData on connected drives and starts the normal scan after validation.</summary>
    private async Task DetectGameDataFolderAsync()
    {
        if (!_detectGameDataButton.Enabled)
            return;

        _detectGameDataButton.Enabled = false;
        _toolsStatusLabel.Text = "Searching connected drives for GameData...";
        try
        {
            string? testRoot = AppSettings.IsUiTestMode
                ? Environment.GetEnvironmentVariable("AURORIX_UI_TEST_USB_ROOT")
                : null;

            string? candidate = await Task.Run(() =>
                string.IsNullOrWhiteSpace(testRoot)
                    ? FindGameDataOnConnectedDrives()
                    : FindGameDataRootPath(new[] { testRoot }));

            if (string.IsNullOrWhiteSpace(candidate) || !Directory.Exists(candidate))
            {
                _toolsStatusLabel.Text = "No valid Aurora GameData folder was found on the connected drive.";
                MessageBox.Show(this,
                    "Couldn't find a valid Aurora GameData folder on any connected drive. " +
                    "Expected \\Apps\\Aurora\\Data\\GameData or \\Aurora\\Data\\GameData. " +
                    "Plug in the USB drive or set the folder manually.",
                    "Not found", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            _gameDataPathBox.Text = candidate;
            _toolsStatusLabel.Text = "USB GameData detected. Scanning games...";
            await ScanGamesAsync();
            if (!IsDisposed && !Disposing)
                _toolsStatusLabel.Text = "USB GameData detected.";
        }
        catch (Exception ex)
        {
            _toolsStatusLabel.Text = "USB GameData detection failed.";
            MessageBox.Show(this, FileOperationError.Format(ex, "detect GameData on a connected drive"),
                "USB detection failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _detectGameDataButton.Enabled = true;
        }
    }

    private static string? FindGameDataOnConnectedDrives()
    {
        var roots = new List<string>();
        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.IsReady)
                    roots.Add(drive.RootDirectory.FullName);
            }
            catch
            {
                // An unavailable or disconnected drive must not stop other roots from being checked.
            }
        }

        return FindGameDataRootPath(roots);
    }

    internal static string? FindGameDataRootPath(IEnumerable<string> driveRoots)
    {
        string[] candidateRelativePaths =
        {
            Path.Combine("Apps", "Aurora", "Data", "GameData"),
            Path.Combine("Aurora", "Data", "GameData"),
        };

        foreach (string root in driveRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;

            foreach (string relative in candidateRelativePaths)
            {
                string candidate = Path.Combine(root, relative);
                try
                {
                    if (Directory.Exists(candidate))
                        return candidate;
                }
                catch
                {
                    // Continue searching supported drive layouts.
                }
            }
        }

        return null;
    }

    /// <summary>Scans every TitleId_ContentId folder and reports which core assets are missing.</summary>
    private async Task CheckMissingArtworkAsync()
    {
        string gameData = _gameDataPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(gameData))
        {
            MessageBox.Show(this, "Set a GameData folder first.", "Can't check", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (Interlocked.CompareExchange(ref _missingArtworkScanRunning, 1, 0) != 0)
            return;

        _checkMissingArtworkButton.Enabled = false;
        SetToolbarButtonEnabled("ToolbarCheckArtwork", enabled: false);
        _toolsStatusLabel.Text = "Checking missing artwork...";
        var progress = new Progress<string>(status =>
        {
            if (!IsDisposed && !Disposing && IsHandleCreated)
                _toolsStatusLabel.Text = status;
        });

        try
        {
            MissingArtworkScanResult result = await Task.Run(() => ScanMissingArtwork(gameData, progress));
            if (IsDisposed || Disposing)
                return;

            if (result.TotalGames == 0)
            {
                _toolsStatusLabel.Text = "No game folders found under GameData.";
                MessageBox.Show(this, "No game folders found under GameData.", "Nothing to check",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (result.GamesWithGaps == 0)
            {
                _toolsStatusLabel.Text = $"Artwork check complete: all {result.TotalGames} game folder(s) have the required artwork.";
                MessageBox.Show(this,
                    $"All {result.TotalGames} game folder(s) have Boxart, Background, and Icon set.",
                    "Missing Artwork Report", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var knownNames = _gameSelector.Items.Cast<object>()
                .OfType<GameEntry>()
                .GroupBy(entry => entry.TitleId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().DisplayName,
                    StringComparer.OrdinalIgnoreCase);
            MissingArtworkReportItem[] reportItems = result.Items
                .Select(item => item with
                {
                    DisplayName = knownNames.TryGetValue(item.TitleId, out string? name)
                        ? name
                        : $"Title ID {item.TitleId}"
                })
                .ToArray();

            _toolsStatusLabel.Text = $"Artwork check complete: {result.GamesWithGaps} title ID(s) with missing artwork.";
            using var dialog = new MissingArtworkReportForm(
                reportItems,
                _darkMode,
                AurorixThemeColors.AccentColor,
                FetchMissingArtworkAsync);
            dialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
            {
                _toolsStatusLabel.Text = "Missing artwork check failed.";
                MessageBox.Show(this, FileOperationError.Format(ex, "check artwork in the GameData folder", gameData),
                    "Artwork check failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _missingArtworkScanRunning, 0);
            if (!IsDisposed && !Disposing)
            {
                _checkMissingArtworkButton.Enabled = true;
                SetToolbarButtonEnabled("ToolbarCheckArtwork", enabled: true);
            }
        }
    }

    private static MissingArtworkScanResult ScanMissingArtwork(string gameData, IProgress<string>? progress)
    {
        var folders = Directory.EnumerateDirectories(gameData)
            .Select(Path.GetFileName)
            .Where(name => name != null && name.Length > 9 && name[8] == '_' && IsHex8(name[..8]))
            .ToList();

        var missingByTitleId = new Dictionary<string, HashSet<AssetType>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < folders.Count; i++)
        {
            string folderName = folders[i]!;
            string titleId = folderName[..8];
            string folderPath = Path.Combine(gameData, folderName);
            var missing = new List<AssetType>();

            CheckSlot(folderPath, $"GC{titleId}.asset", AssetType.Boxart, missing);
            CheckSlot(folderPath, $"BK{titleId}.asset", AssetType.Background, missing);
            CheckSlot(folderPath, $"GL{titleId}.asset", AssetType.Icon, missing);

            if (missing.Count > 0)
            {
                if (!missingByTitleId.TryGetValue(titleId, out HashSet<AssetType>? titleMissing))
                {
                    titleMissing = new HashSet<AssetType>();
                    missingByTitleId.Add(titleId, titleMissing);
                }

                foreach (AssetType type in missing)
                    titleMissing.Add(type);
            }

            int completed = i + 1;
            if (completed == folders.Count || completed % 20 == 0)
                progress?.Report($"Checking missing artwork... {completed}/{folders.Count} folders");
        }

        MissingArtworkReportItem[] items = missingByTitleId
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new MissingArtworkReportItem(
                pair.Key,
                $"Title ID {pair.Key}",
                pair.Value.OrderBy(type => type).ToArray()))
            .ToArray();
        string report = string.Join(Environment.NewLine, items.Select(item =>
            $"{item.TitleId}: missing {string.Join(", ", item.MissingAssets.Select(MissingArtworkAssetLabel))}"));

        return new MissingArtworkScanResult(folders.Count, items.Length, report, items);
    }

    private static string MissingArtworkAssetLabel(AssetType type) => type switch
    {
        AssetType.Boxart => "Boxart/Cover",
        AssetType.Background => "Background",
        AssetType.Icon => "Icon",
        _ => type.ToString()
    };

    private sealed record MissingArtworkScanResult(
        int TotalGames,
        int GamesWithGaps,
        string Report,
        IReadOnlyList<MissingArtworkReportItem> Items);

    private static void CheckSlot(
        string folderPath,
        string fileName,
        AssetType type,
        List<AssetType> missing)
    {
        string path = Path.Combine(folderPath, fileName);
        try
        {
            _ = File.GetAttributes(path);
            var file = AssetFile.Load(path);
            if (!file.HasImage(type))
                missing.Add(type);
        }
        catch (FileNotFoundException)
        {
            missing.Add(type);
        }
        catch (EndOfStreamException)
        {
            missing.Add(type);
        }
        catch (InvalidDataException)
        {
            missing.Add(type);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw;
        }
        catch
        {
            missing.Add(type);
        }
    }

    private async Task<string> FetchMissingArtworkAsync(
        MissingArtworkReportItem item,
        CancellationToken cancellationToken)
    {
        string gameData = _gameDataPathBox.Text.Trim();
        string[] folders = Directory.GetDirectories(gameData, $"{item.TitleId}_*")
            .Where(path =>
            {
                string name = Path.GetFileName(path);
                return name.Length > 9 && name[8] == '_' &&
                    name[..8].Equals(item.TitleId, StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (folders.Length == 0)
            return "GameData folder is no longer available.";

        var outcomes = new List<string>();
        ArtworkGameMatch? resolvedMatch = null;
        bool platformResolutionAttempted = false;
        foreach (AssetType type in item.MissingAssets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (type == AssetType.Boxart)
            {
                string fileName = $"GC{item.TitleId}.asset";
                string[] missingFolders = folders
                    .Where(folder => !HasValidArtworkSlot(Path.Combine(folder, fileName), AssetType.Boxart))
                    .ToArray();
                if (missingFolders.Length == 0)
                {
                    outcomes.Add("Cover already valid");
                    continue;
                }

                var (covers, usedArchive) = await _xboxUnity.GetCoversWithFallbackAsync(
                    item.TitleId, cancellationToken);
                if (covers.Count == 0)
                {
                    outcomes.Add("Cover: no XboxUnity or Internet Archive result");
                    continue;
                }

                CoverInfo best = covers
                    .OrderByDescending(cover => cover.Official)
                    .ThenByDescending(cover => cover.Rating)
                    .First();
                byte[] bytes = await _xboxUnity.DownloadCoverAsync(best, "large", cancellationToken);
                using var decoded = await Task.Run(
                    () => ImageIO.LoadBitmap(bytes),
                    cancellationToken);
                using Bitmap? resized = _autoResizeCoverArt
                    ? await Task.Run(
                        () => ImageIO.ResizeToFit(decoded, ImageIO.AuroraCoverWidth, ImageIO.AuroraCoverHeight),
                        cancellationToken)
                    : null;
                Bitmap image = resized ?? decoded;
                var source = AssetFile.CreateNew();
                source.ReplaceImage(AssetType.Boxart, image, _useCompression);
                AssetFileRepairResult save = AssetFileRepairWorkflow.SaveImagesToFolders(
                    source,
                    fileName,
                    missingFolders,
                    new[] { AssetType.Boxart },
                    damagedPaths => MessageBox.Show(
                        this,
                        "The following cover asset file(s) are damaged and cannot be preserved completely:" +
                        Environment.NewLine + Environment.NewLine +
                        string.Join(Environment.NewLine, damagedPaths.Select(Path.GetFileName)) +
                        Environment.NewLine + Environment.NewLine +
                        "Create a .bak recovery copy and replace the damaged files?",
                        "Confirm damaged artwork repair",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning) == DialogResult.Yes);
                outcomes.Add(save.Cancelled
                    ? "Cover repair cancelled"
                    : $"Cover: saved to {save.SavedCount} folder(s){(usedArchive ? " via Internet Archive" : " via XboxUnity")}");
            }
            else
            {
                if (!platformResolutionAttempted)
                {
                    resolvedMatch = await ResolveArtworkGameAsync(
                        item.TitleId,
                        item.DisplayName,
                        allowInteractivePlatformChoice: true,
                        cancellationToken);
                    platformResolutionAttempted = true;
                }

                if (resolvedMatch is null)
                {
                    outcomes.Add($"{MissingArtworkAssetLabel(type)}: platform/provider could not be resolved");
                    continue;
                }

                ArtworkSlotResult result = await _artworkSlotDownloader.DownloadAsync(
                    item.TitleId,
                    resolvedMatch.ProviderTitleId ?? item.TitleId,
                    resolvedMatch.Platform,
                    folders,
                    type,
                    _useCompression,
                    resolvedMatch.DisplayName,
                    resolvedMatch.AlternateNames,
                    resolvedMatch.Xbox360Info,
                    cancellationToken);
                outcomes.Add(result.Error is null
                    ? $"{result.Label}: saved to {result.SavedFolders} folder(s), {result.SkippedFolders} already valid"
                    : $"{result.Label}: {result.Error}");
            }
        }

        return string.Join("; ", outcomes);
    }

    private static bool HasValidArtworkSlot(string path, AssetType type)
    {
        if (!File.Exists(path))
            return false;

        try
        {
            AssetFile asset = AssetFile.LoadOrCreatePreservingExisting(path);
            using Bitmap? image = asset.GetImage(type);
            return image is not null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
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

    /// <summary>Fetches screenshots for every distinct game under the selected GameData folder.</summary>
    private async Task BatchDownloadAllScreenshotsAsync()
    {
        string gameData = _gameDataPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(gameData) || !Directory.Exists(gameData))
        {
            MessageBox.Show(this, "Set a valid GameData folder first.", "Can't download screenshots",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (Interlocked.CompareExchange(ref _batchScreenshotDownloadRunning, 1, 0) != 0)
            return;

        try
        {
            List<string> titleIds;
            try
            {
                titleIds = await Task.Run(() => GetGameTitleIds(gameData));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, FileOperationError.Format(ex, "find games in the GameData folder", gameData),
                    "Batch screenshot download failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (titleIds.Count == 0)
            {
                MessageBox.Show(this, "No valid game folders were found under GameData.",
                    "Nothing to download", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var knownNames = _gameSelector.Items.Cast<object>()
                .OfType<GameEntry>()
                .GroupBy(entry => entry.TitleId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().DisplayName,
                    StringComparer.OrdinalIgnoreCase);
            var games = titleIds.Select(titleId =>
            {
                string name = knownNames.TryGetValue(titleId, out string? resolved)
                    ? resolved
                    : $"Unknown Title ({titleId})";
                if (name.StartsWith("Unknown Title", StringComparison.OrdinalIgnoreCase))
                    name = $"Title ID {titleId}";
                return new ScreenshotBatchGame(titleId, name);
            }).ToArray();

            bool autoConfirmUiTestBatch = AppSettings.IsUiTestMode &&
                string.Equals(
                    Environment.GetEnvironmentVariable("AURORIX_UI_TEST_AUTO_CONFIRM_SCREENSHOT_BATCH"),
                    "1",
                    StringComparison.Ordinal);
            var confirmation = autoConfirmUiTestBatch
                ? DialogResult.Yes
                : MessageBox.Show(this,
                    $"Fetch screenshots for all {games.Length} game(s) in GameData?\r\n\r\n" +
                    "Existing screenshots will be kept, duplicate downloads will be skipped, and new images will fill the next available slots. " +
                    "Each game's result will be shown in the progress window.",
                    "Confirm batch screenshot download",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
            if (confirmation != DialogResult.Yes)
                return;

            _batchDownloadScreenshotsButton.Enabled = false;

            using var cancellation = new CancellationTokenSource();
            using var progressDialog = new ScreenshotBatchProgressForm(games, _darkMode);
            progressDialog.CancellationRequested += (_, _) => cancellation.Cancel();
            progressDialog.Shown += async (_, _) =>
            {
                int succeeded = 0;
                int alreadyComplete = 0;
                int failed = 0;
                int cancelledGames = 0;
                int finished = 0;
                var failureDetails = new List<string>();

                for (int index = 0; index < games.Length; index++)
                {
                    ScreenshotBatchGame game = games[index];
                    if (cancellation.IsCancellationRequested)
                    {
                        for (int pending = index; pending < games.Length; pending++)
                            progressDialog.MarkNotStarted(games[pending].TitleId, "Not started because the batch was cancelled.");
                        break;
                    }

                    progressDialog.StartGame(game.TitleId);
                    ScreenshotBatchProgressUpdate? lastUpdate = null;
                    try
                    {
                        string[] matchingFolders = await Task.Run(() =>
                            Directory.GetDirectories(gameData, $"{game.TitleId}_*"));
                        if (matchingFolders.Length == 0)
                        {
                            failed++;
                            string detail = "No matching GameData folder remained on disk.";
                            progressDialog.MarkGameFailed(game.TitleId, detail);
                            failureDetails.Add($"{game.DisplayName}: {detail}");
                        }
                        else
                        {
                            await FetchScreenshotsAsync(
                                game.TitleId,
                                matchingFolders,
                                update =>
                                {
                                    lastUpdate = update;
                                    progressDialog.Report(update);
                                },
                                cancellation.Token,
                                game.DisplayName.StartsWith("Title ID ", StringComparison.OrdinalIgnoreCase)
                                    ? null
                                    : game.DisplayName);

                            if (lastUpdate?.Stage == "Complete")
                            {
                                succeeded++;
                                progressDialog.MarkGameComplete(game.TitleId, lastUpdate.Detail);
                            }
                            else if (lastUpdate?.Stage == "Already complete")
                            {
                                alreadyComplete++;
                                progressDialog.MarkGameComplete(game.TitleId, lastUpdate.Detail);
                            }
                            else if (lastUpdate?.Stage == "Cancelled")
                            {
                                cancelledGames++;
                                progressDialog.MarkGameFailed(game.TitleId, "Cancelled.");
                                break;
                            }
                            else
                            {
                                failed++;
                                string? detail = lastUpdate?.Detail;
                                if (string.IsNullOrWhiteSpace(detail))
                                    detail = "No screenshots were saved. Check provider availability and try again.";
                                progressDialog.MarkGameFailed(game.TitleId, detail);
                                failureDetails.Add($"{game.DisplayName}: {detail}");
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        cancelledGames++;
                        progressDialog.MarkGameFailed(game.TitleId, "Cancelled.");
                        break;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        progressDialog.MarkGameFailed(game.TitleId, ex.Message);
                        failureDetails.Add($"{game.DisplayName}: {ex.Message}");
                    }

                    finished++;
                    progressDialog.SetBatchProgress(finished, games.Length);
                }

                bool wasCancelled = cancellation.IsCancellationRequested;
                if (wasCancelled)
                {
                    foreach (ScreenshotBatchGame pendingGame in games)
                        progressDialog.MarkNotStarted(pendingGame.TitleId, "Not started because the batch was cancelled.");
                }

                int notStarted = Math.Max(
                    0,
                    games.Length - succeeded - alreadyComplete - failed - cancelledGames);
                string summary =
                    $"Batch screenshot download {(wasCancelled ? "cancelled" : "finished")}: " +
                    $"{succeeded} downloaded, {alreadyComplete} already complete, {failed} failed, " +
                    $"{cancelledGames} cancelled, {notStarted} not started.";
                progressDialog.CompleteBatch(summary, wasCancelled, failureDetails);
                _toolsStatusLabel.Text = summary;
            };

            progressDialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
                MessageBox.Show(this, FileOperationError.Format(ex, "batch download screenshots", gameData),
                    "Batch screenshot download failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            Interlocked.Exchange(ref _batchScreenshotDownloadRunning, 0);
            if (!IsDisposed && !Disposing)
            {
                _batchDownloadScreenshotsButton.Enabled = true;
            }
        }
    }

    /// <summary>Downloads and saves the best available cover + the icon for one Title ID, into
    /// every GameData folder matching that Title ID (a Title ID can appear more than once).
    /// Returns true if at least the cover succeeded.</summary>
    private async Task<bool> DownloadArtworkForTitleAsync(string gameData, string titleId, Action<Exception>? onError = null)
    {
        var folders = Directory.GetDirectories(gameData, $"{titleId}_*").ToList();
        if (folders.Count == 0) return false;
        string primaryFolder = folders[0];

        // Validate every destination before downloading or writing anything. LoadOrCreate's
        // recovery mode intentionally returns an empty asset for damaged files, but doing that
        // in a batch update could erase a different image slot (for example, a banner in GL).
        foreach (string folder in folders)
        {
            _ = AssetFile.LoadOrCreatePreservingExisting(
                Path.Combine(folder, $"GC{titleId}.asset"));
            _ = AssetFile.LoadOrCreatePreservingExisting(
                Path.Combine(folder, $"GL{titleId}.asset"));
        }

        bool coverOk = false;
        try
        {
            var (covers, _) = await _xboxUnity.GetCoversWithFallbackAsync(titleId);
            if (covers.Count > 0)
            {
                var best = covers.OrderByDescending(c => c.Official).ThenByDescending(c => c.Rating).First();
                byte[] coverBytes = await _xboxUnity.DownloadCoverAsync(best, "large");
                using var bitmap = ImageIO.LoadBitmap(coverBytes);
                Bitmap final = _autoResizeCoverArt ? ImageIO.ResizeToFit(bitmap, ImageIO.AuroraCoverWidth, ImageIO.AuroraCoverHeight) : bitmap;
                try
                {
                    var gcFile = AssetFile.LoadOrCreatePreservingExisting(Path.Combine(primaryFolder, $"GC{titleId}.asset"));
                    gcFile.ReplaceImage(AssetType.Boxart, final, _useCompression);
                    foreach (var folder in folders)
                    {
                        string path = Path.Combine(folder, $"GC{titleId}.asset");
                        var target = AssetFile.LoadOrCreatePreservingExisting(path);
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
            using var bitmap = ImageIO.LoadBitmap(iconBytes);
            var glFile = AssetFile.LoadOrCreatePreservingExisting(Path.Combine(primaryFolder, $"GL{titleId}.asset"));
            glFile.ReplaceImage(AssetType.Icon, bitmap, _useCompression);
            foreach (var folder in folders)
            {
                string path = Path.Combine(folder, $"GL{titleId}.asset");
                var target = AssetFile.LoadOrCreatePreservingExisting(path);
                target.CopyImageFrom(glFile, AssetType.Icon);
                target.Save(path);
            }
        }
        catch (Exception ex) { onError?.Invoke(ex); /* icon is best-effort */ }

        return coverOk;
    }

    /// <summary>Display item for the Games dropdown - shows the resolved name, carries the Title ID.</summary>
    internal sealed record GameEntry(
        string TitleId,
        string DisplayName,
        ArtworkPlatform Platform = ArtworkPlatform.Xbox360) : IGameSelectorEntry
    {
        public override string ToString() => DisplayName;
    }

    internal static GameEntry[] UpdateGameEntriesFromOfflineLists(
        IEnumerable<GameEntry> currentEntries,
        Func<string, string?> lookupTitleName,
        Func<string, bool?> lookupIsOriginalXbox,
        out int updatedCount)
    {
        ArgumentNullException.ThrowIfNull(currentEntries);
        ArgumentNullException.ThrowIfNull(lookupTitleName);
        ArgumentNullException.ThrowIfNull(lookupIsOriginalXbox);

        int changes = 0;
        GameEntry[] updated = currentEntries
            .Select(entry =>
            {
                string? name = lookupTitleName(entry.TitleId);
                if (string.IsNullOrWhiteSpace(name))
                    return entry;

                bool? importedIsOriginalXbox = lookupIsOriginalXbox(entry.TitleId);
                ArtworkPlatform platform = importedIsOriginalXbox.HasValue
                    ? importedIsOriginalXbox.Value ? ArtworkPlatform.OriginalXbox : ArtworkPlatform.Xbox360
                    : entry.Platform;
                string displayName = $"{name.Trim()} ({entry.TitleId})";
                if (entry.DisplayName.Equals(displayName, StringComparison.OrdinalIgnoreCase) && entry.Platform == platform)
                    return entry;

                changes++;
                return new GameEntry(entry.TitleId, displayName, platform);
            })
            .OrderBy(entry => entry.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.TitleId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        updatedCount = changes;
        return updated;
    }

    internal static object[] BuildGameSelectorItems(IEnumerable<GameEntry> entries)
    {
        GameEntry[] xbox360 = entries
            .Where(entry => entry.Platform == ArtworkPlatform.Xbox360)
            .OrderBy(entry => entry.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.TitleId, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        GameEntry[] originalXbox = entries
            .Where(entry => entry.Platform == ArtworkPlatform.OriginalXbox)
            .OrderBy(entry => entry.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.TitleId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new object[]
        {
            new GameSelectorGroupHeader("Xbox 360 Games"),
        }
        .Concat(xbox360.Cast<object>())
        .Concat(new object[] { new GameSelectorGroupHeader("Original Xbox Games") })
        .Concat(originalXbox.Cast<object>())
        .ToArray();
    }

    private async Task LoadGameArtworkInBackgroundAsync(string gameData, List<GameEntry> entries, int generation)
    {
        // Resolve the local GL asset paths in one background directory pass instead of
        // rescanning GameData once per title. This keeps large libraries predictable and offline.
        Dictionary<string, string> iconPaths;
        try
        {
            iconPaths = await Task.Run(() => Directory.GetDirectories(gameData)
                .Select(path => (Path: path, Name: Path.GetFileName(path)))
                .Where(item => item.Name is { Length: > 9 } && item.Name[8] == '_' && IsHex8(item.Name[..8]))
                .GroupBy(item => item.Name![..8], StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key,
                    group => Path.Combine(group.OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase).First().Path,
                        $"GL{group.Key}.asset"),
                    StringComparer.OrdinalIgnoreCase));
        }
        catch
        {
            return; // The built-in fallback icon remains available for every game.
        }

        // Decode off the UI thread, then publish the completed set in one UI message.
        // Previously each title queued a separate BeginInvoke and invalidated the native
        // dropdown independently, creating thousands of redundant UI messages on large libraries.
        var loadedImages = new ConcurrentDictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        using var throttle = new SemaphoreSlim(4);
        var loads = entries.Select(async entry =>
        {
            await throttle.WaitAsync();
            try
            {
                Bitmap? image = iconPaths.TryGetValue(entry.TitleId, out string? iconPath)
                    ? await Task.Run(() => LoadLocalGameIcon(iconPath))
                    : null;
                if (image is null)
                    return;

                if (IsDisposed || !IsHandleCreated || generation != _gameArtworkLoadGeneration ||
                    !loadedImages.TryAdd(entry.TitleId, image))
                {
                    image.Dispose();
                }
            }
            catch
            {
                // Missing or damaged local artwork uses the dropdown's built-in fallback icon.
            }
            finally
            {
                throttle.Release();
            }
        });

        await Task.WhenAll(loads);
        if (loadedImages.IsEmpty)
            return;

        void ApplyLoadedImages()
        {
            if (IsDisposed || Disposing || generation != _gameArtworkLoadGeneration)
            {
                foreach (Bitmap image in loadedImages.Values)
                    image.Dispose();
                loadedImages.Clear();
                return;
            }

            _gameSelector.SetGameImages(loadedImages);
        }

        try
        {
            if (IsDisposed || Disposing || !IsHandleCreated)
            {
                foreach (Bitmap image in loadedImages.Values)
                    image.Dispose();
                loadedImages.Clear();
                return;
            }

            BeginInvoke((MethodInvoker)ApplyLoadedImages);
        }
        catch (InvalidOperationException)
        {
            foreach (Bitmap image in loadedImages.Values)
                image.Dispose();
            loadedImages.Clear();
        }
    }

    private static Bitmap? LoadLocalGameIcon(string iconPath)
    {
        if (!File.Exists(iconPath)) return null;

        AssetFile asset = AssetFile.Load(iconPath);
        using Bitmap? original = asset.GetImage(AssetType.Icon);
        return original is null ? null : ImageIO.ResizeToFit(original, 20, 20);
    }

    private int _gameArtworkLoadGeneration;

    private void RestoreGameSelectorSelection()
    {
        _suppressGameSelectionChanged = true;
        try
        {
            if (_selectedGameTitleId is null)
                _gameSelector.SelectedIndex = -1;
            else
                _gameSelector.SelectedItem = _gameSelector.Items.Cast<object>()
                    .OfType<GameEntry>()
                    .FirstOrDefault(entry => entry.TitleId.Equals(_selectedGameTitleId, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _suppressGameSelectionChanged = false;
        }
    }

    private void ApplySelectedGame(GameEntry entry, bool requireConfirmation, bool forceRefresh = false)
    {
        if (requireConfirmation && !ConfirmDatabaseTableTransition())
        {
            RestoreGameSelectorSelection();
            return;
        }

        bool changed = !_selectedGameTitleId?.Equals(entry.TitleId, StringComparison.OrdinalIgnoreCase) ?? true;
        if (!changed && !forceRefresh)
        {
            _titleIdBox.Text = entry.TitleId;
            return;
        }

        _selectedGameTitleId = entry.TitleId;
        _titleIdBox.Text = entry.TitleId;
        InvalidateSelectedGameArtwork();
        ResetOnlineAssetsForGameChange();
        _metadataStatusLabel.Text = $"Ready for metadata lookup: {entry.DisplayName} ({entry.TitleId}).";
        RefreshSelectedGameTab();
    }

    private void InvalidateSelectedGameArtwork()
    {
        _loadedCoverFile = null;
        _loadedCoverPath = null;
        SetPreviewImage(_coverPreview, null);
        _coverStatusLabel.Text = "Select a game to view its cover.";

        _loadedBackgroundFile = null;
        _loadedBackgroundPath = null;
        SetPreviewImage(_backgroundPreview, null);
        _backgroundStatusLabel.Text = "Select a game to view its background.";

        _loadedIconBannerFile = null;
        _loadedIconBannerPath = null;
        SetPreviewImage(_iconPreview, null);
        SetPreviewImage(_bannerPreview, null);
        _iconBannerStatusLabel.Text = "Select a game to view its icon and banner.";

        _loadedScreenshotsFile = null;
        _loadedScreenshotsPath = null;
        _displayedScreenshotIndex = -1;
        SetPreviewImage(_screenshotPreview, null);
        _screenshotStatusLabel.Text = "Select a game to view its screenshots.";
    }

    private void RefreshSelectedGameTab()
    {
        string titleId = _titleIdBox.Text.Trim();
        if (!IsHex8(titleId))
            return;

        switch (_tabs.SelectedTab?.Text)
        {
            case "Boxart/Cover":
                LoadCoverAsset(createIfMissing: false);
                break;
            case "Background":
                LoadBackgroundAsset(createIfMissing: false);
                break;
            case "Icon/Banner":
                LoadIconBannerAsset(createIfMissing: false);
                break;
            case "Screenshots":
                LoadScreenshotsAsset(createIfMissing: false);
                break;
            case "Advanced" when _advancedTabs.SelectedTab?.Text == "Metadata":
                _metadataStatusLabel.Text = $"Ready for metadata lookup: {titleId}.";
                break;
        }
    }

    private static Dictionary<string, string> GetUiTestGameNameOverrides()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!AppSettings.IsUiTestMode)
            return names;

        string? json = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_GAME_NAMES");
        if (string.IsNullOrWhiteSpace(json))
            return names;

        Dictionary<string, string>? configured =
            System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        if (configured is null)
            return names;

        foreach ((string titleId, string displayName) in configured)
        {
            string normalizedId = titleId.Trim().ToUpperInvariant();
            string normalizedName = displayName?.Trim() ?? string.Empty;
            if (IsHex8(normalizedId) && !string.IsNullOrWhiteSpace(normalizedName))
                names[normalizedId] = normalizedName;
        }

        return names;
    }

    private static HashSet<string> GetUiTestOriginalXboxTitleIds()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!AppSettings.IsUiTestMode)
            return ids;

        string? configured = Environment.GetEnvironmentVariable("AURORIX_UI_TEST_ORIGINAL_XBOX_TITLE_IDS");
        if (string.IsNullOrWhiteSpace(configured))
            return ids;

        foreach (string candidate in configured.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' },
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string titleId = candidate.ToUpperInvariant();
            if (IsHex8(titleId))
                ids.Add(titleId);
        }

        return ids;
    }

    internal static List<string> GetGameTitleIds(string gameData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameData);
        return Directory.EnumerateDirectories(gameData)
            .Select(Path.GetFileName)
            .Where(name => name is { Length: > 9 } && name[8] == '_' && IsHex8(name[..8]))
            .Select(name => name![..8].ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(titleId => titleId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task ScanGamesAsync()
    {
        // The same scan can be started from the main action row or the toolbar.
        // A single guard prevents both entry points from enumerating and rebinding at once.
        if (Interlocked.CompareExchange(ref _gameScanRunning, 1, 0) != 0)
            return;

        try
        {
            if (!ConfirmDatabaseTableTransition())
                return;

            string previousTitleId = _selectedGameTitleId ?? _titleIdBox.Text.Trim();
            string gameData = _gameDataPathBox.Text.Trim();
            if (string.IsNullOrEmpty(gameData))
            {
                MessageBox.Show(this, "Set a GameData folder first.", "Can't scan", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _scanGamesButton.Enabled = false;
            SetToolbarButtonEnabled("ToolbarScanGames", enabled: false);
            int artworkGeneration = ++_gameArtworkLoadGeneration;
            _suppressGameSelectionChanged = true;
            _gameSelector.BeginUpdate();
            try
            {
                _gameSelector.ClearGameImages();
                _gameSelector.Items.Clear();
            }
            finally
            {
                _gameSelector.EndUpdate();
                _suppressGameSelectionChanged = false;
            }
            InvalidateSelectedGameArtwork();
            ResetOnlineAssetsForGameChange();
            _selectedGameTitleId = null;
            _titleIdBox.Clear();
            SetGameScanStatus("Scanning folders...");

            try
            {
                if (!Directory.Exists(gameData))
                {
                    SetGameScanStatus($"GameData folder not found: {gameData}");
                    return;
                }

                // Directory enumeration can be slow on USB drives or large libraries, so keep it
                // off the UI thread. Game discovery remains local and does not require a connection.
                Dictionary<string, string> uiTestNames = GetUiTestGameNameOverrides();
                HashSet<string> uiTestOriginalXboxIds = GetUiTestOriginalXboxTitleIds();
                var entries = await Task.Run(() => GetGameTitleIds(gameData)
                    .Select(titleId =>
                    {
                        string? cachedName = _gameTitleDatabase.LookupTitleName(titleId);
                        bool hasBundledName = OfflineGameNameCatalog.TryGet(titleId, out OfflineGameTitle? bundledTitle);
                        string displayName = uiTestNames.TryGetValue(titleId, out string? configuredName)
                            ? configuredName
                            : OfflineGameNameCatalog.ResolveDisplayName(cachedName, hasBundledName ? bundledTitle!.Name : null)
                                ?? "Unknown Title";

                        // Imported/downloaded lists win when present. The embedded list is a fallback
                        // for IDs not covered by the user's current offline-list cache.
                        bool? cachedIsOriginalXbox = _gameTitleDatabase.IsOriginalXboxTitle(titleId);
                        bool? bundledIsOriginalXbox = hasBundledName ? bundledTitle!.IsOriginalXbox : null;
                        bool isOriginalXbox = OfflineGameNameCatalog.ResolveIsOriginalXbox(
                            cachedIsOriginalXbox, bundledIsOriginalXbox);
                        ArtworkPlatform platform = AppSettings.IsUiTestMode
                            ? uiTestOriginalXboxIds.Contains(titleId)
                                ? ArtworkPlatform.OriginalXbox
                                : ArtworkPlatform.Xbox360
                            : isOriginalXbox
                                ? ArtworkPlatform.OriginalXbox
                                : ArtworkPlatform.Xbox360;

                        return new GameEntry(titleId, $"{displayName} ({titleId})", platform);
                    })
                    .ToList());

                if (IsDisposed || Disposing || !IsHandleCreated)
                    return;

                _gameSelector.BeginUpdate();
                try
                {
                    _gameSelector.Items.AddRange(BuildGameSelectorItems(entries));
                }
                finally
                {
                    _gameSelector.EndUpdate();
                }

                // Preserve the original Title ID ordering when no previous selection exists.
                // The dropdown itself is grouped and sorted by platform/name, but default choice
                // should not change as a side effect of adding visual section headers.
                GameEntry? selectedEntry = entries.FirstOrDefault(entry =>
                    entry.TitleId.Equals(previousTitleId, StringComparison.OrdinalIgnoreCase)) ??
                    entries.FirstOrDefault();
                _suppressGameSelectionChanged = true;
                try
                {
                    _gameSelector.SelectedItem = selectedEntry;
                }
                finally
                {
                    _suppressGameSelectionChanged = false;
                }

                if (selectedEntry is not null)
                    ApplySelectedGame(selectedEntry, requireConfirmation: false, forceRefresh: true);
                else
                {
                    _selectedGameTitleId = null;
                    InvalidateSelectedGameArtwork();
                    ResetOnlineAssetsForGameChange();
                }

                int offlineResolvedCount = entries.Count(entry =>
                    !entry.DisplayName.StartsWith("Unknown Title", StringComparison.OrdinalIgnoreCase));
                int unresolvedCount = entries.Count - offlineResolvedCount;
                SetGameScanStatus(entries.Count == 0
                    ? "No game folders found (expected TitleId_ContentId names)."
                    : unresolvedCount == 0
                        ? $"{entries.Count} game(s) loaded from the offline title lists."
                        : $"{entries.Count} game(s) loaded. {offlineResolvedCount} name(s) resolved offline; looking up {unresolvedCount} remaining name(s) online.");

                if (entries.Count > 0)
                {
                    _ = LoadGameArtworkInBackgroundAsync(gameData, entries, artworkGeneration);
                    if (!AppSettings.IsUiTestMode && unresolvedCount > 0)
                        _ = ResolveGameNamesInBackgroundAsync(entries, artworkGeneration);
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                    SetGameScanStatus(FileOperationError.Format(ex, "scan the GameData folder", gameData));
            }
        }
        finally
        {
            Interlocked.Exchange(ref _gameScanRunning, 0);
            if (!IsDisposed && !Disposing)
            {
                _scanGamesButton.Enabled = true;
                SetToolbarButtonEnabled("ToolbarScanGames", enabled: true);
            }
        }
    }

    private async Task ResolveGameNamesInBackgroundAsync(List<GameEntry> entries, int generation)
    {
        List<GameEntry> unresolvedEntries = entries
            .Where(entry => entry.DisplayName.StartsWith("Unknown Title", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (unresolvedEntries.Count == 0)
            return;

        using var throttle = new SemaphoreSlim(5);
        int completed = entries.Count - unresolvedEntries.Count;
        var providerFailureCounts = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var providerFailureExamples = new ConcurrentQueue<string>();

        void RecordProviderFailure(string provider, string titleId, string detail)
        {
            providerFailureCounts.AddOrUpdate(provider, 1, (_, count) => count + 1);
            if (providerFailureExamples.Count < 4)
                providerFailureExamples.Enqueue(provider + " (" + titleId + "): " + detail);
        }

        var lookups = unresolvedEntries.Select(async entry =>
        {
            await throttle.WaitAsync();
            try
            {
                // A cached ISO2GOD title list is already authoritative enough for the
                // dropdown. Avoid unnecessary network calls for titles resolved offline.
                if (!entry.DisplayName.StartsWith("Unknown Title", StringComparison.OrdinalIgnoreCase))
                    return;

                string? name = null;
                ArtworkPlatform platform = entry.Platform;

                // x360db is the primary source for Xbox 360 titles. The previous
                // XboxUnity-only lookup often returned no exact match, leaving every
                // entry with the placeholder name.
                try
                {
                    X360DbLookupResult lookup =
                        await _x360Db.GetGameInfoWithDiagnosticsAsync(entry.TitleId);
                    name = lookup.GameInfo?.TitleFull;
                    if (string.IsNullOrWhiteSpace(name))
                        name = lookup.GameInfo?.TitleReduced;
                    if (!string.IsNullOrWhiteSpace(name))
                        platform = ArtworkPlatform.Xbox360;

                    if (string.IsNullOrWhiteSpace(name))
                    {
                        string[] failures = lookup.Attempts
                            .Where(attempt => attempt.IsFailure)
                            .Select(attempt => attempt.FailureDescription)
                            .ToArray();
                        if (failures.Length > 0)
                            RecordProviderFailure("x360db", entry.TitleId, string.Join("; ", failures));
                    }
                }
                catch (Exception ex)
                {
                    RecordProviderFailure("x360db", entry.TitleId,
                        ex.GetType().Name + ": " + ex.Message);
                }

                // GameData can also contain Original Xbox titles. MobCat's Title ID
                // database provides a direct Title ID-to-name mapping for those.
                if (string.IsNullOrWhiteSpace(name))
                {
                    try
                    {
                        name = await _originalXbox.GetTitleNameAsync(entry.TitleId);
                        if (!string.IsNullOrWhiteSpace(name))
                            platform = ArtworkPlatform.OriginalXbox;
                    }
                    catch (Exception ex)
                    {
                        RecordProviderFailure("Original Xbox", entry.TitleId,
                            ex.GetType().Name + ": " + ex.Message);
                    }
                }

                if (string.IsNullOrWhiteSpace(name))
                {
                    try
                    {
                        name = await _xboxUnity.LookupTitleNameAsync(entry.TitleId);
                        if (!string.IsNullOrWhiteSpace(name))
                            platform = ArtworkPlatform.Xbox360;
                    }
                    catch (Exception ex)
                    {
                        RecordProviderFailure("XboxUnity", entry.TitleId,
                            ex.GetType().Name + ": " + ex.Message);
                    }
                }

                if (generation == _gameArtworkLoadGeneration && !string.IsNullOrWhiteSpace(name) && !IsDisposed && !Disposing && IsHandleCreated)
                {
                    string resolvedName = name.Trim();
                    BeginInvoke((MethodInvoker)(() =>
                    {
                        if (generation != _gameArtworkLoadGeneration || IsDisposed || Disposing)
                            return;

                        var currentEntries = _gameSelector.Items.Cast<object>()
                            .OfType<GameEntry>()
                            .Select(current => current.TitleId.Equals(entry.TitleId, StringComparison.OrdinalIgnoreCase)
                                ? new GameEntry(current.TitleId, $"{resolvedName} ({current.TitleId})", platform)
                                : current)
                            .OrderBy(current => current.Platform)
                            .ThenBy(current => current.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                            .ThenBy(current => current.TitleId, StringComparer.OrdinalIgnoreCase)
                            .ToArray();

                        string? selectedTitleId = _selectedGameTitleId;
                        _suppressGameSelectionChanged = true;
                        _gameSelector.BeginUpdate();
                        try
                        {
                            _gameSelector.Items.Clear();
                            _gameSelector.Items.AddRange(BuildGameSelectorItems(currentEntries));
                            _gameSelector.SelectedItem = currentEntries.FirstOrDefault(current =>
                                current.TitleId.Equals(selectedTitleId, StringComparison.OrdinalIgnoreCase));
                        }
                        finally
                        {
                            _gameSelector.EndUpdate();
                            _suppressGameSelectionChanged = false;
                        }
                    }));
                }
            }
            finally
            {
                throttle.Release();
                int done = Interlocked.Increment(ref completed);
                if (generation == _gameArtworkLoadGeneration && !IsDisposed && !Disposing && IsHandleCreated)
                {
                    BeginInvoke((MethodInvoker)(() =>
                    {
                        if (generation != _gameArtworkLoadGeneration || IsDisposed || Disposing)
                            return;

                        if (done == entries.Count)
                        {
                            int unresolved = _gameSelector.Items.Cast<object>()
                                .OfType<GameEntry>()
                                .Count(item => item.DisplayName.StartsWith("Unknown Title", StringComparison.Ordinal));

                            if (unresolved == 0)
                            {
                                SetGameScanStatus($"{entries.Count} game(s) loaded and sorted by title.");
                            }
                            else if (!providerFailureCounts.IsEmpty)
                            {
                                string counts = string.Join(", ", providerFailureCounts
                                    .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                                    .Select(pair => pair.Key + ": " + pair.Value));
                                string details =
                                    "Some title-name providers failed. " + unresolved +
                                    " name(s) remain unresolved. Provider failures: " + counts + "." +
                                    Environment.NewLine +
                                    string.Join(Environment.NewLine, providerFailureExamples);

                                SetGameScanStatus(
                                    $"{entries.Count} game(s) loaded. {unresolved} unresolved. Lookup errors detected. Hover for details.");
                                _gameScanStatusLabel.AccessibleDescription = details;
                                _tooltips.SetToolTip(_gameScanStatusLabel, details);
                            }
                            else
                            {
                                const string noMatchDetails =
                                    "The metadata providers completed without a reported connection or parsing error, " +
                                    "but did not return a matching title. Check that the GameData folder contains the correct eight-character Title IDs.";

                                SetGameScanStatus(
                                    $"{entries.Count} game(s) loaded. {unresolved} title name(s) were not found by metadata providers.");
                                _gameScanStatusLabel.AccessibleDescription = noMatchDetails;
                                _tooltips.SetToolTip(_gameScanStatusLabel, noMatchDetails);
                            }
                        }
                    }));
                }
            }
        });

        await Task.WhenAll(lookups);
    }

    private void SetGameScanStatus(string message)
    {
        _gameScanStatusLabel.Text = message;
        // Keep the live status text available to UI automation and assistive technology.
        _gameScanStatusLabel.AccessibleName = message;
        _gameScanStatusLabel.AccessibleDescription = string.Empty;
        _tooltips.SetToolTip(_gameScanStatusLabel, string.Empty);
    }

    private void CommitTitleIdLookup()
    {
        if (_suppressGameSelectionChanged)
            return;

        string entered = _titleIdBox.Text.Trim();
        if (entered.Length == 0)
        {
            RestoreSelectedTitleIdText();
            return;
        }

        string titleId = entered.ToUpperInvariant();
        if (!IsHex8(titleId))
        {
            SetGameScanStatus("Invalid Title ID. Enter exactly 8 hexadecimal characters.");
            RestoreSelectedTitleIdText();
            return;
        }

        GameEntry? entry = _gameSelector.Items.Cast<object>()
            .OfType<GameEntry>()
            .FirstOrDefault(candidate => candidate.TitleId.Equals(titleId, StringComparison.OrdinalIgnoreCase));

        if (entry is null)
        {
            SetGameScanStatus($"Title ID {titleId} was not found in the scanned GameData folder. Current selection was kept.");
            RestoreSelectedTitleIdText();
            return;
        }

        if (_selectedGameTitleId?.Equals(titleId, StringComparison.OrdinalIgnoreCase) == true)
        {
            _titleIdBox.Text = entry.TitleId;
            return;
        }

        if (!ConfirmDatabaseTableTransition())
        {
            RestoreGameSelectorSelection();
            RestoreSelectedTitleIdText();
            return;
        }

        _suppressGameSelectionChanged = true;
        try
        {
            _gameSelector.SelectedItem = entry;
        }
        finally
        {
            _suppressGameSelectionChanged = false;
        }

        ApplySelectedGame(entry, requireConfirmation: false);
        SetGameScanStatus($"Selected {entry.DisplayName}.");
    }

    private void RestoreSelectedTitleIdText()
    {
        // When no game is selected yet, preserve a valid manually entered ID.
        // Existing artwork workflows use this field directly even before a library scan.
        if (!string.IsNullOrEmpty(_selectedGameTitleId))
            _titleIdBox.Text = _selectedGameTitleId;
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
    private AssetFileRepairResult SaveToAllGameFolders(
        AssetFile assetFile, string fileName, params AssetType[] changedTypes)
    {
        var folders = FindAllGameFolders(out _);
        return AssetFileRepairWorkflow.SaveImagesToFolders(
            assetFile,
            fileName,
            folders,
            changedTypes,
            damagedPaths =>
            {
                string names = string.Join(Environment.NewLine,
                    damagedPaths.Select(path => $"  • {Path.GetFileName(Path.GetDirectoryName(path))}: {Path.GetFileName(path)}"));
                string message =
                    "One or more existing asset files are damaged. Aurorix can rebuild them using the replacement image and any artwork it can still read. " +
                    "Unreadable images will be lost. Byte-for-byte .bak backups will be created before any file is changed.\n\n" +
                    names + "\n\nContinue with repair?";
                return MessageBox.Show(
                    this,
                    message,
                    "Repair damaged artwork",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning) == DialogResult.Yes;
            });
    }

    private static string GetRepairStatusSuffix(AssetFileRepairResult result) =>
        result.RepairedCount == 0
            ? string.Empty
            : $" Repaired {result.RepairedCount} damaged asset file(s). Original files were backed up as .bak files.";

    private bool ConfirmArtworkOverwrite(
        IReadOnlyList<string> targetFolders, string fileName, params AssetType[] assetTypes)
    {
        var occupied = new List<string>();
        foreach (string folder in targetFolders)
        {
            string path = Path.Combine(folder, fileName);
            if (!File.Exists(path)) continue;

            try
            {
                var asset = AssetFile.LoadOrCreate(path, out bool damaged);
                if (damaged)
                {
                    MessageBox.Show(this,
                        $"Aurorix found damage in the existing asset file '{path}'. It cannot safely verify which artwork would be overwritten. No files were changed.",
                        "Cannot verify artwork", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                foreach (AssetType type in assetTypes)
                {
                    using var image = asset.GetImage(type);
                    if (image is not null)
                        occupied.Add($"{type} in {Path.GetFileName(folder)}");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    $"Aurorix couldn't verify the existing artwork in '{path}'. No files were changed. {ex.Message}",
                    "Cannot verify artwork", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        if (occupied.Count == 0) return true;
        string details = string.Join(Environment.NewLine, occupied.Distinct());
        return MessageBox.Show(this,
            $"The following artwork slots already contain images and will be replaced:{Environment.NewLine}{details}{Environment.NewLine}{Environment.NewLine}Continue?",
            "Confirm artwork overwrite", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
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


    private void ImportOfflineGameLists()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Import ISO2GOD Offline Game Lists",
            Filter = "ISO2GOD game lists (*.csv)|*.csv|All files (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true,
            RestoreDirectory = true,
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            GameListImportResult result = _gameTitleDatabase.ImportFiles(dialog.FileNames);
            int resolved = ApplyOfflineTitleNamesToCurrentGames();

            string message =
                "Offline title lists imported successfully.\r\n\r\n" +
                "Xbox 360 titles: " + result.Xbox360Titles.ToString("N0") + "\r\n" +
                "Original Xbox titles: " + result.OriginalXboxTitles.ToString("N0") + "\r\n" +
                "Current dropdown names updated: " + resolved.ToString("N0");

            SetGameScanStatus("Offline game lists imported. The dropdown can now resolve matching Title IDs without Wi-Fi.");
            MessageBox.Show(this, message, "Offline game lists imported",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                "Aurorix could not import the selected game lists.\r\n\r\n" + ex.Message,
                "Game-list import failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private async Task UpdateOfflineGameListsAsync(bool silent)
    {
        try
        {
            GameListRefreshResult result = await _gameTitleDatabase.RefreshAsync();
            if (IsDisposed || Disposing)
                return;

            int resolved = ApplyOfflineTitleNamesToCurrentGames();
            string sourceCounts =
                "Xbox 360: " + _gameTitleDatabase.Xbox360Count.ToString("N0") +
                ", Original Xbox: " + _gameTitleDatabase.OriginalXboxCount.ToString("N0");

            if (result.Updated)
            {
                string status = "Offline title lists ready (" + sourceCounts + ").";
                if (resolved > 0)
                    status += " " + resolved.ToString("N0") + " current game name(s) resolved locally.";
                SetGameScanStatus(status);

                if (!silent)
                {
                    string details = string.Join(Environment.NewLine, result.Failures);
                    string message = "Offline title lists updated.\r\n\r\n" + sourceCounts;
                    if (!string.IsNullOrWhiteSpace(details))
                        message += "\r\n\r\nSome sources could not be refreshed. Existing cached lists were kept:\r\n" + details;
                    MessageBox.Show(this, message, "Offline game lists",
                        MessageBoxButtons.OK,
                        result.Failures.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                }
            }
            else
            {
                string cachedStatus = _gameTitleDatabase.Xbox360Count + _gameTitleDatabase.OriginalXboxCount > 0
                    ? "Using cached offline title lists (" + sourceCounts + ")."
                    : "Offline title lists are not installed. Import the ISO2GOD CSV files or connect to the internet to download them.";

                SetGameScanStatus(cachedStatus);

                if (!silent)
                {
                    string failures = result.Failures.Count == 0
                        ? "No new title-list data was received."
                        : string.Join(Environment.NewLine, result.Failures);
                    MessageBox.Show(this,
                        cachedStatus + "\r\n\r\n" + failures,
                        "Offline game lists",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            }
        }
        catch (Exception ex)
        {
            if (IsDisposed || Disposing)
                return;

            string message = "Offline title-list update failed: " + ex.Message;
            SetGameScanStatus(message);
            if (!silent)
                MessageBox.Show(this, message, "Offline game lists",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private int ApplyOfflineTitleNamesToCurrentGames()
    {
        if (_gameSelector.Items.Count == 0)
            return 0;

        string? selectedTitleId = _selectedGameTitleId;
        GameEntry[] entries = UpdateGameEntriesFromOfflineLists(
            _gameSelector.Items.Cast<object>().OfType<GameEntry>(),
            _gameTitleDatabase.LookupTitleName,
            _gameTitleDatabase.IsOriginalXboxTitle,
            out int updatedCount);

        if (updatedCount == 0)
            return 0;

        _suppressGameSelectionChanged = true;
        _gameSelector.BeginUpdate();
        try
        {
            _gameSelector.Items.Clear();
            _gameSelector.Items.AddRange(BuildGameSelectorItems(entries));
            _gameSelector.SelectedItem = entries.FirstOrDefault(entry =>
                entry.TitleId.Equals(selectedTitleId, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _gameSelector.EndUpdate();
            _suppressGameSelectionChanged = false;
        }

        return updatedCount;
    }


}
