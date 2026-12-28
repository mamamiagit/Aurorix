using System.Data;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;
using AuroraAssetTool.AssetFormat;

namespace AuroraAssetTool.Forms;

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

            string summary = result.GamesWithGaps == 0
                ? $"All {result.TotalGames} game(s) have Boxart, Background, and Icon set."
                : $"{result.GamesWithGaps} of {result.TotalGames} game(s) are missing artwork:\r\n\r\n{result.Report}";

            _toolsStatusLabel.Text = $"Artwork check complete: {result.GamesWithGaps} game(s) with missing artwork.";
            ShowReportDialog("Missing Artwork Report", summary);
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

        var report = new System.Text.StringBuilder();
        int gamesWithGaps = 0;

        for (int i = 0; i < folders.Count; i++)
        {
            string folderName = folders[i]!;
            string titleId = folderName[..8];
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

            int completed = i + 1;
            if (completed == folders.Count || completed % 20 == 0)
                progress?.Report($"Checking missing artwork... {completed}/{folders.Count} folders");
        }

        return new MissingArtworkScanResult(folders.Count, gamesWithGaps, report.ToString());
    }

    private sealed record MissingArtworkScanResult(int TotalGames, int GamesWithGaps, string Report);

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
            Text = "Get a free key at dev.twitch.tv/console/apps.",
            AutoSize = true,
            Location = new Point(12, 12),
        };
        dialog.Controls.Add(info);

        dialog.Controls.Add(new Label { Text = "Client ID:", AutoSize = true, Location = new Point(12, 45) });
        var clientIdBox = new TextBox { Name = "IgdbClientId", Text = _settings.IgdbClientId, Location = new Point(110, 42), Width = 320 };
        dialog.Controls.Add(clientIdBox);

        dialog.Controls.Add(new Label { Text = "Client Secret:", AutoSize = true, Location = new Point(12, 75) });
        var clientSecretBox = new TextBox { Name = "IgdbClientSecret", Text = _settings.IgdbClientSecret, Location = new Point(110, 72), Width = 320, UseSystemPasswordChar = true };
        dialog.Controls.Add(clientSecretBox);

        var saveButton = new Button { Name = "SaveIgdbCredentials", Text = "Save", Location = new Point(270, 115), Width = 80 };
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

            var confirmation = MessageBox.Show(this,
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
                                    detail = "No screenshots were saved. Check provider availability and IGDB settings.";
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
    private sealed record GameEntry(
        string TitleId,
        string DisplayName,
        ArtworkPlatform Platform = ArtworkPlatform.Xbox360) : IGameSelectorEntry
    {
        public override string ToString() => DisplayName;
    }

    private static object[] BuildGameSelectorItems(IEnumerable<GameEntry> entries)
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

        using var throttle = new SemaphoreSlim(4);
        var loads = entries.Select(async entry =>
        {
            await throttle.WaitAsync();
            try
            {
                Bitmap? image = iconPaths.TryGetValue(entry.TitleId, out string? iconPath)
                    ? await Task.Run(() => LoadLocalGameIcon(iconPath))
                    : null;
                if (image is null) return;

                if (IsDisposed || !IsHandleCreated || generation != _gameArtworkLoadGeneration)
                {
                    image.Dispose();
                    return;
                }

                try
                {
                    BeginInvoke((MethodInvoker)(() =>
                    {
                        if (IsDisposed || generation != _gameArtworkLoadGeneration)
                            image.Dispose();
                        else
                            _gameSelector.SetGameImage(entry.TitleId, image);
                    }));
                }
                catch (InvalidOperationException)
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
            JsonSerializer.Deserialize<Dictionary<string, string>>(json);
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
            _gameScanStatusLabel.Text = "Scanning folders...";

            try
            {
                if (!Directory.Exists(gameData))
                {
                    _gameScanStatusLabel.Text = $"GameData folder not found: {gameData}";
                    return;
                }

                // Directory enumeration can be slow on USB drives or large libraries, so keep it
                // off the UI thread. Game discovery remains local and does not require a connection.
                Dictionary<string, string> uiTestNames = GetUiTestGameNameOverrides();
                HashSet<string> uiTestOriginalXboxIds = GetUiTestOriginalXboxTitleIds();
                var entries = await Task.Run(() => GetGameTitleIds(gameData)
                    .Select(titleId =>
                    {
                        bool hasOfflineName = OfflineGameNameCatalog.TryGet(titleId, out OfflineGameTitle? offlineTitle);
                        string displayName = uiTestNames.TryGetValue(titleId, out string? configuredName)
                            ? configuredName
                            : hasOfflineName ? offlineTitle!.Name : "Unknown Title";

                        // UI tests define their own fixture platform. Normal scans use the
                        // platform in the bundled list, falling back to Xbox 360 for unknown IDs.
                        ArtworkPlatform platform = AppSettings.IsUiTestMode
                            ? uiTestOriginalXboxIds.Contains(titleId)
                                ? ArtworkPlatform.OriginalXbox
                                : ArtworkPlatform.Xbox360
                            : hasOfflineName && offlineTitle!.IsOriginalXbox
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
                _gameScanStatusLabel.Text = entries.Count == 0
                    ? "No game folders found (expected TitleId_ContentId names)."
                    : unresolvedCount == 0
                        ? $"{entries.Count} game(s) loaded from the bundled offline title lists."
                        : $"{entries.Count} game(s) loaded. {offlineResolvedCount} name(s) resolved offline; looking up {unresolvedCount} remaining name(s) online.";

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
                    _gameScanStatusLabel.Text = FileOperationError.Format(ex, "scan the GameData folder", gameData);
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
        var lookups = unresolvedEntries.Select(async entry =>
        {
            await throttle.WaitAsync();
            try
            {
                string? name = null;
                ArtworkPlatform platform = entry.Platform;

                // x360db is the primary source for Xbox 360 titles.
                try
                {
                    var xbox360Info = await _x360Db.GetGameInfoAsync(entry.TitleId);
                    name = xbox360Info?.TitleFull;
                    if (!string.IsNullOrWhiteSpace(name))
                        platform = ArtworkPlatform.Xbox360;
                }
                catch { /* Continue to the other title databases. */ }

                // MobCat's exact Title ID index identifies Original Xbox entries when
                // the Xbox 360 index has no matching game.
                if (string.IsNullOrWhiteSpace(name))
                {
                    try
                    {
                        string? originalName = await _originalXbox.GetTitleNameAsync(entry.TitleId);
                        if (!string.IsNullOrWhiteSpace(originalName))
                        {
                            name = originalName;
                            platform = ArtworkPlatform.OriginalXbox;
                        }
                    }
                    catch { /* Continue to the final fallback. */ }
                }

                if (string.IsNullOrWhiteSpace(name))
                {
                    try
                    {
                        name = await _xboxUnity.LookupTitleNameAsync(entry.TitleId);
                        if (!string.IsNullOrWhiteSpace(name))
                            platform = ArtworkPlatform.Xbox360;
                    }
                    catch { /* Local game discovery must still work offline. */ }
                }

                if (generation == _gameArtworkLoadGeneration && !string.IsNullOrWhiteSpace(name) && !IsDisposed && IsHandleCreated)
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
                if (generation == _gameArtworkLoadGeneration && !IsDisposed && IsHandleCreated)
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
                            _gameScanStatusLabel.Text = unresolved == 0
                                ? $"{entries.Count} game(s) loaded and sorted by title."
                                : $"{entries.Count} game(s) loaded and sorted. {unresolved} title name(s) could not be resolved.";
                        }
                    }));
                }
            }
        });

        await Task.WhenAll(lookups);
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
            _gameScanStatusLabel.Text = "Invalid Title ID. Enter exactly 8 hexadecimal characters.";
            RestoreSelectedTitleIdText();
            return;
        }

        GameEntry? entry = _gameSelector.Items.Cast<object>()
            .OfType<GameEntry>()
            .FirstOrDefault(candidate => candidate.TitleId.Equals(titleId, StringComparison.OrdinalIgnoreCase));

        if (entry is null)
        {
            _gameScanStatusLabel.Text = $"Title ID {titleId} was not found in the scanned GameData folder. Current selection was kept.";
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
        _gameScanStatusLabel.Text = $"Selected {entry.DisplayName}.";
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
    private int SaveToAllGameFolders(AssetFile assetFile, string fileName, params AssetType[] changedTypes) =>
        SaveImagesToFolders(assetFile, fileName, FindAllGameFolders(out _), changedTypes);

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

    private static int SaveImagesToFolders(
        AssetFile assetFile, string fileName, IReadOnlyList<string> folders, params AssetType[] changedTypes)
    {
        if (changedTypes.Length == 0)
            throw new ArgumentException("At least one changed asset slot must be specified.", nameof(changedTypes));

        // Preflight every destination before the first write so one damaged file cannot
        // cause a partially completed multi-folder update.
        foreach (string folder in folders)
            _ = AssetFile.LoadOrCreatePreservingExisting(Path.Combine(folder, fileName));

        foreach (string folder in folders)
        {
            string path = Path.Combine(folder, fileName);
            var target = AssetFile.LoadOrCreatePreservingExisting(path);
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

}
