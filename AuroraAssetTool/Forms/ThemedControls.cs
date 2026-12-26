using System.Drawing;
using System.Windows.Forms;

namespace AuroraAssetTool.Forms;

/// <summary>Image preview surface with a theme-aware frame instead of the OS white 3D border.</summary>
internal sealed class ThemedPreviewBox : PictureBox
{
    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool DarkMode { get; set; }
    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool IsSelected { get; set; }

    public ThemedPreviewBox()
    {
        BorderStyle = BorderStyle.None;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Color border = IsSelected
            ? (DarkMode ? Color.FromArgb(105, 165, 225) : Color.FromArgb(42, 105, 170))
            : (DarkMode ? Color.FromArgb(58, 58, 64) : SystemColors.ControlDark);
        using var pen = new Pen(border, IsSelected ? 2f : 1f);
        Rectangle bounds = ClientRectangle;
        bounds.Width = Math.Max(0, bounds.Width - 1);
        bounds.Height = Math.Max(0, bounds.Height - 1);
        e.Graphics.DrawRectangle(pen, bounds);
    }
}

/// <summary>Bordered workspace panel whose frame follows the active application theme.</summary>
internal sealed class ThemedBorderPanel : Panel
{
    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool DarkMode { get; set; }

    public ThemedBorderPanel()
    {
        BorderStyle = BorderStyle.None;
        Padding = new Padding(1);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(DarkMode ? Color.FromArgb(58, 58, 64) : SystemColors.ControlDark);
        Rectangle bounds = ClientRectangle;
        bounds.Width = Math.Max(0, bounds.Width - 1);
        bounds.Height = Math.Max(0, bounds.Height - 1);
        e.Graphics.DrawRectangle(pen, bounds);
    }
}

/// <summary>GroupBox with a subdued theme-aware outline rather than the bright native frame.</summary>
internal sealed class ThemedGroupBox : GroupBox
{
    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool DarkMode { get; set; }

    public ThemedGroupBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int textHeight = Font.Height;
        Size textSize = TextRenderer.MeasureText(Text, Font);
        int lineY = Math.Max(7, textHeight / 2);
        Color border = DarkMode ? Color.FromArgb(58, 58, 64) : SystemColors.ControlDark;
        using var pen = new Pen(border);
        e.Graphics.DrawLine(pen, 0, lineY, 7, lineY);
        e.Graphics.DrawLine(pen, 9 + textSize.Width, lineY, Width - 1, lineY);
        e.Graphics.DrawLine(pen, 0, lineY, 0, Height - 1);
        e.Graphics.DrawLine(pen, 0, Height - 1, Width - 1, Height - 1);
        e.Graphics.DrawLine(pen, Width - 1, lineY, Width - 1, Height - 1);

        TextRenderer.DrawText(e.Graphics, Text, Font,
            new Rectangle(9, 0, textSize.Width, textHeight), ForeColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}
