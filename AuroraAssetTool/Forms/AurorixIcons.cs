using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace AuroraAssetTool.Forms;

public enum AurorixIcon
{
    GameLibrary, Database, Folder, Settings,
    Backup, Restore, Import, Export,
    CoverArt, Screenshot, Preview,
    Metadata, BatchEdit,
    Search, Download, Refresh,
    Warning, Information
}

/// <summary>
/// Original, dependency-free desktop icon artwork for Aurorix. Each size is drawn from the
/// same 32px vector master so small toolbar images stay sharp without enlarging a tiny bitmap.
/// </summary>
public static class AurorixIcons
{
    public static IReadOnlyList<AurorixIcon> All { get; } = Enum.GetValues<AurorixIcon>();

    public static Bitmap CreateBitmap(AurorixIcon icon, int size)
    {
        if (size is not (16 or 24 or 32))
            throw new ArgumentOutOfRangeException(nameof(size), "Aurorix icons are designed for 16, 24, or 32 pixels.");

        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(bitmap);
        g.Clear(Color.Transparent);
        g.SmoothingMode = size == 16 ? SmoothingMode.None : SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.ScaleTransform(size / 32f, size / 32f);
        Draw(g, icon);
        return bitmap;
    }

    public static Bitmap CreateContactSheet()
    {
        const int columns = 3, cellWidth = 220, cellHeight = 78, margin = 12;
        int rows = (All.Count + columns - 1) / columns;
        var sheet = new Bitmap(columns * cellWidth + margin * 2, rows * cellHeight + margin * 2, PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(sheet);
        using var labelFont = new Font("Segoe UI", 8.5f);
        using var detailFont = new Font("Segoe UI", 7f);
        g.Clear(Color.FromArgb(239, 241, 244));
        g.SmoothingMode = SmoothingMode.AntiAlias;

        for (int i = 0; i < All.Count; i++)
        {
            int x = margin + (i % columns) * cellWidth;
            int y = margin + (i / columns) * cellHeight;
            using var panel = new SolidBrush(Color.FromArgb(250, 251, 252));
            using var border = new Pen(Color.FromArgb(190, 197, 205));
            g.FillRectangle(panel, x, y, cellWidth - 6, cellHeight - 6);
            g.DrawRectangle(border, x, y, cellWidth - 6, cellHeight - 6);

            using Bitmap small = CreateBitmap(All[i], 16);
            using Bitmap medium = CreateBitmap(All[i], 24);
            using Bitmap large = CreateBitmap(All[i], 32);
            g.DrawImageUnscaled(small, x + 8, y + 27);
            g.DrawImageUnscaled(medium, x + 30, y + 23);
            g.DrawImageUnscaled(large, x + 60, y + 19);

            TextRenderer.DrawText(g, LabelFor(All[i]), labelFont, new Rectangle(x + 104, y + 9, 106, 44),
                Color.FromArgb(35, 43, 53), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            TextRenderer.DrawText(g, "16 / 24 / 32 px", detailFont, new Rectangle(x + 8, y + 58, 92, 12),
                Color.FromArgb(105, 112, 122), TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        }
        return sheet;
    }

    private static string LabelFor(AurorixIcon icon) => icon switch
    {
        AurorixIcon.GameLibrary => "Game Library",
        AurorixIcon.CoverArt => "Cover Art",
        AurorixIcon.BatchEdit => "Batch Edit",
        _ => icon.ToString()
    };

    private static void Draw(Graphics g, AurorixIcon icon)
    {
        using var outline = new Pen(Color.FromArgb(49, 59, 72), 1.25f);
        using var shadow = new SolidBrush(Color.FromArgb(73, 83, 96));
        using var paper = new SolidBrush(Color.FromArgb(247, 247, 239));
        using var blue = new LinearGradientBrush(new Rectangle(4, 4, 24, 24), Color.FromArgb(112, 177, 225), Color.FromArgb(34, 91, 154), 90f);
        using var green = new LinearGradientBrush(new Rectangle(4, 4, 24, 24), Color.FromArgb(157, 211, 112), Color.FromArgb(55, 132, 48), 90f);
        using var gold = new LinearGradientBrush(new Rectangle(4, 4, 24, 24), Color.FromArgb(255, 226, 125), Color.FromArgb(203, 137, 30), 90f);
        using var red = new SolidBrush(Color.FromArgb(192, 58, 48));
        using var white = new SolidBrush(Color.White);
        using var darkBlue = new SolidBrush(Color.FromArgb(34, 66, 104));
        using var line = new Pen(Color.FromArgb(91, 104, 118), 1f);
        using var whitePen = new Pen(Color.White, 1f);
        using var whiteHeavyPen = new Pen(Color.White, 3f);
        using var greenHeavyPen = new Pen(Color.FromArgb(93, 190, 86), 3f);
        using var greenActionPen = new Pen(Color.FromArgb(49, 142, 73), 3f);
        using var blueActionPen = new Pen(Color.FromArgb(49, 110, 177), 3f);
        using var orangeHeavyPen = new Pen(Color.FromArgb(190, 104, 32), 3f);
        using var darkHeavyPen = new Pen(Color.FromArgb(62, 72, 84), 4f);
        using var downloadPen = new Pen(Color.FromArgb(50, 92, 143), 5f);
        using var refreshPen = new Pen(Color.FromArgb(42, 119, 177), 4f);
        using var warningPen = new Pen(Color.FromArgb(72, 60, 35), 3f);

        switch (icon)
        {
            case AurorixIcon.GameLibrary:
                g.FillRectangle(shadow, 5, 8, 22, 19);
                g.FillRectangle(blue, 4, 6, 20, 18); g.DrawRectangle(outline, 4, 6, 20, 18);
                g.FillRectangle(gold, 7, 3, 7, 4); g.DrawRectangle(outline, 7, 3, 7, 4);
                g.DrawLine(whitePen, 7, 10, 21, 10); g.DrawLine(line, 7, 14, 18, 14); g.DrawLine(line, 7, 18, 16, 18);
                break;
            case AurorixIcon.Database:
                g.FillEllipse(gold, 5, 4, 22, 8); g.FillRectangle(gold, 5, 8, 22, 16);
                g.FillEllipse(gold, 5, 20, 22, 8); g.DrawEllipse(outline, 5, 4, 22, 8);
                g.DrawLine(outline, 5, 8, 5, 24); g.DrawLine(outline, 27, 8, 27, 24);
                g.DrawArc(outline, 5, 12, 22, 8, 0, 180); g.DrawArc(outline, 5, 20, 22, 8, 0, 180);
                break;
            case AurorixIcon.Folder:
                g.FillRectangle(gold, 3, 10, 26, 17); g.FillRectangle(gold, 5, 6, 10, 6);
                g.DrawRectangle(outline, 3, 10, 26, 17); g.DrawLine(whitePen, 5, 12, 25, 12);
                break;
            case AurorixIcon.Settings:
                g.FillEllipse(blue, 6, 6, 20, 20); g.DrawEllipse(outline, 6, 6, 20, 20);
                for (int i = 0; i < 8; i++) { double a = i * Math.PI / 4; float x = 16 + (float)Math.Cos(a) * 12; float y = 16 + (float)Math.Sin(a) * 12; g.DrawLine(outline, 16 + (float)Math.Cos(a) * 8, 16 + (float)Math.Sin(a) * 8, x, y); }
                g.FillEllipse(paper, 12, 12, 8, 8); g.DrawEllipse(outline, 12, 12, 8, 8);
                break;
            case AurorixIcon.Backup:
            case AurorixIcon.Restore:
                g.FillRectangle(blue, 5, 5, 22, 22); g.DrawRectangle(outline, 5, 5, 22, 22);
                g.FillRectangle(paper, 9, 5, 14, 8); g.DrawRectangle(outline, 9, 5, 14, 8);
                g.FillRectangle(darkBlue, 12, 17, 8, 7);
                if (icon == AurorixIcon.Backup) { g.DrawLine(whiteHeavyPen, 16, 3, 16, 12); g.DrawLine(whiteHeavyPen, 12, 8, 16, 12); g.DrawLine(whiteHeavyPen, 20, 8, 16, 12); }
                else { g.DrawLine(greenHeavyPen, 16, 29, 16, 18); g.DrawLine(greenHeavyPen, 12, 22, 16, 18); g.DrawLine(greenHeavyPen, 20, 22, 16, 18); }
                break;
            case AurorixIcon.Import:
            case AurorixIcon.Export:
                g.FillRectangle(paper, 7, 3, 17, 24); g.DrawRectangle(outline, 7, 3, 17, 24);
                g.DrawLine(line, 10, 9, 20, 9); g.DrawLine(line, 10, 13, 20, 13); g.DrawLine(line, 10, 17, 17, 17);
                if (icon == AurorixIcon.Import) { g.DrawLine(greenActionPen, 25, 21, 16, 21); g.DrawLine(greenActionPen, 20, 17, 16, 21); g.DrawLine(greenActionPen, 20, 25, 16, 21); }
                else { g.DrawLine(blueActionPen, 7, 21, 16, 21); g.DrawLine(blueActionPen, 12, 17, 16, 21); g.DrawLine(blueActionPen, 12, 25, 16, 21); }
                break;
            case AurorixIcon.CoverArt:
                g.FillRectangle(blue, 5, 3, 22, 26); g.DrawRectangle(outline, 5, 3, 22, 26);
                g.FillRectangle(gold, 8, 6, 16, 12); g.DrawRectangle(outline, 8, 6, 16, 12);
                g.FillEllipse(red, 17, 8, 4, 4); g.FillPolygon(green, new[] { new Point(9,17), new Point(14,11), new Point(20,17) });
                g.DrawLine(whitePen, 9, 23, 23, 23); g.DrawLine(whitePen, 9, 26, 19, 26);
                break;
            case AurorixIcon.Screenshot:
                g.FillRectangle(paper, 3, 5, 26, 21); g.DrawRectangle(outline, 3, 5, 26, 21);
                g.FillEllipse(gold, 20, 8, 5, 5); g.FillPolygon(green, new[] { new Point(5,23), new Point(12,13), new Point(17,19), new Point(21,15), new Point(27,23) });
                break;
            case AurorixIcon.Preview:
                g.FillEllipse(blue, 3, 9, 26, 14); g.DrawEllipse(outline, 3, 9, 26, 14);
                g.FillEllipse(white, 11, 7, 10, 18); g.FillEllipse(darkBlue, 13, 10, 6, 12);
                g.FillEllipse(white, 15, 12, 2, 3);
                break;
            case AurorixIcon.Metadata:
                g.FillRectangle(paper, 6, 3, 20, 26); g.DrawRectangle(outline, 6, 3, 20, 26);
                g.FillRectangle(blue, 6, 3, 20, 5); g.DrawLine(line, 10, 12, 22, 12); g.DrawLine(line, 10, 16, 22, 16); g.DrawLine(line, 10, 20, 22, 20); g.DrawLine(line, 10, 24, 18, 24);
                break;
            case AurorixIcon.BatchEdit:
                g.FillRectangle(paper, 4, 4, 24, 24); g.DrawRectangle(outline, 4, 4, 24, 24);
                for (int y = 9; y <= 21; y += 6) { g.FillRectangle(green, 7, y, 4, 4); g.DrawLine(line, 14, y + 2, 24, y + 2); }
                g.DrawLine(orangeHeavyPen, 19, 27, 28, 18);
                break;
            case AurorixIcon.Search:
                g.FillEllipse(blue, 4, 3, 18, 18); g.DrawEllipse(outline, 4, 3, 18, 18);
                g.DrawLine(darkHeavyPen, 19, 19, 28, 28);
                g.DrawLine(line, 8, 7, 16, 7);
                break;
            case AurorixIcon.Download:
                g.DrawLine(downloadPen, 16, 3, 16, 21);
                g.DrawLine(downloadPen, 9, 14, 16, 21);
                g.DrawLine(downloadPen, 23, 14, 16, 21);
                g.FillRectangle(green, 5, 23, 22, 6); g.DrawRectangle(outline, 5, 23, 22, 6);
                break;
            case AurorixIcon.Refresh:
                g.DrawArc(refreshPen, 5, 5, 22, 22, 35, 285);
                g.FillPolygon(blue, new[] { new Point(22, 3), new Point(29, 8), new Point(21, 11) });
                break;
            case AurorixIcon.Warning:
                g.FillPolygon(gold, new[] { new Point(16, 3), new Point(30, 28), new Point(2, 28) });
                g.DrawPolygon(outline, new[] { new Point(16, 3), new Point(30, 28), new Point(2, 28) });
                g.DrawLine(warningPen, 16, 10, 16, 20); g.FillEllipse(shadow, 14.5f, 23, 3, 3);
                break;
            case AurorixIcon.Information:
                g.FillEllipse(blue, 3, 3, 26, 26); g.DrawEllipse(outline, 3, 3, 26, 26);
                g.FillEllipse(white, 14, 8, 4, 4); g.FillRectangle(white, 14, 14, 4, 10);
                break;
        }
    }
}
