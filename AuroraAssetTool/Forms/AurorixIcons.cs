using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using SkiaSharp;

namespace AuroraAssetTool.Forms;

public enum AurorixIcon
{
    GameLibrary, Database, Folder, Settings,
    Backup, Restore, Import, Export,
    CoverArt, Screenshot, Preview,
    Metadata, BatchEdit,
    Search, Download, Refresh,
    Warning, Information,
    IconBanner, UsbDrive, Feedback, GitHub
}

/// <summary>
/// Original Aurorix icons drawn with System.Drawing vector primitives.
/// No icon font, external symbol package, or raster icon files are required.
/// </summary>
public static class AurorixIcons
{
    public static IReadOnlyList<AurorixIcon> All { get; } = Enum.GetValues<AurorixIcon>();

    public static Bitmap CreateBitmap(AurorixIcon icon, int size, Color? color = null, bool filled = false)
    {
        if (size is not (16 or 20 or 24 or 32))
            throw new ArgumentOutOfRangeException(nameof(size), "Aurorix icons are rendered at 16, 20, 24, or 32 pixels.");
        if (!Enum.IsDefined(icon))
            throw new ArgumentOutOfRangeException(nameof(icon));

        Color foreground = color ?? Color.FromArgb(72, 82, 96);
        if (icon == AurorixIcon.GitHub)
            return CreateGitHubMarkBitmap(size, foreground);

        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Transparent);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.ScaleTransform(size / 24f, size / 24f);

        using var pen = new Pen(foreground, filled ? 2.0f : 1.65f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        using var brush = new SolidBrush(foreground);

        DrawGlyph(graphics, pen, brush, icon, filled);
        return bitmap;
    }

    private static void DrawGlyph(Graphics g, Pen pen, Brush brush, AurorixIcon icon, bool filled)
    {
        switch (icon)
        {
            case AurorixIcon.GameLibrary:
                // Retro gamepad in front of a small library shelf.
                StrokeRoundRect(g, pen, 3, 4, 18, 6, 1);
                StrokeLine(g, pen, 5, 12, 5, 19);
                StrokeLine(g, pen, 19, 12, 19, 19);
                StrokeLine(g, pen, 4, 20, 20, 20);
                if (filled) FillRoundRect(g, brush, 5, 13, 14, 6, 2);
                else StrokeRoundRect(g, pen, 5, 13, 14, 6, 2);
                StrokeLine(g, pen, 8, 16, 11, 16);
                StrokeLine(g, pen, 9.5f, 14.5f, 9.5f, 17.5f);
                FillEllipse(g, brush, 14, 14.5f, 1.8f, 1.8f);
                FillEllipse(g, brush, 17, 16.5f, 1.8f, 1.8f);
                break;

            case AurorixIcon.Database:
                if (filled)
                {
                    FillEllipse(g, brush, 3, 3, 18, 6);
                    FillRect(g, brush, 3, 6, 18, 11);
                    FillEllipse(g, brush, 3, 14, 18, 6);
                }
                StrokeEllipse(g, pen, 3, 3, 18, 6);
                StrokeLine(g, pen, 3, 6, 3, 17);
                StrokeLine(g, pen, 21, 6, 21, 17);
                StrokeArc(g, pen, 3, 11, 18, 6, 0, 180);
                StrokeArc(g, pen, 3, 14, 18, 6, 0, 180);
                break;

            case AurorixIcon.Folder:
                if (filled) FillRoundRect(g, brush, 2.5f, 6, 19, 13, 2);
                else
                {
                    StrokeLine(g, pen, 2.5f, 7, 2.5f, 18);
                    StrokeLine(g, pen, 2.5f, 18, 21.5f, 18);
                    StrokeLine(g, pen, 21.5f, 18, 21.5f, 7);
                }
                StrokeLine(g, pen, 2.5f, 7, 9, 7);
                StrokeLine(g, pen, 9, 7, 11, 9);
                StrokeLine(g, pen, 11, 9, 21.5f, 9);
                StrokeLine(g, pen, 2.5f, 7, 2.5f, 5);
                StrokeLine(g, pen, 2.5f, 5, 8.5f, 5);
                StrokeLine(g, pen, 8.5f, 5, 10.5f, 7);
                StrokeLine(g, pen, 10.5f, 7, 21.5f, 7);
                StrokeLine(g, pen, 21.5f, 7, 21.5f, 17);
                break;

            case AurorixIcon.Settings:
                DrawGear(g, pen, brush, filled);
                break;

            case AurorixIcon.Backup:
                StrokeRoundRect(g, pen, 3, 7, 18, 13, 1.5f);
                StrokeLine(g, pen, 7, 7, 7, 4);
                StrokeLine(g, pen, 7, 4, 17, 4);
                StrokeLine(g, pen, 17, 4, 17, 7);
                StrokeLine(g, pen, 12, 16, 12, 9);
                StrokeLine(g, pen, 9, 12, 12, 9);
                StrokeLine(g, pen, 15, 12, 12, 9);
                break;

            case AurorixIcon.Restore:
                StrokeRoundRect(g, pen, 3, 7, 18, 13, 1.5f);
                StrokeLine(g, pen, 7, 7, 7, 4);
                StrokeLine(g, pen, 7, 4, 17, 4);
                StrokeLine(g, pen, 17, 4, 17, 7);
                StrokeLine(g, pen, 12, 9, 12, 16);
                StrokeLine(g, pen, 9, 13, 12, 16);
                StrokeLine(g, pen, 15, 13, 12, 16);
                break;

            case AurorixIcon.Import:
                StrokeRoundRect(g, pen, 3, 11, 18, 9, 1.5f);
                StrokeLine(g, pen, 12, 3, 12, 15);
                StrokeLine(g, pen, 8, 11, 12, 15);
                StrokeLine(g, pen, 16, 11, 12, 15);
                StrokeLine(g, pen, 7, 17, 17, 17);
                break;

            case AurorixIcon.Export:
                StrokeRoundRect(g, pen, 3, 11, 18, 9, 1.5f);
                StrokeLine(g, pen, 12, 15, 12, 3);
                StrokeLine(g, pen, 8, 7, 12, 3);
                StrokeLine(g, pen, 16, 7, 12, 3);
                StrokeLine(g, pen, 7, 17, 17, 17);
                break;

            case AurorixIcon.CoverArt:
                StrokeRoundRect(g, pen, 2.5f, 3.5f, 19, 17, 1.5f);
                StrokeEllipse(g, pen, 6, 7, 3, 3);
                StrokeLine(g, pen, 4, 17, 9, 12);
                StrokeLine(g, pen, 9, 12, 12, 15);
                StrokeLine(g, pen, 12, 15, 16, 10);
                StrokeLine(g, pen, 16, 10, 20, 15);
                if (filled) FillEllipse(g, brush, 6, 7, 3, 3);
                break;

            case AurorixIcon.Screenshot:
                StrokeRoundRect(g, pen, 2.5f, 7, 19, 12, 2);
                StrokeRoundRect(g, pen, 7, 4, 7, 4, 1);
                StrokeEllipse(g, pen, 8, 9, 8, 8);
                StrokeEllipse(g, pen, 10, 11, 4, 4);
                FillEllipse(g, brush, 18, 9, 1.5f, 1.5f);
                if (filled) FillEllipse(g, brush, 10, 11, 4, 4);
                break;

            case AurorixIcon.Preview:
                DrawEye(g, pen, brush, filled);
                break;

            case AurorixIcon.Metadata:
                StrokeRoundRect(g, pen, 4, 2.5f, 16, 19, 1.5f);
                StrokeLine(g, pen, 7, 7, 13, 7);
                StrokeLine(g, pen, 7, 10, 17, 10);
                StrokeLine(g, pen, 7, 13, 17, 13);
                StrokeLine(g, pen, 7, 16, 12, 16);
                StrokeEllipse(g, pen, 15, 15, 5, 5);
                StrokeLine(g, pen, 17.5f, 16, 17.5f, 18);
                FillEllipse(g, brush, 17, 14, 1, 1);
                break;

            case AurorixIcon.BatchEdit:
                StrokeRoundRect(g, pen, 3, 3, 15, 18, 1);
                StrokeLine(g, pen, 8, 3, 8, 21);
                StrokeLine(g, pen, 13, 3, 13, 21);
                StrokeLine(g, pen, 3, 9, 18, 9);
                StrokeLine(g, pen, 3, 15, 15, 15);
                StrokeLine(g, pen, 14, 18, 20, 12);
                StrokeLine(g, pen, 18.5f, 10.5f, 21, 13);
                StrokeLine(g, pen, 13, 19, 14, 21);
                break;

            case AurorixIcon.Search:
                StrokeEllipse(g, pen, 3, 3, 12, 12);
                StrokeLine(g, pen, 14, 14, 21, 21);
                if (filled) FillEllipse(g, brush, 6, 6, 6, 6);
                break;

            case AurorixIcon.Download:
                StrokeRoundRect(g, pen, 3, 14, 18, 6, 1.5f);
                StrokeLine(g, pen, 12, 3, 12, 16);
                StrokeLine(g, pen, 7, 11, 12, 16);
                StrokeLine(g, pen, 17, 11, 12, 16);
                StrokeLine(g, pen, 8, 17, 16, 17);
                break;

            case AurorixIcon.Refresh:
                DrawRefresh(g, pen, brush, filled);
                break;

            case AurorixIcon.Warning:
                PointF[] warning = { new(12, 2.5f), new(22, 20.5f), new(2, 20.5f) };
                if (filled) g.FillPolygon(brush, warning);
                else g.DrawPolygon(pen, warning);
                Color previous = pen.Color;
                using (var contrast = new Pen(filled ? Color.FromArgb(240, 240, 240) : previous, 1.8f))
                {
                    StrokeLine(g, contrast, 12, 8, 12, 14);
                    using var dot = new SolidBrush(contrast.Color);
                    FillEllipse(g, dot, 11.2f, 16.5f, 1.6f, 1.6f);
                }
                break;

            case AurorixIcon.Information:
                StrokeEllipse(g, pen, 3, 3, 18, 18);
                if (filled) FillEllipse(g, brush, 4, 4, 16, 16);
                Color infoColor = filled ? Color.FromArgb(240, 240, 240) : pen.Color;
                using (var infoPen = new Pen(infoColor, 1.8f))
                {
                    FillEllipse(g, new SolidBrush(infoColor), 11, 7, 2, 2);
                    StrokeLine(g, infoPen, 12, 11, 12, 17);
                }
                break;

            case AurorixIcon.IconBanner:
                StrokeRoundRect(g, pen, 2.5f, 5, 13, 15, 1);
                StrokeRoundRect(g, pen, 8.5f, 2.5f, 13, 15, 1);
                StrokeLine(g, pen, 11, 7, 18, 7);
                StrokeLine(g, pen, 11, 10, 18, 10);
                StrokeLine(g, pen, 5, 12, 9, 12);
                break;

            case AurorixIcon.UsbDrive:
                StrokeRoundRect(g, pen, 7, 7, 10, 14, 1.5f);
                StrokeLine(g, pen, 12, 2.5f, 12, 7);
                StrokeLine(g, pen, 9, 2.5f, 15, 2.5f);
                StrokeLine(g, pen, 9, 2.5f, 9, 5);
                StrokeLine(g, pen, 15, 2.5f, 15, 5);
                StrokeLine(g, pen, 12, 21, 12, 23);
                FillEllipse(g, brush, 10.5f, 10, 3, 3);
                StrokeLine(g, pen, 10, 16, 14, 16);
                break;

            case AurorixIcon.Feedback:
                StrokeRoundRect(g, pen, 3, 3, 18, 15, 2);
                StrokeLine(g, pen, 8, 18, 6, 21);
                StrokeLine(g, pen, 6, 21, 13, 18);
                StrokeLine(g, pen, 7, 8, 17, 8);
                StrokeLine(g, pen, 7, 12, 14, 12);
                break;

            case AurorixIcon.GitHub:
                // Handled by CreateGitHubMarkBitmap before allocating the drawing surface.
                break;
        }
    }

    private static void DrawGear(Graphics g, Pen pen, Brush brush, bool filled)
    {
        using var path = new GraphicsPath();
        PointF[] points =
        {
            new(10, 2), new(14, 2), new(15, 5), new(18, 6),
            new(21, 4), new(23, 7), new(21, 10), new(21, 14),
            new(23, 17), new(21, 20), new(18, 18), new(15, 19),
            new(14, 22), new(10, 22), new(9, 19), new(6, 18),
            new(3, 20), new(1, 17), new(3, 14), new(3, 10),
            new(1, 7), new(3, 4), new(6, 6), new(9, 5)
        };
        path.AddPolygon(points);
        if (filled) g.FillPath(brush, path);
        else g.DrawPath(pen, path);
        if (filled)
        {
            using var cutout = new SolidBrush(Color.Transparent);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.FillEllipse(cutout, 8, 8, 8, 8);
            g.CompositingMode = CompositingMode.SourceOver;
        }
        else
            g.DrawEllipse(pen, 8, 8, 8, 8);
    }

    private static void DrawEye(Graphics g, Pen pen, Brush brush, bool filled)
    {
        using var path = new GraphicsPath();
        path.AddBezier(2.5f, 12, 6, 5, 18, 5, 21.5f, 12);
        path.AddBezier(21.5f, 12, 18, 19, 6, 19, 2.5f, 12);
        if (filled) g.FillPath(brush, path);
        else g.DrawPath(pen, path);
        Color center = filled ? Color.FromArgb(240, 240, 240) : pen.Color;
        using var pupilPen = new Pen(center, 1.6f);
        using var pupilBrush = new SolidBrush(center);
        g.DrawEllipse(pupilPen, 8, 8, 8, 8);
        g.FillEllipse(pupilBrush, 10.5f, 10.5f, 3, 3);
    }

    private static void DrawRefresh(Graphics g, Pen pen, Brush brush, bool filled)
    {
        g.DrawArc(pen, 4, 4, 16, 16, 42, 250);
        PointF[] first = { new(18, 3), new(22, 4), new(19, 8) };
        g.FillPolygon(brush, first);
        g.DrawArc(pen, 4, 4, 16, 16, 222, 250);
        PointF[] second = { new(6, 21), new(2, 20), new(5, 16) };
        g.FillPolygon(brush, second);
        if (filled)
        {
            using var dot = new SolidBrush(pen.Color);
            g.FillEllipse(dot, 10, 10, 4, 4);
        }
    }

    // GitHub mark path sourced from simple-icons/icons/github.svg (CC0 1.0).
    // It is used only for the repository-link toolbar action.
    private const string GitHubMarkPath =
        "M12 .297c-6.63 0-12 5.373-12 12 0 5.303 3.438 9.8 8.205 11.385.6.113.82-.258.82-.577 0-.285-.01-1.04-.015-2.04-3.338.724-4.042-1.61-4.042-1.61C4.422 18.07 3.633 17.7 3.633 17.7c-1.087-.744.084-.729.084-.729 1.205.084 1.838 1.236 1.838 1.236 1.07 1.835 2.809 1.305 3.495.998.108-.776.417-1.305.76-1.605-2.665-.3-5.466-1.332-5.466-5.93 0-1.31.465-2.38 1.235-3.22-.135-.303-.54-1.523.105-3.176 0 0 1.005-.322 3.3 1.23.96-.267 1.98-.399 3-.405 1.02.006 2.04.138 3 .405 2.28-1.552 3.285-1.23 3.285-1.23.645 1.653.24 2.873.12 3.176.765.84 1.23 1.91 1.23 3.22 0 4.61-2.805 5.625-5.475 5.92.42.36.81 1.096.81 2.22 0 1.606-.015 2.896-.015 3.286 0 .315.21.69.825.57C20.565 22.092 24 17.592 24 12.297c0-6.627-5.373-12-12-12";

    private static Bitmap CreateGitHubMarkBitmap(int size, Color foreground)
    {
        using var bitmap = new SKBitmap(size, size, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);

        using var path = SKPath.ParseSvgPathData(GitHubMarkPath)
            ?? throw new InvalidOperationException("The GitHub mark path could not be parsed.");
        using var paint = new SKPaint
        {
            Color = new SKColor(foreground.R, foreground.G, foreground.B, foreground.A),
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
        };

        canvas.Scale(size / 24f, size / 24f);
        canvas.DrawPath(path, paint);
        canvas.Flush();

        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("The GitHub mark could not be encoded.");
        using var stream = new MemoryStream(encoded.ToArray());
        using var decoded = new Bitmap(stream);
        return new Bitmap(decoded);
    }

    private static void StrokeLine(Graphics g, Pen pen, float x1, float y1, float x2, float y2) =>
        g.DrawLine(pen, x1, y1, x2, y2);

    private static void StrokeEllipse(Graphics g, Pen pen, float x, float y, float width, float height) =>
        g.DrawEllipse(pen, x, y, width, height);

    private static void FillEllipse(Graphics g, Brush brush, float x, float y, float width, float height) =>
        g.FillEllipse(brush, x, y, width, height);

    private static void StrokeArc(Graphics g, Pen pen, float x, float y, float width, float height, float startAngle, float sweepAngle) =>
        g.DrawArc(pen, x, y, width, height, startAngle, sweepAngle);

    private static void StrokeRoundRect(Graphics g, Pen pen, float x, float y, float width, float height, float radius)
    {
        using var path = new GraphicsPath();
        AddRoundRect(path, x, y, width, height, radius);
        g.DrawPath(pen, path);
    }

    private static void FillRoundRect(Graphics g, Brush brush, float x, float y, float width, float height, float radius)
    {
        using var path = new GraphicsPath();
        AddRoundRect(path, x, y, width, height, radius);
        g.FillPath(brush, path);
    }

    private static void AddRoundRect(GraphicsPath path, float x, float y, float width, float height, float radius)
    {
        float diameter = radius * 2;
        path.AddArc(x, y, diameter, diameter, 180, 90);
        path.AddArc(x + width - diameter, y, diameter, diameter, 270, 90);
        path.AddArc(x + width - diameter, y + height - diameter, diameter, diameter, 0, 90);
        path.AddArc(x, y + height - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
    }

    private static void FillRect(Graphics g, Brush brush, float x, float y, float width, float height) =>
        g.FillRectangle(brush, x, y, width, height);

    private static void StrokeRect(Graphics g, Pen pen, float x, float y, float width, float height) =>
        g.DrawRectangle(pen, x, y, width, height);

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
        AurorixIcon.IconBanner => "Icon and Banner",
        AurorixIcon.UsbDrive => "USB Drive",
        AurorixIcon.GitHub => "GitHub",
        _ => icon.ToString()
    };
}
