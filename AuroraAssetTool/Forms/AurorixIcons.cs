using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SkiaSharp;
using FluentIcons.Common;
using FluentIcons.WinForms;
using FluentIconGlyph = FluentIcons.Common.Icon;
using FluentIconSize = FluentIcons.Common.IconSize;
using FluentIconVariant = FluentIcons.Common.IconVariant;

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
/// Fluent System Icons rendered from the bundled FluentIcons WinForms font resources.
/// Artwork stays vector-based until it is rasterized at the exact size needed by WinForms.
/// </summary>
public static class AurorixIcons
{
    public static IReadOnlyList<AurorixIcon> All { get; } = Enum.GetValues<AurorixIcon>();

    private static readonly IReadOnlyDictionary<AurorixIcon, FluentIconGlyph> Glyphs =
        new Dictionary<AurorixIcon, FluentIconGlyph>
        {
            [AurorixIcon.GameLibrary] = FluentIconGlyph.Games,
            [AurorixIcon.Database] = FluentIconGlyph.Database,
            [AurorixIcon.Folder] = FluentIconGlyph.Folder,
            [AurorixIcon.Settings] = FluentIconGlyph.Settings,
            [AurorixIcon.Backup] = FluentIconGlyph.ArrowUpload,
            [AurorixIcon.Restore] = FluentIconGlyph.ArrowDownload,
            [AurorixIcon.Import] = FluentIconGlyph.ArrowImport,
            [AurorixIcon.Export] = FluentIconGlyph.ArrowExport,
            [AurorixIcon.CoverArt] = FluentIconGlyph.FilmstripImage,
            [AurorixIcon.Screenshot] = FluentIconGlyph.Camera,
            [AurorixIcon.Preview] = FluentIconGlyph.Eye,
            [AurorixIcon.Metadata] = FluentIconGlyph.DocumentText,
            [AurorixIcon.BatchEdit] = FluentIconGlyph.Edit,
            [AurorixIcon.Search] = FluentIconGlyph.Search,
            [AurorixIcon.Download] = FluentIconGlyph.CloudArrowDown,
            [AurorixIcon.Refresh] = FluentIconGlyph.ArrowSync,
            [AurorixIcon.Warning] = FluentIconGlyph.Warning,
            [AurorixIcon.Information] = FluentIconGlyph.Info,
            [AurorixIcon.IconBanner] = FluentIconGlyph.Collections,
            [AurorixIcon.UsbDrive] = FluentIconGlyph.UsbStick,
            [AurorixIcon.Feedback] = FluentIconGlyph.Chat,
        };

    public static Bitmap CreateBitmap(AurorixIcon icon, int size, Color? color = null, bool filled = false)
    {
        if (size is not (16 or 20 or 24 or 32))
            throw new ArgumentOutOfRangeException(nameof(size), "Fluent icons are rendered at 16, 20, 24, or 32 pixels.");

        Color foreground = color ?? Color.FromArgb(72, 82, 96);
        if (icon == AurorixIcon.GitHub)
            return CreateGitHubMarkBitmap(size, foreground);

        Color matte = Color.FromArgb(240, 240, 240);

        using var glyph = new FluentIcon
        {
            Icon = Glyphs[icon],
            IconSize = FluentIconSize.Resizable,
            IconVariant = filled ? FluentIconVariant.Filled : FluentIconVariant.Regular,
            FontSize = size,
            ForeColor = foreground,
            BackColor = matte,
            Size = new Size(size, size),
            Padding = Padding.Empty,
            Margin = Padding.Empty,
        };

        glyph.CreateControl();
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        glyph.DrawToBitmap(bitmap, new Rectangle(0, 0, size, size));
        ConvertMatteToAlpha(bitmap, foreground, matte);
        if (icon == AurorixIcon.Database)
        {
            Bitmap centered = CenterVisibleGlyph(bitmap);
            bitmap.Dispose();
            return centered;
        }
        return bitmap;
    }

    /// <summary>
    /// The Database glyph has an asymmetric transparent inset in its font cell. Crop only
    /// transparent pixels and center the original raster without scaling or distorting it.
    /// </summary>
    private static Bitmap CenterVisibleGlyph(Bitmap source)
    {
        int left = source.Width;
        int top = source.Height;
        int right = -1;
        int bottom = -1;

        for (int y = 0; y < source.Height; y++)
        for (int x = 0; x < source.Width; x++)
        {
            if (source.GetPixel(x, y).A <= 12)
                continue;

            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x);
            bottom = Math.Max(bottom, y);
        }

        if (right < left || bottom < top)
            return new Bitmap(source);

        var visibleBounds = Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
        using var cropped = source.Clone(visibleBounds, PixelFormat.Format32bppArgb);
        var centered = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using Graphics graphics = Graphics.FromImage(centered);
        graphics.Clear(Color.Transparent);
        int xOffset = (source.Width - cropped.Width) / 2;
        int yOffset = (source.Height - cropped.Height) / 2;
        graphics.DrawImageUnscaled(cropped, xOffset, yOffset);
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

    /// <summary>
    /// DrawToBitmap flattens the WinForms icon control onto its control background.
    /// Reconstruct a proper alpha channel so icons stay transparent on both light and dark UI surfaces.
    /// </summary>
    private static void ConvertMatteToAlpha(Bitmap bitmap, Color foreground, Color matte)
    {
        double redDelta = matte.R - foreground.R;
        double greenDelta = matte.G - foreground.G;
        double blueDelta = matte.B - foreground.B;
        double denominator = redDelta * redDelta + greenDelta * greenDelta + blueDelta * blueDelta;
        if (denominator <= 0)
            throw new ArgumentException("The icon foreground must differ from its rendering matte.", nameof(foreground));

        BitmapData data = bitmap.LockBits(
            new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            ImageLockMode.ReadWrite,
            PixelFormat.Format32bppArgb);

        try
        {
            byte[] row = new byte[bitmap.Width * 4];
            for (int y = 0; y < bitmap.Height; y++)
            {
                IntPtr rowAddress = IntPtr.Add(data.Scan0, y * data.Stride);
                Marshal.Copy(rowAddress, row, 0, row.Length);

                for (int x = 0; x < bitmap.Width; x++)
                {
                    int offset = x * 4;
                    double red = row[offset + 2];
                    double green = row[offset + 1];
                    double blue = row[offset];

                    double alpha = (
                        (matte.R - red) * redDelta +
                        (matte.G - green) * greenDelta +
                        (matte.B - blue) * blueDelta) / denominator;
                    byte alphaByte = (byte)Math.Round(Math.Clamp(alpha, 0d, 1d) * 255d);

                    if (alphaByte == 0)
                    {
                        row[offset] = 0;
                        row[offset + 1] = 0;
                        row[offset + 2] = 0;
                    }
                    else
                    {
                        row[offset] = foreground.B;
                        row[offset + 1] = foreground.G;
                        row[offset + 2] = foreground.R;
                    }

                    row[offset + 3] = alphaByte;
                }

                Marshal.Copy(row, 0, rowAddress, row.Length);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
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
