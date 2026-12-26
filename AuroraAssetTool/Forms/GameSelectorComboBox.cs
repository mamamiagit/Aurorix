using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AuroraAssetTool.Forms;

internal interface IGameSelectorEntry
{
    string TitleId { get; }
    string DisplayName { get; }
}

/// <summary>
/// Owner-drawn native WinForms game selector. Artwork is supplied from local Aurora GameData
/// assets and owned by this control until replaced or disposed.
/// </summary>
internal sealed class GameSelectorComboBox : ComboBox
{
    private readonly Dictionary<string, Bitmap> _images = new(StringComparer.OrdinalIgnoreCase);

    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool DarkMode { get; set; }

    public GameSelectorComboBox()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        DropDownStyle = ComboBoxStyle.DropDownList;
        ItemHeight = 34;
        DropDownHeight = 420;
        IntegralHeight = false;
        DrawItem += DrawGameItem;
    }

    public void SetGameImage(string titleId, Bitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (_images.Remove(titleId, out Bitmap? previous))
            previous.Dispose();

        _images[titleId] = image;
        Invalidate();
    }

    public void ClearGameImages()
    {
        foreach (Bitmap image in _images.Values)
            image.Dispose();
        _images.Clear();
        Invalidate();
    }

    private void DrawGameItem(object? sender, DrawItemEventArgs e)
    {
        bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        Color background = selected
            ? (DarkMode ? Color.FromArgb(34, 79, 116) : SystemColors.Highlight)
            : (DarkMode ? Color.FromArgb(26, 26, 30) : SystemColors.Window);
        Color foreground = selected
            ? Color.White
            : (DarkMode ? Color.Gainsboro : SystemColors.WindowText);
        using (var brush = new SolidBrush(background))
            e.Graphics.FillRectangle(brush, e.Bounds);

        if (e.Index < 0 || e.Index >= Items.Count)
        {
            DrawFocus(e, foreground, background);
            return;
        }

        object item = Items[e.Index]!;
        string title = item is IGameSelectorEntry entry ? entry.DisplayName : item.ToString() ?? "";
        string titleId = item is IGameSelectorEntry game ? game.TitleId : "";
        var imageBounds = new Rectangle(e.Bounds.Left + 4, e.Bounds.Top + (e.Bounds.Height - 32) / 2, 32, 32);

        if (_images.TryGetValue(titleId, out Bitmap? image))
        {
            // Keep the decoded image at its cached pixel size. Center it in the 32px slot
            // instead of stretching a 28px bitmap to fill the whole bounds.
            var imageLocation = new Point(
                imageBounds.Left + (imageBounds.Width - image.Width) / 2,
                imageBounds.Top + (imageBounds.Height - image.Height) / 2);
            e.Graphics.DrawImageUnscaled(image, imageLocation);
        }
        else
        {
            DrawFallbackIcon(e.Graphics, imageBounds);
        }

        var textBounds = new Rectangle(imageBounds.Right + 8, e.Bounds.Top, Math.Max(0, e.Bounds.Width - 48), e.Bounds.Height);
        TextRenderer.DrawText(
            e.Graphics,
            title,
            Font,
            textBounds,
            foreground,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        DrawFocus(e, foreground, background);
    }

    private void DrawFocus(DrawItemEventArgs e, Color foreground, Color background)
    {
        if ((e.State & DrawItemState.Focus) != DrawItemState.Focus)
            return;

        if (!DarkMode)
        {
            ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds, foreground, background);
            return;
        }

        Rectangle bounds = e.Bounds;
        bounds.Width = Math.Max(0, bounds.Width - 2);
        bounds.Height = Math.Max(0, bounds.Height - 2);
        using var pen = new Pen(Color.FromArgb(105, 165, 225)) { DashStyle = DashStyle.Dot };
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
            ClearGameImages();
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
