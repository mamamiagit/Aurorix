using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Aurorix.AssetFormat;

namespace Aurorix.Forms;

internal sealed record MissingArtworkReportItem(
    string TitleId,
    string DisplayName,
    IReadOnlyList<AssetType> MissingAssets);

internal sealed class MissingArtworkReportForm : Form
{
    private readonly ListView _items = new();
    private readonly Label _status = new();
    private readonly Button _fetchSelectedButton = new();
    private readonly Button _fetchAllButton = new();
    private readonly Button _cancelButton = new();
    private readonly Button _closeButton = new();
    private readonly Func<MissingArtworkReportItem, CancellationToken, Task<string>> _fetchItem;
    private CancellationTokenSource? _operationCancellation;
    private bool _running;

    public MissingArtworkReportForm(
        IReadOnlyList<MissingArtworkReportItem> items,
        bool darkMode,
        Color accentColor,
        Func<MissingArtworkReportItem, CancellationToken, Task<string>> fetchItem)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(fetchItem);
        _fetchItem = fetchItem;

        Color background = darkMode ? Color.FromArgb(16, 16, 18) : SystemColors.Control;
        Color foreground = darkMode ? Color.Gainsboro : SystemColors.ControlText;
        Color inputBackground = darkMode ? Color.FromArgb(26, 26, 30) : SystemColors.Window;
        Text = "Missing Artwork Report";
        Name = "MissingArtworkReport";
        Width = 720;
        Height = 470;
        MinimumSize = new Size(600, 360);
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = background;
        ForeColor = foreground;
        Font = new Font("Segoe UI", 9F);
        HandleCreated += (_, _) => ApplyTitleBarTheme(darkMode);

        var heading = new Label
        {
            AutoSize = true,
            Text = $"{items.Count} title ID(s) have missing artwork. Check one or more rows, or fetch all.",
            ForeColor = foreground,
            Margin = new Padding(0, 0, 0, 8)
        };

        _items.Name = "MissingArtworkItems";
        _items.AccessibleName = "Missing artwork items";
        _items.Dock = DockStyle.Fill;
        _items.View = View.Details;
        _items.CheckBoxes = true;
        _items.FullRowSelect = true;
        _items.MultiSelect = false;
        _items.GridLines = true;
        _items.HideSelection = false;
        _items.BorderStyle = BorderStyle.FixedSingle;
        _items.BackColor = inputBackground;
        _items.ForeColor = foreground;
        _items.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _items.Columns.Add("Title ID", 100);
        _items.Columns.Add("Game", 210);
        _items.Columns.Add("Missing artwork", 190);
        _items.Columns.Add("Status", 150);
        foreach (MissingArtworkReportItem item in items)
        {
            var row = new ListViewItem(item.TitleId) { Tag = item };
            row.SubItems.Add(item.DisplayName);
            row.SubItems.Add(string.Join(", ", item.MissingAssets.Select(AssetLabel)));
            row.SubItems.Add("Not fetched");
            _items.Items.Add(row);
        }

        _status.Name = "MissingArtworkStatus";
        _status.AutoSize = true;
        _status.Text = "Online recovery uses the existing provider and fallback pipeline. Backgrounds may be unavailable.";
        _status.ForeColor = foreground;
        _status.MaximumSize = new Size(660, 0);
        _status.Margin = new Padding(0, 8, 0, 8);

        ConfigureButton(_fetchSelectedButton, "Fetch checked", "FetchSelectedMissingArtwork", accentColor, inputBackground, foreground);
        ConfigureButton(_fetchAllButton, "Fetch all", "FetchAllMissingArtwork", accentColor, inputBackground, foreground);
        ConfigureButton(_cancelButton, "Cancel fetch", "CancelMissingArtworkFetch", accentColor, inputBackground, foreground);
        ConfigureButton(_closeButton, "Close", "CloseMissingArtworkReport", accentColor, inputBackground, foreground);
        _fetchSelectedButton.Click += async (_, _) => await FetchAsync(fetchAll: false);
        _fetchAllButton.Click += async (_, _) => await FetchAsync(fetchAll: true);
        _cancelButton.Click += (_, _) => _operationCancellation?.Cancel();
        _closeButton.Click += (_, _) => Close();
        _cancelButton.Enabled = false;

        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = Padding.Empty,
        };
        actions.Controls.AddRange(new Control[]
        {
            _fetchSelectedButton, _fetchAllButton, _cancelButton, _closeButton
        });

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(12),
            BackColor = background,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(heading, 0, 0);
        layout.Controls.Add(_items, 0, 1);
        layout.Controls.Add(_status, 0, 2);
        layout.Controls.Add(actions, 0, 3);
        Controls.Add(layout);

        FormClosing += (_, e) =>
        {
            if (_running)
            {
                _operationCancellation?.Cancel();
                e.Cancel = true;
                _status.Text = "Cancelling the active fetch. Close the report when it finishes.";
            }
        };
    }

    private async Task FetchAsync(bool fetchAll)
    {
        if (_running)
            return;

        List<ListViewItem> selected = fetchAll
            ? _items.Items.Cast<ListViewItem>().ToList()
            : _items.CheckedItems.Cast<ListViewItem>().ToList();
        if (selected.Count == 0)
        {
            _status.Text = "Check at least one row before choosing Fetch checked.";
            return;
        }

        _running = true;
        using var cancellation = new CancellationTokenSource();
        _operationCancellation = cancellation;
        _fetchSelectedButton.Enabled = false;
        _fetchAllButton.Enabled = false;
        _cancelButton.Enabled = true;
        _closeButton.Enabled = false;
        int succeeded = 0;
        int failed = 0;
        try
        {
            for (int index = 0; index < selected.Count; index++)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                ListViewItem row = selected[index];
                if (row.Tag is not MissingArtworkReportItem item)
                    continue;

                row.SubItems[3].Text = "Fetching...";
                _status.Text = $"Fetching {item.TitleId} ({index + 1}/{selected.Count})...";
                try
                {
                    string result = await _fetchItem(item, cancellation.Token);
                    row.SubItems[3].Text = result;
                    if (result.Contains("saved to", StringComparison.OrdinalIgnoreCase) ||
                        result.Contains("already valid", StringComparison.OrdinalIgnoreCase))
                        succeeded++;
                    else
                        failed++;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    row.SubItems[3].Text = "Cancelled";
                    throw;
                }
                catch (Exception ex)
                {
                    row.SubItems[3].Text = "Failed: " + ex.Message;
                    failed++;
                }
            }

            _status.Text = cancellation.IsCancellationRequested
                ? $"Fetch cancelled. {succeeded} item(s) updated; {failed} item(s) failed or unavailable."
                : $"Fetch finished. {succeeded} item(s) updated; {failed} item(s) failed or unavailable.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _status.Text = $"Fetch cancelled. {succeeded} item(s) updated; {failed} item(s) failed or unavailable.";
        }
        finally
        {
            _operationCancellation = null;
            _running = false;
            _fetchSelectedButton.Enabled = true;
            _fetchAllButton.Enabled = true;
            _cancelButton.Enabled = false;
            _closeButton.Enabled = true;
        }
    }

    private static string AssetLabel(AssetType type) => type switch
    {
        AssetType.Boxart => "Boxart/Cover",
        AssetType.Background => "Background",
        AssetType.Icon => "Icon",
        _ => type.ToString()
    };

    private static void ConfigureButton(
        Button button,
        string text,
        string name,
        Color accentColor,
        Color background,
        Color foreground)
    {
        button.Name = name;
        button.Text = text;
        button.AutoSize = true;
        button.MinimumSize = new Size(92, 30);
        button.UseVisualStyleBackColor = false;
        button.FlatStyle = FlatStyle.Flat;
        button.BackColor = background;
        button.ForeColor = foreground;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = accentColor;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(
            Math.Max(0, background.R - 8),
            Math.Max(0, background.G - 8),
            Math.Max(0, background.B - 8));
    }

    private void ApplyTitleBarTheme(bool darkMode)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            return;

        int enabled = darkMode ? 1 : 0;
        const int immersiveDarkModeWindows11 = 20;
        const int immersiveDarkModeWindows10 = 19;
        int result = DwmSetWindowAttribute(Handle, immersiveDarkModeWindows11, ref enabled, sizeof(int));
        if (result < 0)
            _ = DwmSetWindowAttribute(Handle, immersiveDarkModeWindows10, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int attributeValue,
        int attributeSize);
}
