using System.Data;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using Aurorix.AssetFormat;

namespace Aurorix.Forms;

internal sealed record ScreenshotBatchGame(string TitleId, string DisplayName);

internal sealed record ScreenshotBatchProgressUpdate(
    string TitleId,
    string Stage,
    int Percent,
    int ProcessedItems,
    int TotalItems,
    string Detail);

public sealed partial class MainForm
{
    // Screenshots tab
    private readonly ThemedComboBox _screenshotSelector = new();
    private readonly ThemedPreviewBox _screenshotPreview = new();
    private readonly Label _screenshotStatusLabel = new();
    private AssetFile? _loadedScreenshotsFile;
    private string? _loadedScreenshotsPath;
    private int _displayedScreenshotIndex = -1;

    // ---------------- Screenshots tab ----------------

    private TabPage BuildScreenshotsTab()
    {
        var page = new TabPage("Screenshots");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var loadRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var loadButton = new Button { Text = "Load Screenshots", AutoSize = true };
        SetCompactButtonIcon(loadButton, AurorixIcon.Folder);
        loadButton.Click += (_, _) => LoadScreenshotsAsset(forceReload: true);
        loadRow.Controls.Add(loadButton);

        layout.Controls.Add(loadRow, 0, 0);

        var selectRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        selectRow.Controls.Add(new Label { Text = "Select screenshot:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        _screenshotSelector.Name = "ScreenshotSelector";
        _screenshotSelector.DropDownStyle = ComboBoxStyle.DropDownList;
        _screenshotSelector.Width = 160;
        for (int i = 1; i <= 20; i++)
            _screenshotSelector.Items.Add($"Screenshot {i}");
        _screenshotSelector.SelectedIndexChanged += (_, _) => ShowSelectedScreenshot();
        _screenshotSelector.SelectedIndex = 0; // show a real selection immediately, matching the other tabs' ready-to-use look
        selectRow.Controls.Add(_screenshotSelector);
        layout.Controls.Add(selectRow, 0, 1);

        _screenshotPreview.SizeMode = PictureBoxSizeMode.Zoom;
        _screenshotPreview.Dock = DockStyle.Fill;
        _screenshotPreview.BackColor = Color.WhiteSmoke;
        EnableImageDrop(_screenshotPreview, ApplyScreenshotFile);
        layout.Controls.Add(_screenshotPreview, 0, 2);

        var buttonRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var replaceButton = new Button { Name = "ReplaceSelectedScreenshot", Text = "Replace selected screenshot from file...", AutoSize = true };
        SetCompactButtonIcon(replaceButton, AurorixIcon.Import);
        replaceButton.Click += (_, _) => ReplaceScreenshotFromFile();
        buttonRow.Controls.Add(replaceButton);

        _screenshotStatusLabel.Name = "ScreenshotStatus";
        buttonRow.Controls.Add(_screenshotStatusLabel);
        _screenshotStatusLabel.Margin = new Padding(12, 8, 0, 0);
        _screenshotStatusLabel.AutoSize = true;
        layout.Controls.Add(buttonRow, 0, 3);

        page.Controls.Add(layout);
        return page;
    }

    private static AssetType ScreenshotTypeForIndex(int index) => (AssetType)(1u << (5 + index)); // 0-based index -> Screenshot1..20

    private static int CountScreenshotSlots(AssetFile file)
    {
        int count = 0;
        for (int index = 0; index < 20; index++)
        {
            using var image = file.GetImage(ScreenshotTypeForIndex(index));
            if (image is not null)
                count++;
        }
        return count;
    }

    private static int CountPresentScreenshotSlots(AssetFile file)
    {
        int count = 0;
        for (int index = 0; index < 20; index++)
        {
            if (file.HasImage(ScreenshotTypeForIndex(index)))
                count++;
        }
        return count;
    }

    private static int FindFirstPopulatedScreenshotIndex(AssetFile file)
    {
        // HasImage checks the slot descriptor without decoding its pixel payload.
        // Decoding all twenty slots just to find the first populated one made tab
        // navigation needlessly expensive for large screenshot assets.
        for (int index = 0; index < 20; index++)
        {
            if (file.HasImage(ScreenshotTypeForIndex(index)))
                return index;
        }
        return -1;
    }

    private sealed record PreparedScreenshotSet(
        AssetFile Asset,
        int Count,
        int InvalidImages,
        int DuplicateImages,
        IReadOnlyList<(string SourcePixels, string AssetPixels)> Fingerprints);

    private sealed record ScreenshotMergeResult(int TotalCount, int AddedCount, int DuplicateCount);

    private static string ComputeScreenshotFingerprint(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] dimensions = new byte[8];
        BitConverter.GetBytes(bitmap.Width).CopyTo(dimensions, 0);
        BitConverter.GetBytes(bitmap.Height).CopyTo(dimensions, 4);
        hash.AppendData(dimensions);

        var rectangle = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(
            rectangle,
            System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            byte[] row = new byte[checked(bitmap.Width * 4)];
            for (int y = 0; y < bitmap.Height; y++)
            {
                IntPtr rowPointer = IntPtr.Add(data.Scan0, checked(y * data.Stride));
                Marshal.Copy(rowPointer, row, 0, row.Length);
                hash.AppendData(row);
            }

            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static PreparedScreenshotSet PrepareScreenshotImages(
        IReadOnlyList<byte[]> images,
        bool useCompression,
        Action<int, int>? reportFormattingProgress = null,
        CancellationToken cancellationToken = default)
    {
        var prepared = AssetFile.CreateNew();
        var fingerprints = new List<(string SourcePixels, string AssetPixels)>();
        var seenSourceFingerprints = new HashSet<string>(StringComparer.Ordinal);
        int invalidImages = 0;
        int duplicateImages = 0;

        int processedImages = 0;
        foreach (byte[] imageBytes in images)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // The Aurora asset format supports 20 screenshots. Continue counting and
                // reporting any additional provider results without storing beyond that limit.
                if (fingerprints.Count >= 20)
                    continue;

                using var bitmap = ImageIO.LoadBitmap(imageBytes);
                string sourceFingerprint = ComputeScreenshotFingerprint(bitmap);
                if (seenSourceFingerprints.Contains(sourceFingerprint))
                {
                    duplicateImages++;
                    continue;
                }

                AssetType slot = ScreenshotTypeForIndex(fingerprints.Count);
                prepared.ReplaceImage(slot, bitmap, useCompression);

                // BC3 is lossy. Store a second fingerprint of the exact pixels produced by
                // the Aurora texture so a saved BC3 screenshot matches on the next retry.
                using var encodedBitmap = prepared.GetImage(slot)
                    ?? throw new InvalidDataException("The prepared screenshot could not be reopened.");
                string assetFingerprint = ComputeScreenshotFingerprint(encodedBitmap);

                fingerprints.Add((sourceFingerprint, assetFingerprint));
                seenSourceFingerprints.Add(sourceFingerprint);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // Keep valid gallery entries even when one downloaded response cannot be converted.
                invalidImages++;
            }
            finally
            {
                processedImages++;
                reportFormattingProgress?.Invoke(processedImages, images.Count);
            }
        }

        return new PreparedScreenshotSet(
            prepared,
            fingerprints.Count,
            invalidImages,
            duplicateImages,
            fingerprints);
    }

    private static int AppendScreenshotImages(
        AssetFile asset,
        IReadOnlyList<byte[]> images,
        bool useCompression)
    {
        PreparedScreenshotSet prepared = PrepareScreenshotImages(images, useCompression);
        return AppendPreparedScreenshotImages(
            asset,
            prepared.Asset,
            prepared.Fingerprints).TotalCount;
    }

    private static ScreenshotMergeResult AppendPreparedScreenshotImages(
        AssetFile asset,
        AssetFile preparedImages,
        IReadOnlyList<(string SourcePixels, string AssetPixels)> preparedFingerprints)
    {
        asset.CompactScreenshots();

        // Fingerprint decoded pixels instead of .asset bytes. The prepared image carries both
        // its source-pixel hash and its encoded-pixel hash to cover RGBA8 and lossy BC3 assets.
        var seenFingerprints = new HashSet<string>(StringComparer.Ordinal);
        int existingCount = 0;
        for (int index = 0; index < 20; index++)
        {
            using var existingImage = asset.GetImage(ScreenshotTypeForIndex(index));
            if (existingImage is null)
                continue;

            existingCount++;
            seenFingerprints.Add(ComputeScreenshotFingerprint(existingImage));
        }

        int addedCount = 0;
        int duplicateCount = 0;
        var mappings = new List<(AssetType SourceType, AssetType TargetType)>(
            Math.Min(preparedFingerprints.Count, 20 - existingCount));

        for (int index = 0; index < preparedFingerprints.Count; index++)
        {
            var fingerprint = preparedFingerprints[index];
            if (seenFingerprints.Contains(fingerprint.SourcePixels) ||
                seenFingerprints.Contains(fingerprint.AssetPixels))
            {
                duplicateCount++;
                continue;
            }

            if (addedCount >= 20 - existingCount)
                break;

            seenFingerprints.Add(fingerprint.SourcePixels);
            seenFingerprints.Add(fingerprint.AssetPixels);
            mappings.Add((
                ScreenshotTypeForIndex(index),
                ScreenshotTypeForIndex(existingCount + addedCount)));
            addedCount++;
        }

        asset.CopyImagesFrom(preparedImages, mappings);
        return new ScreenshotMergeResult(existingCount + addedCount, addedCount, duplicateCount);
    }

    private void LoadScreenshotsAsset(bool createIfMissing = true, bool forceReload = false)
    {
        string? folder = FindGameFolder(out string error);
        if (folder is null)
        {
            _loadedScreenshotsFile = null;
            _loadedScreenshotsPath = null;
            SetPreviewImage(_screenshotPreview, null);
            _screenshotStatusLabel.Text = "Not loaded.";
            MessageBox.Show(this, error, "Can't load", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string titleId = _titleIdBox.Text.Trim();
        string assetPath = Path.Combine(folder, $"SS{titleId}.asset");
        bool assetExists = File.Exists(assetPath);

        _tooltips.SetToolTip(_screenshotStatusLabel, assetPath);
        if (!createIfMissing && !assetExists)
        {
            _loadedScreenshotsFile = null;
            _loadedScreenshotsPath = null;
            SetPreviewImage(_screenshotPreview, null);
            _screenshotStatusLabel.Text = $"No screenshots for the selected game in {Path.GetFileName(folder)}.";
            return;
        }

        // Reuse the loaded asset when navigating away from and back to Screenshots.
        // Explicit Load Screenshots requests still force a disk refresh.
        if (!forceReload && assetExists && _loadedScreenshotsFile is not null &&
            string.Equals(_loadedScreenshotsPath, assetPath, StringComparison.OrdinalIgnoreCase))
        {
            int cachedCount = CountPresentScreenshotSlots(_loadedScreenshotsFile);
            int cachedFirst = FindFirstPopulatedScreenshotIndex(_loadedScreenshotsFile);
            int selectedIndex = _screenshotSelector.SelectedIndex;
            if (selectedIndex < 0 ||
                !_loadedScreenshotsFile.HasImage(ScreenshotTypeForIndex(selectedIndex)))
            {
                selectedIndex = cachedFirst >= 0 ? cachedFirst : 0;
            }

            if (_screenshotSelector.SelectedIndex != selectedIndex)
                _screenshotSelector.SelectedIndex = selectedIndex;
            else if (_displayedScreenshotIndex != selectedIndex || _screenshotPreview.Image is null)
                ShowSelectedScreenshot();
            _screenshotStatusLabel.Text = cachedCount == 0
                ? $"The screenshot asset in {Path.GetFileName(folder)} contains no valid screenshots."
                : $"Loaded {cachedCount} screenshot(s) from {Path.GetFileName(folder)}.";
            return;
        }

        _loadedScreenshotsFile = null;
        _loadedScreenshotsPath = null;
        _displayedScreenshotIndex = -1;
        SetPreviewImage(_screenshotPreview, null);
        _screenshotStatusLabel.Text = "Not loaded.";

        try
        {
            _loadedScreenshotsFile = AssetFile.LoadOrCreate(assetPath, out bool damaged);
            _loadedScreenshotsPath = assetPath;
            int screenshotCount = CountPresentScreenshotSlots(_loadedScreenshotsFile);
            int firstPopulatedIndex = FindFirstPopulatedScreenshotIndex(_loadedScreenshotsFile);

            // Existing assets can have sparse slots. Select the first actual image rather
            // than leaving the preview on an empty Screenshot 1 slot.
            _screenshotSelector.SelectedIndex = firstPopulatedIndex >= 0
                ? firstPopulatedIndex
                : 0;
            ShowSelectedScreenshot();

            _tooltips.SetToolTip(_screenshotStatusLabel, assetPath);
            _screenshotStatusLabel.Text = damaged
                ? $"{DamagedFileNote} {screenshotCount} valid screenshot slot(s) remain."
                : screenshotCount == 0
                    ? $"The screenshot asset in {Path.GetFileName(folder)} contains no valid screenshots."
                    : $"Loaded {screenshotCount} screenshot(s) from {Path.GetFileName(folder)}.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "load the asset", assetPath), "Load failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowSelectedScreenshot()
    {
        if (_loadedScreenshotsFile is null || _screenshotSelector.SelectedIndex < 0)
            return;

        int selectedIndex = _screenshotSelector.SelectedIndex;
        if (_displayedScreenshotIndex == selectedIndex && _screenshotPreview.Image is not null)
            return;

        var type = ScreenshotTypeForIndex(selectedIndex);
        Image? image = _loadedScreenshotsFile.GetImage(type);
        SetPreviewImage(_screenshotPreview, image);
        _displayedScreenshotIndex = image is null ? -1 : selectedIndex;
        _screenshotStatusLabel.Text = image is null ? "Empty slot." : "Loaded.";
    }

    private void ReplaceScreenshotFromFile()
    {
        using var dialog = new OpenFileDialog { Filter = ImageIO.OpenFileDialogFilter };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        ApplyScreenshotFile(dialog.FileName);
    }

    private void ApplyScreenshotFile(string path)
    {
        // Always re-read from disk for the CURRENT Title ID (see ApplyIconOrBannerFile),
        // but preserve the slot the user selected before the reload.
        int selectedIndex = _screenshotSelector.SelectedIndex;
        _loadedScreenshotsFile = null;
        _loadedScreenshotsPath = null;
        _displayedScreenshotIndex = -1;
        LoadScreenshotsAsset();
        if (_loadedScreenshotsFile is null) return; // LoadScreenshotsAsset already showed the error
        if (selectedIndex >= 0 && _screenshotSelector.SelectedIndex != selectedIndex)
            _screenshotSelector.SelectedIndex = selectedIndex;
        if (_screenshotSelector.SelectedIndex < 0)
            _screenshotSelector.SelectedIndex = 0;

        var type = ScreenshotTypeForIndex(_screenshotSelector.SelectedIndex);

        try
        {
            using var newImage = ImageIO.LoadBitmap(path);
            _loadedScreenshotsFile.ReplaceImage(type, newImage, _useCompression);
            SetPreviewImage(_screenshotPreview, _loadedScreenshotsFile.GetImage(type));
            string titleId = _titleIdBox.Text.Trim();
            AssetFileRepairResult saveResult = SaveToAllGameFolders(_loadedScreenshotsFile, $"SS{titleId}.asset", type);
            int savedCount = saveResult.SavedCount;
            _screenshotStatusLabel.Text = saveResult.Cancelled
                ? "Repair cancelled. No files were changed."
                : ArtworkSaveStatus.Format("Screenshot", savedCount) + GetRepairStatusSuffix(saveResult);
            if (saveResult.Cancelled)
            {
                LoadScreenshotsAsset();
                _screenshotStatusLabel.Text = "Repair cancelled. No files were changed.";
                return;
            }
            if (savedCount == 0)
            {
                // No destination was written. Restore the on-disk screenshot preview.
                LoadScreenshotsAsset();
                MessageBox.Show(this, _screenshotStatusLabel.Text, "Save failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }
        catch (Exception ex)
        {
            // Restore the disk version after a failed save so the preview never implies
            // that an unpersisted screenshot replacement succeeded.
            LoadScreenshotsAsset();
            MessageBox.Show(this, FileOperationError.Format(ex, "apply the image"), "Save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

}
