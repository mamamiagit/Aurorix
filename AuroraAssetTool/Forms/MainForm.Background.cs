using System.Data;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using AuroraAssetTool.AssetFormat;

namespace AuroraAssetTool.Forms;

public sealed partial class MainForm
{
    // Background tab
    private readonly ThemedPreviewBox _backgroundPreview = new();
    private readonly Label _backgroundStatusLabel = new();
    private AssetFile? _loadedBackgroundFile;
    private string? _loadedBackgroundPath;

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
        SetCompactButtonIcon(loadButton, AurorixIcon.Folder);
        loadButton.Click += (_, _) => LoadBackgroundAsset();
        loadRow.Controls.Add(loadButton);
        layout.Controls.Add(loadRow, 0, 0);

        _backgroundPreview.SizeMode = PictureBoxSizeMode.Zoom;
        _backgroundPreview.Dock = DockStyle.Fill;
        _backgroundPreview.BackColor = Color.WhiteSmoke;
        EnableImageDrop(_backgroundPreview, ApplyBackgroundFile);
        layout.Controls.Add(_backgroundPreview, 0, 1);

        var buttonRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var replaceButton = new Button { Name = "ReplaceBackgroundFromFile", Text = "Replace Background from file...", AutoSize = true };
        SetCompactButtonIcon(replaceButton, AurorixIcon.Import);
        replaceButton.Click += (_, _) => ReplaceBackgroundFromFile();
        buttonRow.Controls.Add(replaceButton);

        _backgroundStatusLabel.Name = "BackgroundStatus";
        buttonRow.Controls.Add(_backgroundStatusLabel);
        _backgroundStatusLabel.Margin = new Padding(12, 8, 0, 0);
        _backgroundStatusLabel.AutoSize = true;
        layout.Controls.Add(buttonRow, 0, 2);

        page.Controls.Add(layout);
        return page;
    }

    private void LoadBackgroundAsset(bool createIfMissing = true)
    {
        _loadedBackgroundFile = null;
        _loadedBackgroundPath = null;
        SetPreviewImage(_backgroundPreview, null);
        _backgroundStatusLabel.Text = "Not loaded.";
        string? folder = FindGameFolder(out string error);
        if (folder is null) { MessageBox.Show(this, error, "Can't load", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

        string titleId = _titleIdBox.Text.Trim();
        string assetPath = Path.Combine(folder, $"BK{titleId}.asset");

        if (!createIfMissing && !File.Exists(assetPath))
        {
            _backgroundStatusLabel.Text = "No background artwork for the selected game.";
            return;
        }

        try
        {
            _loadedBackgroundFile = AssetFile.LoadOrCreate(assetPath, out bool damaged);
            _loadedBackgroundPath = assetPath;
            SetPreviewImage(_backgroundPreview, _loadedBackgroundFile.GetImage(AssetType.Background));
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
        // Reload for the currently selected game instead of reusing a previous game's asset.
        _loadedBackgroundFile = null;
        _loadedBackgroundPath = null;
        LoadBackgroundAsset();
        if (_loadedBackgroundFile is null) return;

        try
        {
            using var newImage = ImageIO.LoadBitmap(path);
            _loadedBackgroundFile.ReplaceImage(AssetType.Background, newImage, _useCompression);
            SetPreviewImage(_backgroundPreview, _loadedBackgroundFile.GetImage(AssetType.Background));
            string titleId = _titleIdBox.Text.Trim();
            AssetFileRepairResult saveResult = SaveToAllGameFolders(_loadedBackgroundFile, $"BK{titleId}.asset", AssetType.Background);
            if (saveResult.Cancelled)
            {
                LoadBackgroundAsset();
                _backgroundStatusLabel.Text = "Repair cancelled. No files were changed.";
                return;
            }
            int savedCount = saveResult.SavedCount;
            if (savedCount == 0)
                throw new IOException("No matching GameData folders were found. The background was not saved.");
            _backgroundStatusLabel.Text = (savedCount > 1 ? $"Saved to {savedCount} matching folders." : "Saved.") + GetRepairStatusSuffix(saveResult);
        }
        catch (Exception ex)
        {
            // Restore the disk version after a failed save. The edited preview must not
            // imply that the replacement was persisted.
            LoadBackgroundAsset();
            MessageBox.Show(this, FileOperationError.Format(ex, "apply the image"), "Save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

}
