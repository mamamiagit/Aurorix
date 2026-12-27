using System.Drawing;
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
/// Draws Aurorix's interface icons as transparent 24-unit vector shapes, then rasterizes
/// them at the requested size. This avoids optional system-font or icon-package dependencies.
/// The repository mark uses its separately attributed Simple Icons path.
/// </summary>
public static class AurorixIcons
{
    public static IReadOnlyList<AurorixIcon> All { get; } = Enum.GetValues<AurorixIcon>();

    public static Bitmap CreateBitmap(AurorixIcon icon, int size, Color? color = null, bool filled = false)
    {
        if (size is not (16 or 20 or 24 or 32))
            throw new ArgumentOutOfRangeException(nameof(size), "Icons are rendered at 16, 20, 24, or 32 pixels.");

        Color foreground = color ?? Color.FromArgb(72, 82, 96);
        return icon == AurorixIcon.GitHub
            ? CreateGitHubMarkBitmap(size, foreground)
            : CreateFallbackBitmap(icon, size, foreground, filled);
    }

    private static Bitmap CreateFallbackBitmap(AurorixIcon icon, int size, Color foreground, bool filled)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Transparent);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        graphics.ScaleTransform(size / 24f, size / 24f);

        using var pen = new Pen(foreground, 2.0f)
        {
            StartCap = System.Drawing.Drawing2D.LineCap.Round,
            EndCap = System.Drawing.Drawing2D.LineCap.Round,
            LineJoin = System.Drawing.Drawing2D.LineJoin.Round,
        };
        using var brush = new SolidBrush(foreground);

        void Line(float x1, float y1, float x2, float y2) => graphics.DrawLine(pen, x1, y1, x2, y2);
        void Circle(float x, float y, float diameter) => graphics.DrawEllipse(pen, x, y, diameter, diameter);
        void FilledCircle(float x, float y, float diameter) => graphics.FillEllipse(brush, x, y, diameter, diameter);
        void ArrowDown(float x, float top, float bottom)
        {
            Line(x, top, x, bottom);
            Line(x, bottom, x - 4, bottom - 4);
            Line(x, bottom, x + 4, bottom - 4);
        }
        void Tray()
        {
            Line(4, 16, 4, 20);
            Line(4, 20, 20, 20);
            Line(20, 20, 20, 16);
            Line(4, 16, 9, 16);
            Line(9, 16, 11, 18);
            Line(11, 18, 13, 18);
            Line(13, 18, 15, 16);
            Line(15, 16, 20, 16);
        }
        void ImageFrame()
        {
            graphics.DrawRectangle(pen, 3, 4, 18, 16);
            Circle(7, 7, 3);
            Line(5, 18, 11, 12);
            Line(11, 12, 15, 16);
            Line(15, 16, 18, 13);
        }
        void Document()
        {
            graphics.DrawRectangle(pen, 5, 3, 14, 18);
            Line(8, 9, 16, 9);
            Line(8, 13, 16, 13);
            Line(8, 17, 14, 17);
        }

        switch (icon)
        {
            case AurorixIcon.GameLibrary:
                if (filled)
                {
                    graphics.FillRectangle(brush, 3, 5, 8, 14);
                    graphics.FillRectangle(brush, 13, 5, 8, 14);
                }
                else
                {
                    graphics.DrawRectangle(pen, 3, 5, 8, 14);
                    graphics.DrawRectangle(pen, 13, 5, 8, 14);
                    Line(5, 9, 9, 9);
                    Line(15, 9, 19, 9);
                }
                break;
            case AurorixIcon.Database:
                graphics.DrawEllipse(pen, 4, 3, 16, 6);
                Line(4, 6, 4, 18);
                Line(20, 6, 20, 18);
                graphics.DrawArc(pen, 4, 15, 16, 6, 0, 180);
                graphics.DrawArc(pen, 4, 9, 16, 6, 0, 180);
                break;
            case AurorixIcon.Folder:
                PointF[] folderPoints =
                {
                    new(2.5f, 7), new(9, 7), new(11, 9),
                    new(21.5f, 9), new(20, 19), new(3, 19)
                };
                if (filled)
                    graphics.FillPolygon(brush, folderPoints);
                else
                {
                    graphics.DrawPolygon(pen, folderPoints);
                    Line(2.5f, 7, 3, 19);
                }
                break;
            case AurorixIcon.Settings:
                var gear = new PointF[16];
                for (int i = 0; i < gear.Length; i++)
                {
                    double angle = Math.PI * 2 * i / gear.Length - Math.PI / 2;
                    float radius = i % 2 == 0 ? 9f : 7f;
                    gear[i] = new PointF(12 + (float)Math.Cos(angle) * radius,
                        12 + (float)Math.Sin(angle) * radius);
                }
                graphics.DrawPolygon(pen, gear);
                Circle(9, 9, 6);
                break;
            case AurorixIcon.Backup:
                graphics.DrawRectangle(pen, 4, 9, 16, 11);
                Line(8, 9, 8, 5);
                Line(8, 5, 16, 5);
                Line(16, 5, 16, 9);
                Line(12, 3, 12, 12);
                Line(12, 3, 9, 6);
                Line(12, 3, 15, 6);
                break;
            case AurorixIcon.Restore:
                graphics.DrawArc(pen, 4, 4, 16, 16, 35, 290);
                Line(4, 5, 4, 11);
                Line(4, 5, 10, 5);
                Line(12, 8, 12, 13);
                Line(12, 13, 16, 16);
                break;
            case AurorixIcon.Import:
                ArrowDown(12, 3, 15);
                Tray();
                break;
            case AurorixIcon.Export:
                graphics.DrawRectangle(pen, 4, 11, 16, 9);
                Line(12, 16, 12, 4);
                Line(12, 4, 8, 8);
                Line(12, 4, 16, 8);
                break;
            case AurorixIcon.CoverArt:
                ImageFrame();
                break;
            case AurorixIcon.Screenshot:
                graphics.DrawRectangle(pen, 3, 5, 18, 14);
                Circle(8, 8, 8);
                FilledCircle(10.5f, 10.5f, 3);
                Circle(17, 6, 1.5f);
                break;
            case AurorixIcon.Preview:
                graphics.DrawBezier(pen, new PointF(2, 12), new PointF(7, 4), new PointF(17, 4), new PointF(22, 12));
                graphics.DrawBezier(pen, new PointF(2, 12), new PointF(7, 20), new PointF(17, 20), new PointF(22, 12));
                Circle(9, 9, 6);
                break;
            case AurorixIcon.Metadata:
                Document();
                break;
            case AurorixIcon.BatchEdit:
                for (int y = 6; y <= 18; y += 6)
                {
                    graphics.DrawRectangle(pen, 3, y - 2, 4, 4);
                    Line(10, y, 20, y);
                }
                break;
            case AurorixIcon.Search:
                Circle(3, 3, 13);
                Line(15, 15, 21, 21);
                break;
            case AurorixIcon.Download:
                ArrowDown(12, 3, 15);
                Tray();
                break;
            case AurorixIcon.Refresh:
                graphics.DrawArc(pen, 4, 4, 16, 16, 35, 290);
                Line(16, 4, 21, 5);
                Line(21, 5, 20, 10);
                break;
            case AurorixIcon.Warning:
                graphics.DrawPolygon(pen, new[] { new PointF(12, 2), new PointF(22, 21), new PointF(2, 21) });
                Line(12, 8, 12, 14);
                FilledCircle(11, 17, 2);
                break;
            case AurorixIcon.Information:
                Circle(3, 3, 18);
                FilledCircle(11, 7, 2);
                Line(12, 11, 12, 17);
                break;
            case AurorixIcon.IconBanner:
                graphics.DrawRectangle(pen, 2, 5, 20, 14);
                Line(10, 5, 10, 19);
                Circle(4, 7, 4);
                Line(12, 9, 20, 9);
                Line(12, 13, 19, 13);
                break;
            case AurorixIcon.UsbDrive:
                Line(12, 20, 12, 7);
                Line(12, 7, 8, 11);
                Line(12, 7, 16, 11);
                Line(12, 7, 12, 3);
                graphics.DrawRectangle(pen, 9, 17, 6, 5);
                FilledCircle(7, 10, 3);
                FilledCircle(14.5f, 10, 3);
                break;
            case AurorixIcon.Feedback:
                graphics.DrawRectangle(pen, 3, 4, 18, 13);
                Line(7, 17, 4, 21);
                Line(4, 21, 12, 17);
                FilledCircle(7, 9, 2);
                FilledCircle(11, 9, 2);
                FilledCircle(15, 9, 2);
                break;
            default:
                ImageFrame();
                break;
        }

        Bitmap centered = CenterVisiblePixels(bitmap);
        bitmap.Dispose();
        return centered;
    }

    /// <summary>
    /// Centers the visible vector artwork inside its square bitmap. Different icon paths
    /// occupy slightly different bounds, so centering only the bitmap can leave some glyphs
    /// looking a few pixels higher or lower than their neighbors in native WinForms buttons.
    /// </summary>
    private static Bitmap CenterVisiblePixels(Bitmap source)
    {
        int minX = source.Width;
        int minY = source.Height;
        int maxX = -1;
        int maxY = -1;

        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                if (source.GetPixel(x, y).A <= 8)
                    continue;

                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
        }

        var centered = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        if (maxX < minX || maxY < minY)
            return centered;

        int offsetX = (source.Width - (maxX - minX + 1)) / 2 - minX;
        int offsetY = (source.Height - (maxY - minY + 1)) / 2 - minY;
        // Copy pixels directly rather than drawing through GDI+. Drawing onto a
        // transparent surface can premultiply RGB values on partially transparent
        // antialiased edges, which changes exact theme colors used by selected icons.
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                int destinationX = x + offsetX;
                int destinationY = y + offsetY;
                if ((uint)destinationX < (uint)centered.Width &&
                    (uint)destinationY < (uint)centered.Height)
                {
                    centered.SetPixel(destinationX, destinationY, source.GetPixel(x, y));
                }
            }
        }

        return centered;
    }

    // GitHub mark path sourced from simple-icons/icons/github.svg (CC0 1.0).
    // The monochrome mark is used only as a link to the Aurorix GitHub repository.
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

    public static Bitmap CreateContactSheet()
    {
        const int columns = 3, cellWidth = 220, cellHeight = 78, margin = 12;
        int rows = (All.Count + columns - 1) / columns;
        var sheet = new Bitmap(columns * cellWidth + margin * 2, rows * cellHeight + margin * 2, PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(sheet);
        using var labelFont = new Font("Segoe UI", 8.5f);
        using var detailFont = new Font("Segoe UI", 7f);
        g.Clear(Color.FromArgb(239, 241, 244));
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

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
