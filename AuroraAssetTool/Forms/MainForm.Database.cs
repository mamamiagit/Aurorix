using System.Data;
using System.Windows.Forms;
using AuroraAssetTool.AssetFormat;

namespace AuroraAssetTool.Forms;

public sealed partial class MainForm
{
    // Database (content.db) editor tab
    private readonly ThemedComboBox _dbTableSelector = new();
    private readonly DataGridView _dbGrid = new();
    private readonly Label _dbStatusLabel = new();
    private SqliteTableEditor? _dbEditor;
    private DataTable? _dbCurrentTable;

    private bool _suppressDatabaseTableChanged;

    // ---------------- Database (content.db) editor tab ----------------

    private TabPage BuildDatabaseTab()
    {
        var page = new TabPage("Database");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var topRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };

                var loadButton = new Button { Name = "LoadContentDatabase", Text = "Load content.db", AutoSize = true };
        SetCompactButtonIcon(loadButton, AurorixIcon.Database);
        loadButton.Click += (_, _) => LoadContentDatabase();
        topRow.Controls.Add(loadButton);

        topRow.Controls.Add(new Label { Text = "  Table:", AutoSize = true, Margin = new Padding(8, 6, 4, 0) });
        _dbTableSelector.DropDownStyle = ComboBoxStyle.DropDownList;
        _dbTableSelector.Width = 220;
        _dbTableSelector.SelectedIndexChanged += (_, _) => { if (!_suppressDatabaseTableChanged) LoadSelectedTable(); };
        topRow.Controls.Add(_dbTableSelector);

        layout.Controls.Add(topRow, 0, 0);

        var noteLabel = new Label
        {
            AutoSize = true,
            Text = "Edit cells, then select Save Changes.",
            Margin = new Padding(0, 0, 0, 4),
        };
        layout.Controls.Add(noteLabel, 0, 1);

        _dbGrid.Name = "DatabaseGrid";
        _dbGrid.Dock = DockStyle.Fill;
        _dbGrid.AllowUserToAddRows = false;
        _dbGrid.AllowUserToDeleteRows = false;
        _dbGrid.RowHeadersVisible = false;
        // AutoSizeColumnsMode other than None locks columns to auto-fit continuously, which
        // disables manual resizing entirely - None + a one-time AutoResizeColumns() call after
        // loading data (see LoadSelectedTable) gives a sensible starting width per column while
        // still letting you drag column edges afterward, same as a real SQLite browser.
        _dbGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        _dbGrid.AllowUserToResizeColumns = true;
        // Lets you drag a column header (e.g. Title/Name) to the front so it's easier to tell
        // which row is which game while editing other columns further along.
        _dbGrid.AllowUserToOrderColumns = true;

        // Cell-range selection (click + drag, or click then Shift+click/Shift+arrows to extend)
        // plus copy/paste, similar to a real SQLite browser or spreadsheet.
        _dbGrid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _dbGrid.MultiSelect = true;
        _dbGrid.ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText;

        var dbContextMenu = new ContextMenuStrip();
        dbContextMenu.Items.Add(new ToolStripMenuItem("Copy", null, (_, _) => CopyDbSelectionToClipboard()) { ShortcutKeyDisplayString = "Ctrl+C" });
        dbContextMenu.Items.Add(new ToolStripMenuItem("Paste", null, (_, _) => PasteClipboardIntoDbGrid()) { ShortcutKeyDisplayString = "Ctrl+V" });
        _dbGrid.ContextMenuStrip = dbContextMenu;

        // Right-clicking a cell that isn't already part of the current selection selects just
        // that cell first, same as most spreadsheet/database tools - otherwise the context menu
        // would act on whatever was selected before, which is confusing.
        _dbGrid.CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var cell = _dbGrid.Rows[e.RowIndex].Cells[e.ColumnIndex];
            if (!cell.Selected)
            {
                _dbGrid.ClearSelection();
                cell.Selected = true;
                _dbGrid.CurrentCell = cell;
            }
        };

        _dbGrid.KeyDown += (_, e) =>
        {
            if (!e.Control) return;
            if (e.KeyCode == Keys.C) CopyDbSelectionToClipboard();
            else if (e.KeyCode == Keys.V) PasteClipboardIntoDbGrid();
        };

        layout.Controls.Add(_dbGrid, 0, 2);

        var bottomRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
                var saveButton = new Button
        {
            Name = "SaveDatabaseChanges",
            Text = "Save Changes",
            AutoSize = true,
            AccessibleName = "Save pending content.db edits",
            MinimumSize = new Size(132, 30),
        };
        SetCompactButtonIcon(saveButton, AurorixIcon.Backup);
        _tooltips.SetToolTip(saveButton, "Write the pending database edits to content.db. A backup is created before changes are saved.");
        saveButton.Click += (_, _) => SaveDatabaseChanges();
        bottomRow.Controls.Add(saveButton);

        _dbStatusLabel.AutoSize = true;
        _dbStatusLabel.Margin = new Padding(12, 8, 0, 0);
        _dbStatusLabel.Text = "Not loaded.";
        bottomRow.Controls.Add(_dbStatusLabel);

        layout.Controls.Add(bottomRow, 0, 3);

        page.Controls.Add(layout);
        return page;
    }

    /// <summary>Finds content.db relative to the GameData folder (Databases is always a sibling
    /// of GameData under the Aurora root), or prompts to browse for it if that fails.</summary>
    private string? LocateContentDb()
    {
        string gameData = _gameDataPathBox.Text.Trim();
        if (string.IsNullOrEmpty(gameData))
        {
            MessageBox.Show(this, "Set a GameData folder first (content.db is found relative to it).",
                "Can't locate database", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }

        try
        {
            FileAttributes gameDataAttributes = File.GetAttributes(gameData);
            if ((gameDataAttributes & FileAttributes.Directory) == 0)
            {
                MessageBox.Show(this, "The selected GameData path is a file, not a folder.",
                    "Can't locate database", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "access the GameData folder", gameData),
                "Can't locate database", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }

        // GameData is at {AuroraRoot}\\Data\\GameData, so Databases is a sibling of GameData.
        string? dataDir = Path.GetDirectoryName(gameData.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string? dbPath = dataDir is null ? null : Path.Combine(dataDir, "Databases", "content.db");

        bool databaseExists = false;
        if (dbPath is not null)
        {
            try
            {
                FileAttributes databaseAttributes = File.GetAttributes(dbPath);
                if ((databaseAttributes & FileAttributes.Directory) != 0)
                {
                    MessageBox.Show(this, FileOperationError.Format(
                            new InvalidDataException("The expected content.db path points to a folder, not a database file."),
                            "access content.db", dbPath),
                        "Can't locate database", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return null;
                }
                databaseExists = true;
            }
            catch (FileNotFoundException)
            {
                // The database is not in Aurora's usual location. Offer the file picker below.
            }
            catch (DirectoryNotFoundException)
            {
                // The Databases folder may not exist. Confirm GameData is still reachable before prompting.
                try
                {
                    _ = File.GetAttributes(gameData);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, FileOperationError.Format(ex, "access the GameData folder", gameData),
                        "Can't locate database", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return null;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, FileOperationError.Format(ex, "access content.db", dbPath),
                    "Can't locate database", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return null;
            }
        }

        if (!databaseExists)
        {
            using var dialog = new OpenFileDialog { Filter = "SQLite database (*.db)|*.db|All files (*.*)|*.*", Title = "Locate content.db" };
            if (dialog.ShowDialog() != DialogResult.OK) return null;
            dbPath = dialog.FileName;
        }
        return dbPath;
    }

    private bool ConfirmDatabaseTableTransition()
    {
        var currentTable = _dbCurrentTable;
        var editor = _dbEditor;
        if (currentTable is null || editor is null) return true;

        if (!_dbGrid.EndEdit()) return false;
        _dbGrid.BindingContext?[currentTable]?.EndCurrentEdit();
        if (currentTable.GetChanges() is null) return true;

        var choice = MessageBox.Show(this,
            $"Save changes to '{currentTable.TableName}' before leaving it? Choose No to discard the edits, or Cancel to stay.",
            "Unsaved database edits", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);

        if (choice == DialogResult.Cancel) return false;
        if (choice == DialogResult.No)
        {
            currentTable.RejectChanges();
            _dbGrid.Refresh();
            return true;
        }

        try
        {
            int saved = editor.SaveChanges(currentTable);
            currentTable.AcceptChanges();
            _dbStatusLabel.Text = $"Saved {saved} changed row(s) before leaving '{currentTable.TableName}'.";
            return true;
        }
        catch (Exception ex)
        {
            _dbStatusLabel.Text = $"Could not save the current table. Your edits were kept. {ex.Message}";
            MessageBox.Show(this, ex.Message, "Database save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void LoadContentDatabase()
    {
        // Resolve and validate the replacement database before prompting about the current
        // table. A bad file or cancelled prompt must leave the current editor untouched.
        string? dbPath = LocateContentDb();
        if (dbPath is null) return;

        SqliteTableEditor? newEditor = null;
        try
        {
            newEditor = new SqliteTableEditor(dbPath);
            var tableNames = newEditor.GetTableNames();

            if (!ConfirmDatabaseTableTransition())
            {
                newEditor.Dispose();
                return;
            }

            var previousEditor = _dbEditor;
            _dbEditor = newEditor;
            newEditor = null;
            _dbCurrentTable = null;
            _dbGrid.DataSource = null;

            _suppressDatabaseTableChanged = true;
            try
            {
                _dbTableSelector.Items.Clear();
                foreach (var name in tableNames)
                    _dbTableSelector.Items.Add(name);
                _dbTableSelector.SelectedIndex = _dbTableSelector.Items.Count > 0 ? 0 : -1;
            }
            finally
            {
                _suppressDatabaseTableChanged = false;
            }

            previousEditor?.Dispose();
            _dbStatusLabel.Text = "Loaded.";
            if (_dbTableSelector.SelectedIndex >= 0)
                LoadSelectedTable();
        }
        catch (Exception ex)
        {
            newEditor?.Dispose();
            MessageBox.Show(this, FileOperationError.Format(ex, "open the database", dbPath), "Database open failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void LoadSelectedTable()
    {
        if (_dbEditor is null || _dbTableSelector.SelectedItem is not string tableName) return;
        string? previousTableName = _dbCurrentTable?.TableName;
        if (_dbCurrentTable is not null && !ConfirmDatabaseTableTransition())
        {
            _suppressDatabaseTableChanged = true;
            try { _dbTableSelector.SelectedItem = _dbCurrentTable.TableName; }
            finally { _suppressDatabaseTableChanged = false; }
            return;
        }

        try
        {
            _dbCurrentTable = _dbEditor.LoadTable(tableName);
            _dbGrid.DataSource = _dbCurrentTable;
            if (_dbGrid.Columns["rowid"] is { } rowIdColumn)
            {
                rowIdColumn.Visible = false;
                rowIdColumn.ReadOnly = true; // belt-and-braces - paste also skips hidden columns
            }
            // One-time fit-to-content so columns start at a sensible width, without locking
            // them there - AutoSizeColumnsMode stays None so you can still drag-resize after.
            _dbGrid.AutoResizeColumns(DataGridViewAutoSizeColumnsMode.DisplayedCells);
            _dbStatusLabel.Text = $"Loaded {_dbCurrentTable.Rows.Count} row(s) from '{tableName}'.";
        }
        catch (Exception ex)
        {
            if (previousTableName is not null)
            {
                _suppressDatabaseTableChanged = true;
                try { _dbTableSelector.SelectedItem = previousTableName; }
                finally { _suppressDatabaseTableChanged = false; }
            }
            MessageBox.Show(this, FileOperationError.Format(ex, "load the database table"), "Table load failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>Copies the current cell selection to the clipboard as tab-separated text -
    /// pastes cleanly into Excel/Notepad, and is what PasteClipboardIntoDbGrid expects back.</summary>
    private void CopyDbSelectionToClipboard()
    {
        if (_dbGrid.GetCellCount(DataGridViewElementStates.Selected) == 0) return;
        var data = _dbGrid.GetClipboardContent();
        if (data != null) Clipboard.SetDataObject(data);
    }

    /// <summary>
    /// Pastes tab-separated clipboard text into the grid starting at the current cell, one row
    /// of clipboard text per grid row and one tab-separated value per column - matches how
    /// pasting a copied range from Excel or another instance of this grid behaves. Hidden
    /// (rowid) and read-only columns are skipped; anything that runs past the last real row or
    /// column is silently dropped rather than erroring.
    /// </summary>
    private void PasteClipboardIntoDbGrid()
    {
        if (_dbGrid.CurrentCell is null || !Clipboard.ContainsText()) return;

        string[] rows = Clipboard.GetText().Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        int startRow = _dbGrid.CurrentCell.RowIndex;
        int startCol = _dbGrid.CurrentCell.ColumnIndex;

        for (int r = 0; r < rows.Length; r++)
        {
            int targetRow = startRow + r;
            if (targetRow >= _dbGrid.Rows.Count) break;

            string[] cells = rows[r].Split('\t');
            for (int c = 0; c < cells.Length; c++)
            {
                int targetCol = startCol + c;
                if (targetCol >= _dbGrid.Columns.Count) break;

                var column = _dbGrid.Columns[targetCol];
                if (!column.Visible || column.ReadOnly) continue;

                _dbGrid.Rows[targetRow].Cells[targetCol].Value = cells[c];
            }
        }
    }

    private void SaveDatabaseChanges()
    {
        var editor = _dbEditor;
        var currentTable = _dbCurrentTable;
        if (editor is null || currentTable is null)
        {
            MessageBox.Show(this, "Load a table first.", "Nothing to save", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (!_dbGrid.EndEdit()) return;
        _dbGrid.BindingContext?[currentTable]?.EndCurrentEdit();

        try
        {
            int updated = editor.SaveChanges(currentTable);
            currentTable.AcceptChanges();
            _dbStatusLabel.Text = updated == 0 ? "No changes to save." : $"Saved {updated} changed row(s). Backup: {Path.GetFileName(editor.LastBackupPath ?? "content.db backup")}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, FileOperationError.Format(ex, "save database changes"), "Database save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

}
