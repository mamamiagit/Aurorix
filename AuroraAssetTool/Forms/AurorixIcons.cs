using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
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
    Warning, Information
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
        };

    public static Bitmap CreateBitmap(AurorixIcon icon, int size, Color? color = null, bool filled = false)
    {
        if (size is not (16 or 20 or 24 or 32))
            throw new ArgumentOutOfRangeException(nameof(size), "Fluent icons are rendered at 16, 20, 24, or 32 pixels.");

        Color foreground = color ?? Color.FromArgb(72, 82, 96);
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
        return bitmap;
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
        _ => icon.ToString()
    };
}
