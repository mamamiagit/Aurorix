using System.Data;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using AuroraAssetTool.AssetFormat;

namespace AuroraAssetTool.Forms;

public sealed partial class MainForm
{
    // Icon/Banner tab
    private readonly ThemedPreviewBox _iconPreview = new();
    private readonly ThemedPreviewBox _bannerPreview = new();
    private readonly Label _iconBannerStatusLabel = new();
    private AssetFile? _loadedIconBannerFile;
    private string? _loadedIconBannerPath;
    private AssetType _selectedIconBannerType = AssetType.Icon;

    // ---------------- Icon/Banner tab ----------------

    private TabPage BuildIconBannerTab()
    {
        var page = new TabPage("Icon/Banner");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var loadRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var loadButton = new Button { Text = "Load Icon/Banner", AutoSize = true };
        SetCompactButtonIcon(loadButton, AurorixIcon.Folder);
        loadButton.Click += (_, _) => LoadIconBannerAsset();
        loadRow.Controls.Add(loadButton);
        layout.Controls.Add(loadRow, 0, 0);

        layout.Controls.Add(new Label { Text = "Icon Preview (click to select)", AutoSize = true, Margin = new Padding(0, 8, 0, 2) }, 0, 1);
        _iconPreview.Name = "IconPreview";
        _iconPreview.SizeMode = PictureBoxSizeMode.Zoom;
        _iconPreview.Width = 96;
        _iconPreview.Height = 96;
        _iconPreview.BackColor = Color.WhiteSmoke;
        _iconPreview.Cursor = Cursors.Hand;
        _iconPreview.IsSelected = true;
        _iconPreview.Click += (_, _) => SelectIconOrBanner(AssetType.Icon);
        EnableImageDrop(_iconPreview, path => { SelectIconOrBanner(AssetType.Icon); ApplyIconOrBannerFile(AssetType.Icon, path); });
        layout.Controls.Add(_iconPreview, 0, 2);

        layout.Controls.Add(new Label { Text = "Banner Preview (click to select)", AutoSize = true, Margin = new Padding(0, 8, 0, 2) }, 0, 3);
        _bannerPreview.Name = "BannerPreview";
        _bannerPreview.SizeMode = PictureBoxSizeMode.Zoom;
        _bannerPreview.Width = 430;
        _bannerPreview.Height = 160;
        _bannerPreview.BackColor = Color.WhiteSmoke;
        _bannerPreview.Cursor = Cursors.Hand;
        _bannerPreview.Click += (_, _) => SelectIconOrBanner(AssetType.Banner);
        EnableImageDrop(_bannerPreview, path => { SelectIconOrBanner(AssetType.Banner); ApplyIconOrBannerFile(AssetType.Banner, path); });
        layout.Controls.Add(_bannerPreview, 0, 4);

        var buttonRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 12, 0, 0) };
        var replaceButton = new Button { Name = "ReplaceSelectedIconBanner", Text = "Replace selected...", AutoSize = true };
        SetCompactButtonIcon(replaceButton, AurorixIcon.Import);
        replaceButton.Click += (_, _) => ReplaceIconOrBanner();
        buttonRow.Controls.Add(replaceButton);

        _iconBannerStatusLabel.Name = "IconBannerStatus";
        buttonRow.Controls.Add(_iconBannerStatusLabel);
        _iconBannerStatusLabel.Margin = new Padding(12, 8, 0, 0);
        _iconBannerStatusLabel.AutoSize = true;
        layout.Controls.Add(buttonRow, 0, 5);

        page.Controls.Add(layout);
        return page;
    }

    private void SelectIconOrBanner(AssetType type)
    {
        _selectedIconBannerType = type;
        _iconPreview.IsSelected = type == AssetType.Icon;
        _bannerPreview.IsSelected = type == AssetType.Banner;
        _iconPreview.Invalidate();
        _bannerPreview.Invalidate();
        _iconBannerStatusLabel.Text = $"{(type == AssetType.Icon ? "Icon" : "Banner")} selected.";
    }

    private void LoadIconBannerAsset(bool createIfMissing = true)
    {
        _loadedIconBannerFile = null;
        _loadedIconBannerPath = null;
        SetPreviewImage(_iconPreview, null);
        SetPreviewImage(_bannerPreview, null);
        _iconBannerStatusLabel.Text = "Not loaded.";
        string? folder = FindGameFolder(out string error);
        if (folder is null) { MessageBox.Show(this, error, "Can't load", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

        string titleId = _titleIdBox.Text.Trim();
        string assetPath = Path.Combine(folder, $"GL{titleId}.asset");

        if (!createIfMissing && !File.Exists(assetPath))
        {
            _iconBannerStatusLabel.Text = "No icon or banner artwork for the selected game.";
            return;
        }

        try
        {
            _loadedIconBannerFile = AssetFile.LoadOrCreate(assetPath, out bool damaged);
            _loadedIconBannerPath = assetPath;
            SetPreviewImage(_iconPreview, _loadedIconBannerFile.GetImage(AssetType.Icon));
            SetPreviewImage(_bannerPreview, _loadedIconBannerFile.GetImage(AssetType.Banner));
            SelectIconOrBanner(AssetType.Icon);
            _iconBannerStatusLabel.Text = damaged ? DamagedFileNote : "Loaded.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "load the asset", assetPath), "Load failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ReplaceIconOrBanner()
    {
        using var dialog = new OpenFileDialog { Filter = ImageIO.OpenFileDialogFilter };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        ApplyIconOrBannerFile(_selectedIconBannerType, dialog.FileName);
    }

    private void ApplyIconOrBannerFile(AssetType type, string path)
    {
        // Always re-read the file from disk for the CURRENT Title ID before changing it. Reusing
        // a copy loaded earlier could belong to a different game (or be out of date) and would
        // write that other game's artwork into this one.
        _loadedIconBannerFile = null;
        LoadIconBannerAsset();
        if (_loadedIconBannerFile is null) return; // LoadIconBannerAsset already showed the error
        SelectIconOrBanner(type); // loading resets the selection to Icon

        var preview = type == AssetType.Icon ? _iconPreview : _bannerPreview;

        try
        {
            using var newImage = ImageIO.LoadBitmap(path);
            _loadedIconBannerFile.ReplaceImage(type, newImage, _useCompression);
            SetPreviewImage(preview, _loadedIconBannerFile.GetImage(type));
            string titleId = _titleIdBox.Text.Trim();
            AssetFileRepairResult saveResult = SaveToAllGameFolders(_loadedIconBannerFile, $"GL{titleId}.asset", type);
            string slotName = type == AssetType.Icon ? "Icon" : "Banner";
            int savedCount = saveResult.SavedCount;
            _iconBannerStatusLabel.Text = saveResult.Cancelled
                ? "Repair cancelled. No files were changed."
                : ArtworkSaveStatus.Format(slotName, savedCount) + GetRepairStatusSuffix(saveResult);
            if (saveResult.Cancelled)
            {
                LoadIconBannerAsset();
                SelectIconOrBanner(type);
                _iconBannerStatusLabel.Text = "Repair cancelled. No files were changed.";
                return;
            }
            if (savedCount == 0)
            {
                // No destination was written. Restore the on-disk previews instead of
                // leaving the unpersisted replacement visible.
                string failureMessage = _iconBannerStatusLabel.Text;
                LoadIconBannerAsset();
                SelectIconOrBanner(type);
                _iconBannerStatusLabel.Text = failureMessage;
                MessageBox.Show(this, failureMessage, "Save failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }
        catch (Exception ex)
        {
            // Restore both previews from disk after a failed save so the unsaved replacement
            // is never shown as though it had been persisted.
            LoadIconBannerAsset();
            SelectIconOrBanner(type);
            MessageBox.Show(this, FileOperationError.Format(ex, "apply the image"), "Save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

}
