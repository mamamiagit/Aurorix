using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Aurorix.Forms;

internal interface IGameSelectorEntry
{
    string TitleId { get; }
    string DisplayName { get; }
}

internal sealed record GameSelectorGroupHeader(string DisplayName)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// Owner-drawn native WinForms game selector. Artwork is supplied from local Aurora GameData
/// assets and owned by this control until replaced or disposed.
/// </summary>
internal sealed class GameSelectorComboBox : ThemedComboBox
{
    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;
    private const int GameItemHeight = 28;
    private const int GroupHeaderHeight = 26;
    private readonly Dictionary<string, Bitmap> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly DropdownListWindow _dropdownListWindow;
    private int _lastSelectableIndex = -1;
    private bool _normalizingSelection;

    public GameSelectorComboBox()
    {
        DrawMode = DrawMode.OwnerDrawVariable;
        DropDownStyle = ComboBoxStyle.DropDownList;
        // Keep the collapsed field aligned with the adjacent 22 px inputs. OwnerDrawVariable
        // measures each dropdown row independently below, so richer entries do not inflate it.
        ItemHeight = 22;
        DropDownHeight = 460;
        DropDownWidth = 640;
        IntegralHeight = false;
        _dropdownListWindow = new DropdownListWindow(this);
        DrawItem += DrawGameItem;
        DropDownClosed += (_, _) => _dropdownListWindow.Release();
        MeasureItem += (_, e) =>
        {
            if (e.Index < 0 || e.Index >= Items.Count)
                return;

            e.ItemHeight = Items[e.Index] is GameSelectorGroupHeader
                ? GroupHeaderHeight
                : GameItemHeight;
        };
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        if (!_normalizingSelection && SelectedIndex >= 0 &&
            Items[SelectedIndex] is GameSelectorGroupHeader)
        {
            int direction = _lastSelectableIndex < 0 || SelectedIndex >= _lastSelectableIndex ? 1 : -1;
            int next = FindSelectableIndex(SelectedIndex, direction);
            if (next < 0)
                next = FindSelectableIndex(SelectedIndex, -direction);

            if (next >= 0)
            {
                _normalizingSelection = true;
                try
                {
                    SelectedIndex = next;
                }
                finally
                {
                    _normalizingSelection = false;
                }
                return;
            }
        }

        if (SelectedIndex < 0)
            _lastSelectableIndex = -1;
        else if (Items[SelectedIndex] is IGameSelectorEntry)
            _lastSelectableIndex = SelectedIndex;

        base.OnSelectedIndexChanged(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // A dropped native ComboBox handles arrow keys in its popup window and may not
        // raise OnKeyDown on the managed control. ProcessCmdKey runs earlier in the
        // WinForms message pipeline, before the native list can highlight a group header.
        if ((keyData & Keys.Modifiers) == Keys.None)
        {
            Keys keyCode = keyData & Keys.KeyCode;
            if (keyCode == Keys.Down && TrySkipGroupHeader(1) ||
                keyCode == Keys.Up && TrySkipGroupHeader(-1))
                return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Down or Keys.Up && TrySkipGroupHeader(e.KeyCode == Keys.Down ? 1 : -1))
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnDropDown(EventArgs e)
    {
        base.OnDropDown(e);

        // CBN_DROPDOWN can be raised before the native popup is fully shown. Defer
        // GetComboBoxInfo until the current window-message dispatch completes so the
        // list HWND is attached before it receives keyboard input.
        if (IsHandleCreated && !IsDisposed)
        {
            try
            {
                BeginInvoke((Action)AttachDropdownListWindow);
            }
            catch (InvalidOperationException)
            {
                // The control may be disposed while the dropdown is being opened.
            }
        }
    }

    private void AttachDropdownListWindow()
    {
        if (!IsHandleCreated)
            return;

        var info = new ComboBoxInfo { Size = Marshal.SizeOf<ComboBoxInfo>() };
        if (GetComboBoxInfo(Handle, ref info) && info.ListHandle != IntPtr.Zero)
            _dropdownListWindow.Assign(info.ListHandle);
    }

    private bool TrySkipGroupHeader(int direction)
    {
        if (!DroppedDown || SelectedIndex < 0)
            return false;

        int nextIndex = SelectedIndex + direction;
        if (nextIndex < 0 || nextIndex >= Items.Count ||
            Items[nextIndex] is not GameSelectorGroupHeader)
            return false;

        int selectableIndex = FindSelectableIndex(nextIndex, direction);
        if (selectableIndex < 0)
            return false;

        SelectedIndex = selectableIndex;
        return true;
    }

    protected override void OnSelectionChangeCommitted(EventArgs e)
    {
        // Native ComboBox keyboard and mouse selection can commit a group heading after
        // SelectedIndexChanged has already run. Normalize again at commit time so headings
        // can never become the selected item through user interaction.
        if (SelectedIndex >= 0 && Items[SelectedIndex] is GameSelectorGroupHeader)
        {
            int direction = _lastSelectableIndex < 0 || SelectedIndex >= _lastSelectableIndex ? 1 : -1;
            int next = FindSelectableIndex(SelectedIndex, direction);
            if (next < 0)
                next = FindSelectableIndex(SelectedIndex, -direction);

            if (next >= 0)
                SelectedIndex = next;
        }

        base.OnSelectionChangeCommitted(e);
    }

    private int FindSelectableIndex(int startIndex, int direction)
    {
        for (int index = startIndex + direction; index >= 0 && index < Items.Count; index += direction)
        {
            if (Items[index] is IGameSelectorEntry)
                return index;
        }

        return -1;
    }

    public void SetGameImage(string titleId, Bitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (_images.Remove(titleId, out Bitmap? previous) && !ReferenceEquals(previous, image))
            previous.Dispose();

        _images[titleId] = image;
        Invalidate();
        _dropdownListWindow.InvalidateList();
    }

    /// <summary>
    /// Replaces a group of decoded game icons with one repaint instead of queuing a UI
    /// invalidation for every title in a large GameData library.
    /// </summary>
    public void SetGameImages(IEnumerable<KeyValuePair<string, Bitmap>> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        bool changed = false;

        foreach (KeyValuePair<string, Bitmap> entry in images)
        {
            ArgumentNullException.ThrowIfNull(entry.Value);
            if (string.IsNullOrWhiteSpace(entry.Key))
            {
                entry.Value.Dispose();
                continue;
            }

            if (_images.Remove(entry.Key, out Bitmap? previous) &&
                !ReferenceEquals(previous, entry.Value))
            {
                previous.Dispose();
            }

            _images[entry.Key] = entry.Value;
            changed = true;
        }

        if (!changed)
            return;

        Invalidate();
        _dropdownListWindow.InvalidateList();
    }

    public void ClearGameImages()
    {
        foreach (Bitmap image in _images.Values)
            image.Dispose();
        _images.Clear();
        Invalidate();
        _dropdownListWindow.InvalidateList();
    }


    private sealed class DropdownListWindow : NativeWindow
    {
        private readonly GameSelectorComboBox _owner;

        public DropdownListWindow(GameSelectorComboBox owner) => _owner = owner;

        public void Assign(IntPtr handle)
        {
            if (Handle == handle)
                return;

            ReleaseHandle();
            AssignHandle(handle);

            // The popup list is owner-drawn, but Windows still paints its non-client
            // border with the active system accent (blue by default). Disable themed
            // non-client rendering for this popup so it does not reintroduce a blue frame.
            _ = SetWindowTheme(handle, string.Empty, string.Empty);
        }

        public void Release()
        {
            if (Handle != IntPtr.Zero)
                ReleaseHandle();
        }

        public void InvalidateList()
        {
            if (Handle != IntPtr.Zero)
                _ = InvalidateRect(Handle, IntPtr.Zero, erase: false);
        }

        protected override void WndProc(ref Message message)
        {
            // The popup list has its own native window and receives arrow keys directly;
            // neither ProcessCmdKey nor a thread message filter reliably sees these messages.
            if (message.Msg is WmKeyDown or WmSysKeyDown)
            {
                int key = message.WParam.ToInt32();
                if (key == (int)Keys.Down && _owner.TrySkipGroupHeader(1) ||
                    key == (int)Keys.Up && _owner.TrySkipGroupHeader(-1))
                    return;
            }

            base.WndProc(ref message);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ComboBoxInfo
    {
        public int Size;
        public NativeRect ItemRect;
        public NativeRect ButtonRect;
        public int ButtonState;
        public IntPtr ComboHandle;
        public IntPtr EditHandle;
        public IntPtr ListHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetComboBoxInfo(IntPtr comboHandle, ref ComboBoxInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

    private void DrawGameItem(object? sender, DrawItemEventArgs e)
    {
        bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        Color background = selected
            ? AurorixThemeColors.SelectedSurface(DarkMode)
            : (DarkMode ? Color.FromArgb(26, 26, 30) : SystemColors.Window);
        Color foreground = selected
            ? AurorixThemeColors.SelectedSurfaceForeground(DarkMode)
            : AurorixThemeColors.DefaultIcon(DarkMode);
        using (var brush = new SolidBrush(background))
            e.Graphics.FillRectangle(brush, e.Bounds);

        // WinForms can raise DrawItem with Index=-1 for the collapsed selected field.
        // Draw the selected item there so its complete Title ID remains visible.
        int itemIndex = e.Index >= 0 ? e.Index : SelectedIndex;
        if (itemIndex < 0 || itemIndex >= Items.Count)
        {
            DrawFocus(e, foreground, background);
            return;
        }

        object item = Items[itemIndex]!;
        if (item is GameSelectorGroupHeader groupHeader)
        {
            DrawGroupHeader(e, groupHeader);
            return;
        }

        string title = item is IGameSelectorEntry entry ? entry.DisplayName : item.ToString() ?? "";
        string titleId = item is IGameSelectorEntry game ? game.TitleId : "";
        string idSuffix = string.IsNullOrEmpty(titleId) ? string.Empty : $" ({titleId})";
        if (idSuffix.Length > 0 && title.EndsWith(idSuffix, StringComparison.OrdinalIgnoreCase))
            title = title[..^idSuffix.Length];

        const int iconSlot = 20;
        const int idColumnWidth = 82;
        var imageBounds = new Rectangle(e.Bounds.Left + 4,
            e.Bounds.Top + (e.Bounds.Height - iconSlot) / 2, iconSlot, iconSlot);

        if (_images.TryGetValue(titleId, out Bitmap? image))
        {
            float scale = Math.Min((float)(imageBounds.Width - 2) / image.Width,
                (float)(imageBounds.Height - 2) / image.Height);
            int width = Math.Max(1, (int)Math.Round(image.Width * scale));
            int height = Math.Max(1, (int)Math.Round(image.Height * scale));
            var destination = new Rectangle(imageBounds.Left + (imageBounds.Width - width) / 2,
                imageBounds.Top + (imageBounds.Height - height) / 2, width, height);
            var previousInterpolation = e.Graphics.InterpolationMode;
            try
            {
                e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                e.Graphics.DrawImage(image, destination);
            }
            finally
            {
                e.Graphics.InterpolationMode = previousInterpolation;
            }
        }
        else
        {
            DrawFallbackIcon(e.Graphics, imageBounds);
        }

        int textLeft = imageBounds.Right + 8;
        int idLeft = e.Bounds.Right - idColumnWidth - 5;
        var textBounds = new Rectangle(textLeft, e.Bounds.Top,
            Math.Max(0, idLeft - textLeft - 8), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, title, Font, textBounds, foreground,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        if (!string.IsNullOrEmpty(titleId))
        {
            using var idFont = new Font(Font.FontFamily, Math.Max(7.5f, Font.Size - 1f), FontStyle.Bold);
            var idBounds = new Rectangle(idLeft, e.Bounds.Top, idColumnWidth, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, titleId, idFont, idBounds, foreground,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        DrawFocus(e, foreground, background);
    }

    private void DrawGroupHeader(DrawItemEventArgs e, GameSelectorGroupHeader header)
    {
        Color background = DarkMode
            ? Color.FromArgb(34, 34, 39)
            : Color.FromArgb(239, 241, 244);
        Color foreground = DarkMode
            ? Color.FromArgb(190, 194, 201)
            : Color.FromArgb(82, 89, 98);

        using (var brush = new SolidBrush(background))
            e.Graphics.FillRectangle(brush, e.Bounds);

        using var font = new Font(Font, FontStyle.Bold);
        var textBounds = new Rectangle(e.Bounds.Left + 9, e.Bounds.Top,
            Math.Max(0, e.Bounds.Width - 18), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, header.DisplayName, font, textBounds, foreground,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        using var divider = new Pen(DarkMode
            ? Color.FromArgb(54, 54, 60)
            : Color.FromArgb(218, 221, 225));
        e.Graphics.DrawLine(divider, e.Bounds.Left + 8, e.Bounds.Bottom - 1,
            e.Bounds.Right - 8, e.Bounds.Bottom - 1);
    }

    private void DrawFocus(DrawItemEventArgs e, Color foreground, Color background)
    {
        if ((e.State & DrawItemState.Focus) != DrawItemState.Focus)
            return;

        // Use the configured Aurorix accent in both themes instead of the native
        // blue focus rectangle, while retaining a visible keyboard-focus indicator.
        Rectangle bounds = e.Bounds;
        bounds.Width = Math.Max(0, bounds.Width - 2);
        bounds.Height = Math.Max(0, bounds.Height - 2);
        using var pen = new Pen(AurorixThemeColors.AccentColor) { DashStyle = DashStyle.Dot };
        e.Graphics.DrawRectangle(pen, bounds);
    }

    private static void DrawFallbackIcon(Graphics graphics, Rectangle bounds)
    {
        SmoothingMode previousSmoothingMode = graphics.SmoothingMode;
        try
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int inset = Math.Max(2, bounds.Width / 8);
            var body = new Rectangle(bounds.Left + inset, bounds.Top + bounds.Height / 3, bounds.Width - inset * 2, bounds.Height / 2);
            using var outline = new Pen(Color.FromArgb(55, 62, 72), 1.4f);
            using var shell = new SolidBrush(Color.FromArgb(205, 214, 224));
            using var highlight = new Pen(Color.White, 1f);
            using var dark = new SolidBrush(Color.FromArgb(65, 78, 94));
            using var accent = new SolidBrush(Color.FromArgb(190, 55, 48));

            graphics.FillRoundedRectangle(shell, body, 5);
            graphics.DrawRoundedRectangle(outline, body, 5);
            graphics.DrawLine(highlight, body.Left + 3, body.Top + 2, body.Right - 3, body.Top + 2);
            graphics.FillRectangle(dark, body.Left + 4, body.Top + body.Height / 2 - 1, 7, 2);
            graphics.FillRectangle(dark, body.Left + 6, body.Top + body.Height / 2 - 4, 2, 8);
            graphics.FillEllipse(accent, body.Right - 9, body.Top + 5, 4, 4);
            graphics.FillEllipse(dark, body.Right - 15, body.Top + 9, 3, 3);
        }
        finally
        {
            graphics.SmoothingMode = previousSmoothingMode;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _dropdownListWindow.Release();
            ClearGameImages();
        }
        base.Dispose(disposing);
    }
}

internal static class GameSelectorGraphicsExtensions
{
    public static void FillRoundedRectangle(this Graphics graphics, Brush brush, Rectangle bounds, int radius)
    {
        using var path = RoundedRectangle(bounds, radius);
        graphics.FillPath(brush, path);
    }

    public static void DrawRoundedRectangle(this Graphics graphics, Pen pen, Rectangle bounds, int radius)
    {
        using var path = RoundedRectangle(bounds, radius);
        graphics.DrawPath(pen, path);
    }

    private static GraphicsPath RoundedRectangle(Rectangle bounds, int radius)
    {
        int diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
