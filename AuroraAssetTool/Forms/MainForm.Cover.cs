using System.Data;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using AuroraAssetTool.AssetFormat;

namespace AuroraAssetTool.Forms;

public sealed partial class MainForm
{
    // Boxart/Cover tab
    private readonly ThemedPreviewBox _coverPreview = new();
    private readonly Label _coverStatusLabel = new();
    private AssetFile? _loadedCoverFile;
    private string? _loadedCoverPath;

    // ---------------- Boxart/Cover tab (local file load/replace, auto-saves) ----------------

    private TabPage BuildBoxartTab()
    {
        var page = new TabPage("Boxart/Cover");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var loadRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var loadButton = new Button { Text = "Load Cover", AutoSize = true };
        SetCompactButtonIcon(loadButton, AurorixIcon.Folder);
        loadButton.Click += (_, _) => LoadCoverAsset();
        loadRow.Controls.Add(loadButton);
        layout.Controls.Add(loadRow, 0, 0);

        _coverPreview.SizeMode = PictureBoxSizeMode.Zoom;
        _coverPreview.Dock = DockStyle.Fill;
        _coverPreview.BackColor = Color.WhiteSmoke;
        EnableImageDrop(_coverPreview, ApplyCoverFile);
        layout.Controls.Add(_coverPreview, 0, 1);

        var buttonRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var replaceButton = new Button { Name = "ReplaceCoverFromFile", Text = "Replace Cover from file...", AutoSize = true };
        SetCompactButtonIcon(replaceButton, AurorixIcon.Import);
        replaceButton.Click += (_, _) => ReplaceCoverFromFile();        buttonRow.Controls.Add(replaceButton);

        _coverStatusLabel.Name = "CoverStatus";
        buttonRow.Controls.Add(_coverStatusLabel);
        _coverStatusLabel.Margin = new Padding(12, 8, 0, 0);
        _coverStatusLabel.AutoSize = true;
        layout.Controls.Add(buttonRow, 0, 2);

        page.Controls.Add(layout);
        return page;
    }    private void LoadCoverAsset(bool createIfMissing = true)
    {
        _loadedCoverFile = null;
        _loadedCoverPath = null;
        SetPreviewImage(_coverPreview, null);
        _coverStatusLabel.Text = "Not loaded.";
        string? folder = FindGameFolder(out string error);
        if (folder is null) { MessageBox.Show(this, error, "Can't load", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

        string titleId = _titleIdBox.Text.Trim();
        string assetPath = Path.Combine(folder, $"GC{titleId}.asset");

        if (!createIfMissing && !File.Exists(assetPath))
        {
            _coverStatusLabel.Text = "No cover artwork for the selected game.";
            return;
        }

        try
        {
            _loadedCoverFile = AssetFile.LoadOrCreate(assetPath, out bool damaged);
            _loadedCoverPath = assetPath;
            SetPreviewImage(_coverPreview, _loadedCoverFile.GetImage(AssetType.Boxart));
            _coverStatusLabel.Text = damaged ? DamagedFileNote : _coverPreview.Image is null ? "No boxart set yet." : "Loaded.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "load the asset", assetPath), "Load failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ReplaceCoverFromFile()
    {
        using var dialog = new OpenFileDialog { Filter = ImageIO.OpenFileDialogFilter };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        ApplyCoverFile(dialog.FileName);
    }

    private void ApplyCoverFile(string path)
    {
        // Always reload the file for the current Title ID and GameData folder. The cached
        // object may belong to a previously selected game.
        _loadedCoverFile = null;
        _loadedCoverPath = null;
        LoadCoverAsset();
        if (_loadedCoverFile is null) return; // LoadCoverAsset already showed the error

        try
        {
            using var loaded = ImageIO.LoadBitmap(path);
            Bitmap final = _autoResizeCoverArt
                ? ImageIO.ResizeToFit(loaded, ImageIO.AuroraCoverWidth, ImageIO.AuroraCoverHeight)
                : loaded;
            try
            {
                _loadedCoverFile.ReplaceImage(AssetType.Boxart, final, _useCompression);
            }
            finally
            {
                if (!ReferenceEquals(final, loaded)) final.Dispose();
            }
            SetPreviewImage(_coverPreview, _loadedCoverFile.GetImage(AssetType.Boxart));
            string titleId = _titleIdBox.Text.Trim();
            AssetFileRepairResult saveResult = SaveToAllGameFolders(_loadedCoverFile, $"GC{titleId}.asset", AssetType.Boxart);
            if (saveResult.Cancelled)
            {
                LoadCoverAsset();
                _coverStatusLabel.Text = "Repair cancelled. No files were changed.";
                return;
            }
            int savedCount = saveResult.SavedCount;
            if (savedCount == 0)
                throw new IOException("No matching GameData folders were found. The cover was not saved.");
            string sizeNote = _autoResizeCoverArt ? $"resized to {ImageIO.AuroraCoverWidth}x{ImageIO.AuroraCoverHeight}, " : "";
            _coverStatusLabel.Text = (savedCount > 1
                ? $"Saved ({sizeNote}{(_useCompression ? "BC3" : "uncompressed")}) to {savedCount} matching folders."
                : $"Saved ({sizeNote}{(_useCompression ? "BC3" : "uncompressed")}).") + GetRepairStatusSuffix(saveResult);
        }
        catch (Exception ex)
        {
            // The in-memory asset and preview were changed before the multi-folder save.
            // Restore the on-disk version so a failed write never looks like a saved image.
            LoadCoverAsset();
            MessageBox.Show(this, FileOperationError.Format(ex, "apply the image"), "Save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

}
