using System.Data;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using AuroraAssetTool.AssetFormat;

namespace AuroraAssetTool.Forms;

public sealed partial class MainForm
{
    /// <summary>
    /// Fetches x360db's metadata for the current Title ID, compares it against what's already
    /// in content.db, shows exactly what would change, and only writes if the user confirms.
    /// GenreFlag and LiveRaters are deliberately left untouched because x360db does not
    /// provide the verified encoded genre flags or a rating-count value. Its user_rating is an
    /// average score and is written only to LiveRating after the user reviews the preview.
    /// </summary>
    private async Task ApplyX360DbMetadataToContentDbAsync()
    {
        string titleId = _titleIdBox.Text.Trim();
        if (!IsHex8(titleId))
        {
            MessageBox.Show(this, "Enter an 8-character hexadecimal Title ID first.", "Missing Title ID", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string? dbPath = LocateContentDb();
        if (dbPath is null) return;

        _x360DbStatusLabel.Text = "Checking Original Xbox metadata...";
        OriginalXboxGameInfo? originalInfo = null;
        X360DbGameInfo? x360Info = null;
        string? originalError = null;
        bool skipOriginalMetadata = AppSettings.IsUiTestMode &&
            string.Equals(Environment.GetEnvironmentVariable("AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA"), "1", StringComparison.Ordinal);
        if (!skipOriginalMetadata)
        {
            try
            {
                originalInfo = await _originalXbox.GetGameInfoAsync(titleId);
            }
            catch (Exception ex)
            {
                originalError = ex.Message;
            }
        }

        // A Title ID match alone is not enough. The Original Xbox index may only have a title
        // and publisher, so ask x360db for any missing fields and merge the best available data.
        // UI tests can skip the external Original Xbox source while using a local x360db fixture.
        bool needsFallback = skipOriginalMetadata || MetadataFallbackPolicy.ShouldQueryXbox360Fallback(originalInfo);
        if (needsFallback)
        {
            _x360DbStatusLabel.Text = "Checking x360db...";
            try { x360Info = await _x360Db.GetGameInfoAsync(titleId); }
            catch (Exception ex)
            {
                if (originalInfo is null)
                {
                    _x360DbStatusLabel.Text = $"Metadata lookup failed: {ex.Message}";
                    return;
                }
            }
        }

        if (!titleId.Equals(_titleIdBox.Text.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            _x360DbStatusLabel.Text = "Metadata lookup discarded because the selected Title ID changed.";
            return;
        }

        if (originalInfo is null && x360Info is null)
        {
            _x360DbStatusLabel.Text = originalError is null
                ? $"Title ID {titleId} wasn't found by either metadata source."
                : $"Original Xbox lookup failed ({originalError}) and x360db had no match.";
            return;
        }

        string? titleName = MetadataFallbackPolicy.FirstAvailable(originalInfo?.TitleName, x360Info?.TitleFull);
        string? description = MetadataFallbackPolicy.FirstAvailable(originalInfo?.Description, x360Info?.DescriptionFull);
        string? publisher = MetadataFallbackPolicy.FirstAvailable(originalInfo?.Publisher, x360Info?.Publisher);
        string? developer = MetadataFallbackPolicy.FirstAvailable(originalInfo?.Developer, x360Info?.Developer);
        string? releaseDate = NormalizeReleaseDate(MetadataFallbackPolicy.FirstAvailable(originalInfo?.ReleaseDate, x360Info?.ReleaseDate));
        double? liveRating = ParseLiveRating(x360Info?.UserRating);

        List<ContentDbFieldChange> changes;
        try
        {
            changes = ContentDbUpdater.PreviewChanges(dbPath, titleId,
                titleName, description, publisher, developer, releaseDate, liveRating);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Failed to read content.db: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (changes.Count == 0)
        {
            _x360DbStatusLabel.Text = $"No changes to make for {titleId}. The available sources had no additional fields to apply, or the game isn't in ContentItems/DvdCache yet.";
            return;
        }

        var preview = new System.Text.StringBuilder();
        preview.AppendLine($"This will update content.db for Title ID {titleId}:");
        preview.AppendLine();
        foreach (var change in changes)
        {
            preview.AppendLine($"{FormatChangeLabel(change)}:");
            preview.AppendLine($"  From: {TruncateForPreview(change.OldValue)}");
            preview.AppendLine($"  To:   {TruncateForPreview(change.NewValue)}");
            preview.AppendLine();
        }
        if (x360Info is not null && liveRating is not null)
            preview.AppendLine("LiveRating uses x360db's average user rating. The current x360db schema does not provide a LiveRaters count, so that column will be left unchanged.");
        preview.AppendLine("Apply these changes to content.db now?");

        var confirm = MessageBox.Show(this, preview.ToString(), "Confirm content.db update",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes) { _x360DbStatusLabel.Text = "content.db update cancelled."; return; }

        try
        {
            string backupPath = ContentDbUpdater.BackupDatabase(dbPath);
            int updated = ContentDbUpdater.ApplyPreviewChanges(dbPath, changes, createBackup: false);
            _x360DbStatusLabel.Text =
                $"Updated {updated} row(s) in content.db. Backup: {Path.GetFileName(backupPath)}";
        }
        catch (Exception ex)
        {
            _x360DbStatusLabel.Text = $"Failed to update content.db: {ex.Message}";
        }
    }

    /// <summary>
    /// Looks up every Title ID in both metadata sources. Original Xbox is checked first using
    /// MobCat's exact Title ID index; IDs not found there fall back to x360db. All proposed
    /// changes are combined into one preview and written only after confirmation and backup.
    /// </summary>
    private async Task BatchApplyX360DbMetadataAsync()
    {
        string? dbPath = LocateContentDb();
        if (dbPath is null) return;

        _batchMetadataButton.Enabled = false;
        try
        {
            List<string> titleIds;
            try
            {
                titleIds = await Task.Run(() => ContentDbUpdater.GetAllTitleIdsHex(dbPath));
            }
            catch (Exception readEx)
            {
                MessageBox.Show(this, $"Failed to read content.db: {readEx.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (titleIds.Count == 0)
            {
                MessageBox.Show(this, "No games were found in content.db yet. Aurora adds them itself when it scans your drive.",
                    "Nothing to update", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // Warm the Original Xbox client's cached source files before concurrent lookups.
            // This avoids multiple first-run downloads racing to the same temporary cache file.
            var originalInfos = new OriginalXboxGameInfo?[titleIds.Count];
            var originalLookupFailed = new bool[titleIds.Count];
            bool skipOriginalMetadata = AppSettings.IsUiTestMode &&
                string.Equals(Environment.GetEnvironmentVariable("AURORIX_UI_TEST_SKIP_ORIGINAL_XBOX_METADATA"), "1", StringComparison.Ordinal);
            if (!skipOriginalMetadata)
            {
                try
                {
                    originalInfos[0] = await _originalXbox.GetGameInfoAsync(titleIds[0]);
                }
                catch
                {
                    originalLookupFailed[0] = true;
                }

                int originalCompleted = 1;
                using (var throttle = new SemaphoreSlim(3))
                {
                    var originalLookups = titleIds.Skip(1).Select(async (titleId, offset) =>
                    {
                        await throttle.WaitAsync();
                        try
                        {
                            originalInfos[offset + 1] = await _originalXbox.GetGameInfoAsync(titleId);
                        }
                        catch
                        {
                            originalLookupFailed[offset + 1] = true;
                        }
                        finally
                        {
                            throttle.Release();
                            int done = Interlocked.Increment(ref originalCompleted);
                            if (IsHandleCreated)
                                BeginInvoke((MethodInvoker)(() => _metadataStatusLabel.Text =
                                    $"Checking Original Xbox metadata... {done}/{titleIds.Count}"));
                        }
                    });
                    await Task.WhenAll(originalLookups);
                }
            }

            var x360Indexes = Enumerable.Range(0, titleIds.Count)
                .Where(i => MetadataFallbackPolicy.ShouldQueryXbox360Fallback(originalInfos[i]))
                .ToList();
            var x360Infos = new X360DbGameInfo?[titleIds.Count];
            var x360LookupFailed = new bool[titleIds.Count];
            int x360Completed = 0;
            using (var throttle = new SemaphoreSlim(5))
            {
                var x360Lookups = x360Indexes.Select(async index =>
                {
                    await throttle.WaitAsync();
                    try
                    {
                        x360Infos[index] = await _x360Db.GetGameInfoAsync(titleIds[index]);
                    }
                    catch
                    {
                        x360LookupFailed[index] = true;
                    }
                    finally
                    {
                        throttle.Release();
                        int done = Interlocked.Increment(ref x360Completed);
                        if (IsHandleCreated)
                            BeginInvoke((MethodInvoker)(() => _metadataStatusLabel.Text =
                                $"Checking Xbox 360 metadata... {done}/{x360Indexes.Count}"));
                    }
                });
                await Task.WhenAll(x360Lookups);
            }

            var items = new List<ContentDbBatchItem>();
            var metadataFound = new bool[titleIds.Count];
            var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int originalCount = 0;
            int x360Count = 0;
            int x360SupplementCount = 0;
            int ratedCount = 0;
            for (int i = 0; i < titleIds.Count; i++)
            {
                var originalInfo = originalInfos[i];
                var x360Info = x360Infos[i];
                if (originalInfo is null && x360Info is null) continue;
                metadataFound[i] = true;

                // Prefer Original Xbox values, then fill any gaps from x360db. x360db's
                // user_rating is an average score, not a rating count.
                double? liveRating = ParseLiveRating(x360Info?.UserRating);
                if (liveRating is not null) ratedCount++;

                var metadata = new ContentDbMetadata(
                    MetadataFallbackPolicy.FirstAvailable(originalInfo?.TitleName, x360Info?.TitleFull),
                    MetadataFallbackPolicy.FirstAvailable(originalInfo?.Description, x360Info?.DescriptionFull),
                    MetadataFallbackPolicy.FirstAvailable(originalInfo?.Publisher, x360Info?.Publisher),
                    MetadataFallbackPolicy.FirstAvailable(originalInfo?.Developer, x360Info?.Developer),
                    NormalizeReleaseDate(MetadataFallbackPolicy.FirstAvailable(originalInfo?.ReleaseDate, x360Info?.ReleaseDate)),
                    liveRating,
                    LiveRaters: null);

                items.Add(new ContentDbBatchItem(titleIds[i], metadata));

                if (originalInfo is not null)
                {
                    originalCount++;
                    sources[titleIds[i]] = x360Info is null ? "Original Xbox" : "Original Xbox + x360db";
                    if (x360Info is not null) x360SupplementCount++;
                }
                else
                {
                    x360Count++;
                    sources[titleIds[i]] = "Xbox 360";
                }
            }

            int originalLookupErrors = originalLookupFailed.Count(failed => failed);
            int x360LookupErrors = x360LookupFailed.Count(failed => failed);
            int lookupErrorGames = MetadataLookupDiagnostics.CountGamesWithErrors(originalLookupFailed, x360LookupFailed);
            int unresolvedErrorGames = MetadataLookupDiagnostics.CountUnresolvedGamesWithErrors(
                metadataFound, originalLookupFailed, x360LookupFailed);
            int notFound = MetadataLookupDiagnostics.CountNotFoundGames(
                metadataFound, originalLookupFailed, x360LookupFailed);
            if (items.Count == 0)
            {
                _metadataStatusLabel.Text = lookupErrorGames > 0
                    ? $"No metadata was returned for {titleIds.Count} games. {unresolvedErrorGames} game(s) had lookup errors, so absence from the databases could not be confirmed."
                    : $"Neither metadata source found these {titleIds.Count} games. If you're online, try again later.";
                return;
            }

            // Let users choose which metadata fields the batch operation is allowed to update.
            // All fields default to selected to preserve the previous one-click workflow.
            using var fieldDialog = new Form
            {
                Text = "Choose metadata fields",
                Width = 390,
                Height = 390,
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
            };
            var fieldLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(12),
            };
            fieldLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            fieldLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            fieldLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            fieldLayout.Controls.Add(new Label
            {
                Text = "Choose fields to update. Unchecked fields stay unchanged.",
                AutoSize = true,
                MaximumSize = new Size(340, 0),
                Margin = new Padding(0, 0, 0, 10),
            }, 0, 0);
            var fieldChecks = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
            };
            CheckBox AddField(string caption)
            {
                var check = new CheckBox { Text = caption, Checked = true, AutoSize = true, Margin = new Padding(3, 5, 3, 5) };
                fieldChecks.Controls.Add(check);
                return check;
            }
            var titleNameCheck = AddField("Title name");
            var descriptionCheck = AddField("Description");
            var publisherCheck = AddField("Publisher");
            var developerCheck = AddField("Developer");
            var releaseDateCheck = AddField("Release date");
            var liveRatingCheck = AddField("Live rating");
            var liveRatersCheck = AddField("Live raters");
            fieldLayout.Controls.Add(fieldChecks, 0, 1);
            var fieldButtons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0, 10, 0, 0),
            };
            var fieldCancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90 };
            var fieldContinue = new Button { Text = "Continue", DialogResult = DialogResult.OK, Width = 90 };
            fieldButtons.Controls.Add(fieldCancel);
            fieldButtons.Controls.Add(fieldContinue);
            fieldLayout.Controls.Add(fieldButtons, 0, 2);
            fieldDialog.Controls.Add(fieldLayout);
            fieldDialog.CancelButton = fieldCancel;
            fieldDialog.AcceptButton = fieldContinue;
            if (_darkMode)
            {
                fieldDialog.BackColor = Color.FromArgb(16, 16, 18);
                ApplyThemeToControls(fieldDialog.Controls, Color.FromArgb(16, 16, 18), Color.Gainsboro,
                    Color.FromArgb(26, 26, 30), Color.FromArgb(10, 10, 11), Color.FromArgb(55, 55, 92), Color.White, true);
            }
            if (fieldDialog.ShowDialog(this) != DialogResult.OK)
            {
                _metadataStatusLabel.Text = "Cancelled. No changes made.";
                return;
            }
            if (!titleNameCheck.Checked && !descriptionCheck.Checked && !publisherCheck.Checked &&
                !developerCheck.Checked && !releaseDateCheck.Checked && !liveRatingCheck.Checked && !liveRatersCheck.Checked)
            {
                MessageBox.Show(this, "Select at least one metadata field to continue.", "No fields selected",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                _metadataStatusLabel.Text = "Cancelled. No changes made.";
                return;
            }

            items = items.Select(item => item with
            {
                Metadata = new ContentDbMetadata(
                    titleNameCheck.Checked ? item.Metadata.TitleName : null,
                    descriptionCheck.Checked ? item.Metadata.Description : null,
                    publisherCheck.Checked ? item.Metadata.Publisher : null,
                    developerCheck.Checked ? item.Metadata.Developer : null,
                    releaseDateCheck.Checked ? item.Metadata.ReleaseDate : null,
                    liveRatingCheck.Checked ? item.Metadata.LiveRating : null,
                    liveRatersCheck.Checked ? item.Metadata.LiveRaters : null)
            }).ToList();

            _metadataStatusLabel.Text = "Comparing selected metadata fields with content.db...";
            List<ContentDbBatchChange> changes = await Task.Run(() => ContentDbUpdater.PreviewBatch(dbPath, items));

            if (changes.Count == 0)
            {
                _metadataStatusLabel.Text = $"No changes to make. Original Xbox: {originalCount}, Xbox 360: {x360Count}.";
                return;
            }

            int fieldCount = changes.Sum(c => c.Changes.Count);
            var report = new System.Text.StringBuilder();
            report.AppendLine($"Original Xbox database matched {originalCount} game(s).");
            report.AppendLine($"x360db matched {x360Count} additional Xbox 360 game(s) and supplemented {x360SupplementCount} Original Xbox match(es).");
            report.AppendLine($"x360db supplied an average LiveRating for {ratedCount} game(s).");
            report.AppendLine("LiveRaters is left unchanged because the current x360db data provides no rating-count field.");
            report.AppendLine($"{notFound} of {titleIds.Count} game(s) were not found by either source and will be left alone.");
            if (originalLookupErrors > 0)
                report.AppendLine($"Original Xbox lookup errors: {originalLookupErrors}.");
            if (x360LookupErrors > 0)
                report.AppendLine($"x360db lookup errors: {x360LookupErrors}. These may be temporary network or provider errors, not missing games.");
            if (lookupErrorGames > 0)
                report.AppendLine($"{lookupErrorGames} unique game(s) had at least one provider lookup error. {unresolvedErrorGames} had no metadata from either source.");
            report.AppendLine($"{changes.Count} game(s) would change, {fieldCount} field(s) in total.");
            report.AppendLine("A backup copy of content.db is saved next to it before anything is written.");
            report.AppendLine();
            foreach (var game in changes.OrderBy(c => c.CurrentTitleName ?? c.HexTitleId, StringComparer.OrdinalIgnoreCase))
            {
                report.AppendLine($"{game.CurrentTitleName ?? "(no name)"} ({game.HexTitleId}) [{sources.GetValueOrDefault(game.HexTitleId, "Unknown source")}]");
                foreach (var change in game.Changes)
                    report.AppendLine($"  {FormatChangeLabel(change)}: {TruncateForPreview(change.OldValue, 60)}  ->  {TruncateForPreview(change.NewValue, 60)}");
                report.AppendLine();
            }

            if (!ConfirmReportDialog("Apply metadata to all games", report.ToString(), $"Apply to {changes.Count} game(s)"))
            {
                _metadataStatusLabel.Text = "Cancelled. No changes made.";
                return;
            }

            _metadataStatusLabel.Text = "Saving a backup of content.db...";
            string backupPath = await Task.Run(() => ContentDbUpdater.BackupDatabase(dbPath));

            _metadataStatusLabel.Text = "Writing changes...";
            int rows = await Task.Run(() => ContentDbUpdater.ApplyPreviewBatch(dbPath, changes, createBackup: false));

            _metadataStatusLabel.Text = $"Updated {changes.Count} game(s) ({rows} row(s)) in content.db.";
            MessageBox.Show(this,
                $"Updated {changes.Count} game(s) in content.db.\n\nA backup of the old database was saved as:\n{Path.GetFileName(backupPath)}\n(in the same folder as content.db). Delete it whenever you're happy with the result.",
                "Metadata applied", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            _metadataStatusLabel.Text = $"Batch metadata update failed: {ex.Message}";
        }
        finally
        {
            _batchMetadataButton.Enabled = true;
        }
    }

    /// <summary>Scrollable read-only report with an Apply/Cancel pair underneath. Returns true
    /// only if the user clicks Apply. Cancel is the default, so Enter/Esc never apply.</summary>
    private bool ConfirmReportDialog(string title, string text, string confirmText)
    {
        using var dialog = new Form
        {
            Text = title,
            Width = 700,
            Height = 560,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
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
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 46,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8, 7, 8, 7),
        };
        var cancelButton = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90, Height = 30 };
        var applyButton = new Button { Text = confirmText, DialogResult = DialogResult.Yes, AutoSize = true, MinimumSize = new Size(90, 30) };
        buttons.Controls.Add(cancelButton); // right-to-left: the first one added sits at the far right
        buttons.Controls.Add(applyButton);

        dialog.Controls.Add(textBox);
        dialog.Controls.Add(buttons);
        dialog.CancelButton = cancelButton;
        dialog.AcceptButton = cancelButton;
        dialog.ActiveControl = cancelButton;

        if (_darkMode)
        {
            Color back = Color.FromArgb(16, 16, 18);
            dialog.BackColor = back;
            ApplyThemeToControls(dialog.Controls, back, Color.Gainsboro, Color.FromArgb(26, 26, 30),
                Color.FromArgb(10, 10, 11), Color.FromArgb(55, 55, 92), Color.White, true);
        }

        return dialog.ShowDialog(this) == DialogResult.Yes;
    }

    /// <summary>content.db stores ReleaseDate as YYYY-MM-DD; x360db's format isn't independently
    /// verified, so this parses generously but only returns a value in the exact format
    /// content.db expects - anything that doesn't parse cleanly is dropped rather than risking
    /// a malformed date written into a real library database.</summary>
    /// <summary>
    /// Uses MobCat's Original Xbox Title ID database to resolve the exact game name, then
    /// enriches it from the XBMC4Gamers worldwide synopsis workbook. The existing content.db
    /// preview/backup-safe writer is reused, and only non-empty fields are proposed.
    /// </summary>
    private async Task ApplyOriginalXboxMetadataToContentDbAsync()
    {
        string titleId = _titleIdBox.Text.Trim();
        if (titleId.Length != 8 || !titleId.All(Uri.IsHexDigit))
        {
            MessageBox.Show(this, "Enter an 8-character hexadecimal Original Xbox Title ID first.",
                "Missing Title ID", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string? dbPath = LocateContentDb();
        if (dbPath is null) return;

        _x360DbStatusLabel.Text = "Fetching Original Xbox metadata...";
        OriginalXboxGameInfo? info;
        try
        {
            info = await _originalXbox.GetGameInfoAsync(titleId);
        }
        catch (Exception ex)
        {
            _x360DbStatusLabel.Text = $"Original Xbox metadata lookup failed: {ex.Message}";
            return;
        }

        if (info is null)
        {
            _x360DbStatusLabel.Text = $"MobCat's Original Xbox database has no entry for Title ID {titleId}.";
            return;
        }

        string? normalizedDate = NormalizeReleaseDate(info.ReleaseDate);
        List<ContentDbFieldChange> changes;
        try
        {
            changes = ContentDbUpdater.PreviewChanges(dbPath, titleId,
                info.TitleName, info.Description, info.Publisher, info.Developer, normalizedDate);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Failed to read content.db: {ex.Message}", "Error",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (changes.Count == 0)
        {
            _x360DbStatusLabel.Text = $"No changes for {info.TitleName ?? titleId}. The game may already be populated, " +
                "or the synopsis workbook may not have a matching entry.";
            return;
        }

        var preview = new System.Text.StringBuilder();
        preview.AppendLine($"Original Xbox metadata for {info.TitleName ?? titleId}");
        preview.AppendLine($"Title ID: {titleId}");
        preview.AppendLine();
        foreach (var change in changes)
        {
            preview.AppendLine($"{FormatChangeLabel(change)}:");
            preview.AppendLine($"  From: {TruncateForPreview(change.OldValue)}");
            preview.AppendLine($"  To:   {TruncateForPreview(change.NewValue)}");
            preview.AppendLine();
        }
        preview.AppendLine("Apply these changes to content.db?");

        if (MessageBox.Show(this, preview.ToString(), "Confirm Original Xbox metadata update",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            _x360DbStatusLabel.Text = "Original Xbox metadata update cancelled.";
            return;
        }

        try
        {
            // Use SQLite's backup API so the copy remains consistent if the database is
            // using a journal/WAL file, and so repeated backups never overwrite each other.
            string backupPath = ContentDbUpdater.BackupDatabase(dbPath);

            int updated = ContentDbUpdater.ApplyPreviewChanges(dbPath, changes, createBackup: false);
            _x360DbStatusLabel.Text = $"Updated {updated} content.db row(s). Backup: {Path.GetFileName(backupPath)}";
        }
        catch (Exception ex)
        {
            _x360DbStatusLabel.Text = $"Failed to update content.db: {ex.Message}";
        }
    }

    private static double? ParseLiveRating(string? raw)
    {
        if (!double.TryParse(raw, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double rating) ||
            !double.IsFinite(rating) || rating < 0 || rating > 5)
            return null;
        return rating;    }

    private static string? NormalizeReleaseDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        // Excel stores dates as OLE Automation serial numbers in worksheet XML.
        if (double.TryParse(raw, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double serial) &&
            serial >= 1 && serial <= 100000)
        {
            try { return DateTime.FromOADate(serial).ToString("yyyy-MM-dd"); }
            catch (ArgumentException) { return null; }
        }

        return DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var date)
            ? date.ToString("yyyy-MM-dd")
            : null;
    }

    private static string FormatChangeLabel(ContentDbFieldChange change)
    {
        if (change.Table is null) return change.Field;
        string rowSuffix = change.RowId is long rowId ? $", rowid {rowId}" : "";
        return $"{change.Field} ({change.Table}{rowSuffix})";
    }

    private static string TruncateForPreview(string? s, int max = 150)
    {
        if (string.IsNullOrEmpty(s)) return "(empty)";
        s = s.Replace("\r\n", " ").Replace("\n", " ");
        return s.Length > max ? s[..max] + "..." : s;
    }
}
