using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace AuroraAssetTool.Forms;

/// <summary>
/// Modal progress window for a library-wide screenshot fetch. It keeps one row per game
/// visible so a slow or unavailable provider for one title does not hide the rest of the batch.
/// </summary>
internal sealed class ScreenshotBatchProgressForm : Form
{
    private sealed class GameRow
    {
        public required ScreenshotBatchGame Game { get; init; }
        public required Panel Container { get; init; }
        public required Label TitleLabel { get; init; }
        public required Label StageLabel { get; init; }
        public required Label CountLabel { get; init; }
        public required Label TimingLabel { get; init; }
        public required ProgressBar ProgressBar { get; init; }
        public Stopwatch Stopwatch { get; } = new();
        public int Percent { get; set; }
        public int ProcessedItems { get; set; }
        public string? LastStage { get; set; }
        public bool Started { get; set; }
        public bool Finished { get; set; }
    }

    private readonly Dictionary<string, GameRow> _rows =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ProgressBar _overallProgress = new();
    private readonly Label _overallStatus = new();
    private readonly Label _overallTiming = new();
    private readonly Label _summaryLabel = new();
    private readonly Button _cancelButton = new();
    private readonly Stopwatch _batchStopwatch = Stopwatch.StartNew();
    private readonly int _gameCount;
    private bool _isComplete;
    private bool _cancellationRequested;

    public event EventHandler? CancellationRequested;

    public ScreenshotBatchProgressForm(IReadOnlyList<ScreenshotBatchGame> games, bool darkMode)
    {
        ArgumentNullException.ThrowIfNull(games);
        _gameCount = games.Count;

        Text = "Batch Screenshot Download";
        Name = "BatchScreenshotProgress";
        AccessibleName = "Batch screenshot download progress";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(850, 660);
        MinimumSize = new Size(760, 480);
        Font = new Font("Segoe UI", 9F);
        AutoScaleMode = AutoScaleMode.Font;

        Color background = darkMode ? Color.FromArgb(16, 16, 18) : SystemColors.Control;
        Color surface = darkMode ? Color.FromArgb(26, 26, 30) : SystemColors.Window;
        Color foreground = darkMode ? Color.Gainsboro : SystemColors.ControlText;
        Color secondary = darkMode ? Color.FromArgb(178, 180, 188) : SystemColors.GrayText;
        BackColor = background;
        ForeColor = foreground;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(14),
            BackColor = background,
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 1,
            RowCount = 2,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10),
            BackColor = background,
        };
        header.Controls.Add(new Label
        {
            Text = $"Downloading screenshots for {_gameCount} game(s)",
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            ForeColor = foreground,
            Margin = new Padding(0, 0, 0, 4),
        }, 0, 0);
        header.Controls.Add(new Label
        {
            Text = "Each row shows that game's progress, screenshot formatting count, elapsed time, and estimated time remaining.",
            AutoSize = true,
            MaximumSize = new Size(800, 0),
            ForeColor = secondary,
            Margin = Padding.Empty,
        }, 0, 1);
        root.Controls.Add(header, 0, 0);

        var overall = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 1,
            RowCount = 3,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10),
            BackColor = background,
        };
        _overallStatus.Name = "BatchOverallStatus";
        _overallStatus.AutoSize = true;
        _overallStatus.ForeColor = foreground;
        _overallStatus.Text = $"0/{_gameCount} games complete";
        _overallStatus.Margin = new Padding(0, 0, 0, 4);
        overall.Controls.Add(_overallStatus, 0, 0);

        _overallProgress.Name = "BatchOverallProgress";
        _overallProgress.Minimum = 0;
        _overallProgress.Maximum = 100;
        _overallProgress.Value = 0;
        _overallProgress.Dock = DockStyle.Top;
        _overallProgress.Height = 18;
        _overallProgress.Margin = new Padding(0, 0, 0, 4);
        overall.Controls.Add(_overallProgress, 0, 1);

        _overallTiming.AutoSize = true;
        _overallTiming.ForeColor = secondary;
        _overallTiming.Text = "Elapsed 00:00 · Estimating total time...";
        _overallTiming.Margin = Padding.Empty;
        overall.Controls.Add(_overallTiming, 0, 2);
        root.Controls.Add(overall, 0, 1);

        var scroll = new Panel
        {
            Name = "BatchGameProgressList",
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = background,
            Margin = Padding.Empty,
        };
        var list = new FlowLayoutPanel
        {
            Name = "BatchGameProgressRows",
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            BackColor = background,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        foreach (ScreenshotBatchGame game in games)
        {
            GameRow row = CreateGameRow(game, surface, foreground, secondary);
            _rows.Add(game.TitleId, row);
            list.Controls.Add(row.Container);
        }
        scroll.Controls.Add(list);
        root.Controls.Add(scroll, 0, 2);

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            Margin = new Padding(0, 10, 0, 0),
            BackColor = background,
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _summaryLabel.Name = "BatchSummary";
        _summaryLabel.AutoSize = true;
        _summaryLabel.MaximumSize = new Size(670, 0);
        _summaryLabel.ForeColor = secondary;
        _summaryLabel.Text = "Downloading one game at a time. Existing screenshots are preserved.";
        _summaryLabel.Margin = new Padding(0, 6, 10, 0);
        footer.Controls.Add(_summaryLabel, 0, 0);

        _cancelButton.Name = "BatchCancelOrClose";
        _cancelButton.Text = "Cancel";
        _cancelButton.Width = 104;
        _cancelButton.Height = 30;
        _cancelButton.Anchor = AnchorStyles.Right;
        _cancelButton.Click += (_, _) => HandleCancelOrClose();
        footer.Controls.Add(_cancelButton, 1, 0);
        root.Controls.Add(footer, 0, 3);

        Controls.Add(root);
        CancelButton = null;
        FormClosing += (_, e) =>
        {
            if (!_isComplete)
            {
                e.Cancel = true;
                RequestCancellation();
            }
        };
    }

    public void StartGame(string titleId)
    {
        RunOnUiThread(() =>
        {
            if (!_rows.TryGetValue(titleId, out GameRow? row) || row.Finished)
                return;

            if (!row.Started)
            {
                row.Started = true;
                row.Stopwatch.Start();
            }
            row.StageLabel.Text = "Resolving platform and checking screenshot assets...";
            row.CountLabel.Text = "Waiting for provider results";
            row.Percent = Math.Max(row.Percent, 1);
            row.ProgressBar.Value = row.Percent;
            UpdateTiming(row);
            RefreshOverallProgress();
        });
    }

    public void Report(ScreenshotBatchProgressUpdate update)
    {
        RunOnUiThread(() =>
        {
            if (!_rows.TryGetValue(update.TitleId, out GameRow? row) || row.Finished)
                return;

            if (!row.Started)
            {
                row.Started = true;
                row.Stopwatch.Start();
            }

            row.Percent = Math.Max(row.Percent, Math.Clamp(update.Percent, 0, 100));
            row.ProgressBar.Value = row.Percent;

            if (!string.Equals(row.LastStage, update.Stage, StringComparison.Ordinal))
            {
                row.LastStage = update.Stage;
                row.ProcessedItems = 0;
            }
            row.ProcessedItems = Math.Max(row.ProcessedItems, update.ProcessedItems);

            if (update.TotalItems > 0)
            {
                string verb = update.Stage.Contains("Formatting", StringComparison.OrdinalIgnoreCase)
                    ? "Formatting screenshots"
                    : update.Stage.Contains("Downloading", StringComparison.OrdinalIgnoreCase)
                        ? "Downloaded screenshots"
                        : update.Stage;
                row.StageLabel.Text = string.IsNullOrWhiteSpace(update.Detail)
                    ? update.Stage
                    : update.Detail;
                row.CountLabel.Text = $"{verb} {row.ProcessedItems}/{update.TotalItems}";
            }
            else
            {
                row.StageLabel.Text = string.IsNullOrWhiteSpace(update.Detail)
                    ? update.Stage
                    : update.Detail;
                row.CountLabel.Text = update.Stage;
            }

            UpdateTiming(row);
            RefreshOverallProgress();
        });
    }

    public void MarkGameComplete(string titleId, string? detail)
    {
        RunOnUiThread(() =>
        {
            if (!_rows.TryGetValue(titleId, out GameRow? row) || row.Finished)
                return;

            EnsureStarted(row);
            row.Percent = 100;
            row.ProgressBar.Value = 100;
            row.StageLabel.Text = string.IsNullOrWhiteSpace(detail) ? "Screenshots complete." : detail;
            row.CountLabel.Text = "Finished";
            row.Stopwatch.Stop();
            row.Finished = true;
            row.TimingLabel.Text = $"Completed in {FormatDuration(row.Stopwatch.Elapsed)}";
            RefreshOverallProgress();
        });
    }

    public void MarkGameFailed(string titleId, string detail)
    {
        RunOnUiThread(() =>
        {
            if (!_rows.TryGetValue(titleId, out GameRow? row) || row.Finished)
                return;

            EnsureStarted(row);
            row.Percent = 100;
            row.ProgressBar.Value = 100;
            row.StageLabel.Text = string.IsNullOrWhiteSpace(detail) ? "This game could not be completed." : detail;
            row.CountLabel.Text = "Failed or cancelled";
            row.Stopwatch.Stop();
            row.Finished = true;
            row.TimingLabel.Text = $"Stopped after {FormatDuration(row.Stopwatch.Elapsed)}";
            RefreshOverallProgress();
        });
    }

    public void MarkNotStarted(string titleId, string detail)
    {
        RunOnUiThread(() =>
        {
            if (!_rows.TryGetValue(titleId, out GameRow? row) || row.Finished)
                return;

            row.StageLabel.Text = detail;
            row.CountLabel.Text = "Not started";
            row.TimingLabel.Text = "No time recorded";
            row.Finished = true;
            RefreshOverallProgress();
        });
    }

    public void SetBatchProgress(int completed, int total)
    {
        RunOnUiThread(() =>
        {
            int safeCompleted = Math.Clamp(completed, 0, total);
            _summaryLabel.Text = $"{safeCompleted}/{total} game(s) processed.";
            RefreshOverallProgress();
        });
    }

    public void CompleteBatch(string summary, bool cancelled, IReadOnlyList<string> failures)
    {
        RunOnUiThread(() =>
        {
            _isComplete = true;
            _batchStopwatch.Stop();
            _summaryLabel.Text = summary;
            _overallStatus.Text = cancelled ? "Batch cancelled" : "Batch complete";
            _overallTiming.Text = $"Total elapsed time: {FormatDuration(_batchStopwatch.Elapsed)}";
            _cancelButton.Text = "Close";
            _cancelButton.Enabled = true;

            if (failures.Count > 0)
            {
                string failureText = string.Join(Environment.NewLine, failures);
                AccessibleDescription = summary + Environment.NewLine + failureText;
                _summaryLabel.AccessibleDescription = failureText;
            }

            if (!cancelled && _rows.Values.All(row => row.Finished))
                _overallProgress.Value = 100;
        });
    }

    private GameRow CreateGameRow(
        ScreenshotBatchGame game,
        Color surface,
        Color foreground,
        Color secondary)
    {
        var container = new Panel
        {
            Name = $"BatchGameRow_{game.TitleId}",
            AccessibleName = game.DisplayName,
            Width = 785,
            Height = 88,
            Margin = new Padding(0, 0, 0, 8),
            Padding = new Padding(8),
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = surface,
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 3,
            BackColor = surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var title = new Label
        {
            Name = $"BatchGameTitle_{game.TitleId}",
            Text = game.DisplayName,
            AutoSize = false,
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            Height = 20,
            Font = new Font(Font, FontStyle.Bold),
            ForeColor = foreground,
            Margin = new Padding(0, 0, 8, 3),
        };
        var timing = new Label
        {
            Name = $"BatchGameTiming_{game.TitleId}",
            Text = "Elapsed 00:00 · Estimating time...",
            AutoSize = false,
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = secondary,
            Margin = Padding.Empty,
        };
        var stage = new Label
        {
            Name = $"BatchGameStage_{game.TitleId}",
            Text = "Waiting",
            AutoSize = false,
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            ForeColor = foreground,
            Margin = new Padding(0, 0, 8, 2),
        };
        var progress = new ProgressBar
        {
            Name = $"BatchGameProgress_{game.TitleId}",
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            Dock = DockStyle.Fill,
            Height = 16,
            Style = ProgressBarStyle.Continuous,
            Margin = new Padding(0, 1, 0, 2),
        };
        var count = new Label
        {
            Name = $"BatchGameScreenshotCount_{game.TitleId}",
            Text = "Waiting",
            AutoSize = true,
            ForeColor = secondary,
            Margin = Padding.Empty,
        };

        layout.Controls.Add(title, 0, 0);
        layout.Controls.Add(timing, 1, 0);
        layout.Controls.Add(stage, 0, 1);
        layout.Controls.Add(progress, 1, 1);
        layout.Controls.Add(count, 0, 2);
        container.Controls.Add(layout);

        return new GameRow
        {
            Game = game,
            Container = container,
            TitleLabel = title,
            StageLabel = stage,
            CountLabel = count,
            TimingLabel = timing,
            ProgressBar = progress,
        };
    }

    private void EnsureStarted(GameRow row)
    {
        if (row.Started)
            return;
        row.Started = true;
        row.Stopwatch.Start();
    }

    private void UpdateTiming(GameRow row)
    {
        TimeSpan elapsed = row.Stopwatch.Elapsed;
        if (row.Percent >= 8 && elapsed.TotalSeconds >= 1)
        {
            double fraction = Math.Max(0.01, row.Percent / 100d);
            TimeSpan estimatedTotal = TimeSpan.FromSeconds(elapsed.TotalSeconds / fraction);
            TimeSpan remaining = TimeSpan.FromSeconds(
                Math.Max(0, estimatedTotal.TotalSeconds - elapsed.TotalSeconds));
            row.TimingLabel.Text =
                $"Elapsed {FormatDuration(elapsed)} · Est. total {FormatDuration(estimatedTotal)} · {FormatDuration(remaining)} left";
        }
        else
        {
            row.TimingLabel.Text = $"Elapsed {FormatDuration(elapsed)} · Estimating time remaining...";
        }
    }

    private void RefreshOverallProgress()
    {
        if (_rows.Count == 0)
            return;

        double fraction = _rows.Values.Sum(row => row.Percent / 100d) / _rows.Count;
        _overallProgress.Value = Math.Clamp((int)Math.Round(fraction * 100), 0, 100);

        int completed = _rows.Values.Count(row => row.Finished);
        _overallStatus.Text = $"{completed}/{_gameCount} games complete · Overall {_overallProgress.Value}%";

        TimeSpan elapsed = _batchStopwatch.Elapsed;
        if (fraction >= 0.08 && elapsed.TotalSeconds >= 1)
        {
            TimeSpan estimatedTotal = TimeSpan.FromSeconds(elapsed.TotalSeconds / fraction);
            TimeSpan remaining = TimeSpan.FromSeconds(
                Math.Max(0, estimatedTotal.TotalSeconds - elapsed.TotalSeconds));
            _overallTiming.Text =
                $"Elapsed {FormatDuration(elapsed)} · Estimated remaining {FormatDuration(remaining)}";
        }
        else
        {
            _overallTiming.Text = $"Elapsed {FormatDuration(elapsed)} · Estimating total time...";
        }
    }

    private void HandleCancelOrClose()
    {
        if (_isComplete)
        {
            Close();
            return;
        }
        RequestCancellation();
    }

    private void RequestCancellation()
    {
        if (_isComplete || _cancellationRequested)
            return;

        _cancellationRequested = true;
        _cancelButton.Text = "Cancelling...";
        _cancelButton.Enabled = false;
        _summaryLabel.Text = "Cancellation requested. The current network request may need to finish first.";
        CancellationRequested?.Invoke(this, EventArgs.Empty);
    }

    private void RunOnUiThread(Action action)
    {
        if (IsDisposed || Disposing)
            return;

        if (!IsHandleCreated || InvokeRequired)
        {
            if (!IsHandleCreated)
                return;
            try
            {
                BeginInvoke((MethodInvoker)(() => RunOnUiThread(action)));
            }
            catch (InvalidOperationException)
            {
                // The dialog may be closing while a worker reports progress.
            }
            return;
        }

        action();
    }

    private static string FormatDuration(TimeSpan duration)
    {
        duration = TimeSpan.FromSeconds(Math.Max(0, duration.TotalSeconds));
        return duration.TotalHours >= 1
            ? duration.ToString(String.Concat("hh", "\\:", "mm", "\\:", "ss"))
            : duration.ToString(String.Concat("mm", "\\:", "ss"));
    }
}
