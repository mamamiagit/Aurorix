using System.Drawing;
using System.Windows.Forms;

namespace AuroraAssetTool.Forms;

public sealed partial class MainForm
{
    private readonly ThemedTabControl _advancedTabs = new();

    private TabPage BuildAdvancedTab()
    {
        var page = new TabPage("Advanced");
        // Use the same owner-drawn tab control as the main workspace so nested tabs
        // follow the selected light/dark palette instead of retaining the white native header.
        var tabs = _advancedTabs;
        tabs.Dock = DockStyle.Fill;
        tabs.Padding = new Point(10, 4);
        tabs.Selecting += (_, e) =>
        {
            if (!ConfirmDatabaseTableTransition())
                e.Cancel = true;
        };
        tabs.SelectedIndexChanged += (_, _) =>
        {
            if (tabs.SelectedTab?.Text == "Metadata")
                _metadataStatusLabel.Text = IsHex8(_titleIdBox.Text.Trim())
                    ? $"Ready for metadata lookup: {_titleIdBox.Text.Trim()}."
                    : "Select a game to begin.";
        };

        tabs.TabPages.Add(BuildDatabaseTab());

        var metadataPage = new TabPage("Metadata");
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(12),
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var description = new Label
        {
            AutoSize = true,
            Text = "Preview changes before updating content.db.",
            Margin = new Padding(0, 0, 0, 12),
        };
        layout.Controls.Add(description, 0, 0);

        var singleGameGroup = new ThemedGroupBox
        {
            Text = "Single-game metadata",
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(10),
            Margin = new Padding(0, 0, 0, 10),
        };
        var singleGameRow = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            WrapContents = false,
            Padding = new Padding(4),
        };
        var applySingleButton = new Button
        {
            Name = "ApplyMetadataToSelectedGame",
            Text = "Apply Metadata to Selected Game",
            AutoSize = true,
            MinimumSize = new Size(220, 30),
        };
        SetButtonIcon(applySingleButton, AurorixIcon.Metadata);
        applySingleButton.Click += async (_, _) => await ApplyX360DbMetadataToContentDbAsync();
        singleGameRow.Controls.Add(applySingleButton);
        singleGameGroup.Controls.Add(singleGameRow);
        layout.Controls.Add(singleGameGroup, 0, 1);

        var batchGroup = new ThemedGroupBox
        {
            Text = "Batch metadata",
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(10),
            Margin = new Padding(0, 0, 0, 10),
        };
        var batchRow = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            WrapContents = false,
            Padding = new Padding(4),
        };
        _batchMetadataButton.Name = "BatchApplyMetadata";
        _batchMetadataButton.Text = "Batch Apply Metadata";
        _batchMetadataButton.AutoSize = true;
        _batchMetadataButton.MinimumSize = new Size(180, 30);
        SetButtonIcon(_batchMetadataButton, AurorixIcon.BatchEdit);
        _batchMetadataButton.Click += async (_, _) => await BatchApplyX360DbMetadataAsync();
        batchRow.Controls.Add(_batchMetadataButton);
        batchGroup.Controls.Add(batchRow);
        layout.Controls.Add(batchGroup, 0, 2);

        _metadataStatusLabel.Name = "MetadataStatus";
        _metadataStatusLabel.AutoSize = true;
        _metadataStatusLabel.Dock = DockStyle.Fill;
        _metadataStatusLabel.Margin = new Padding(0, 10, 0, 0);
        _metadataStatusLabel.Text = "Select a game to begin.";
        layout.Controls.Add(_metadataStatusLabel, 0, 3);

        metadataPage.Controls.Add(layout);
        tabs.TabPages.Add(metadataPage);
        page.Controls.Add(tabs);
        return page;
    }
}
