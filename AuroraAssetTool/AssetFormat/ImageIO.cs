using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using SkiaSharp;

namespace AuroraAssetTool.AssetFormat;

/// <summary>
/// Loads image files into a System.Drawing.Bitmap for use with PictureBox/AssetFile.
/// Windows' built-in image codecs (what System.Drawing uses on its own) don't understand
/// WebP at all, so this goes through SkiaSharp - a long-established, stable cross-platform
/// image library - for decoding, then converts the result into a normal Bitmap.
/// </summary>
public static class ImageIO
{
    public const string OpenFileDialogFilter =
        "Images (*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif";

    /// <summary>
    /// Standard size for Aurora cover art. This matches XboxUnity's own "Large" cover archive
    /// size (900x600) - the same size covers already arrive at when fetched via Online Assets -
    /// so manually-supplied covers end up consistent with those.
    /// </summary>
    public const int AuroraCoverWidth = 900;
    public const int AuroraCoverHeight = 600;

    private const int MaxAssetImageDimension = 8192;
    private static readonly string[] SupportedExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".gif" };

    private static void ValidateDimensions(int width, int height, string source)
    {
        if (width <= 0 || height <= 0 || width > MaxAssetImageDimension || height > MaxAssetImageDimension)
        {
            throw new InvalidDataException(
                $"Image '{source}' has unsupported dimensions {width}x{height}. " +
                $"Asset images must be between 1 and {MaxAssetImageDimension} pixels on each side.");
        }
    }

    public static bool IsSupportedImageFile(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return Array.IndexOf(SupportedExtensions, ext) >= 0;
    }

    /// <summary>
    /// Decodes image bytes into a bitmap that no longer depends on the source stream's lifetime.
    /// </summary>
    public static Bitmap LoadBitmap(byte[] imageBytes)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        using var stream = new SKMemoryStream(imageBytes);
        using var codec = SKCodec.Create(stream)
            ?? throw new InvalidDataException("Couldn't read image data.");
        ValidateDimensions(codec.Info.Width, codec.Info.Height, "image data");

        using var bitmap = SKBitmap.Decode(imageBytes)
            ?? throw new InvalidDataException("Couldn't decode image data.");
        return ToBitmap(bitmap);
    }

    /// <summary>Loads any supported image format (including WebP) into a System.Drawing.Bitmap.</summary>
    public static Bitmap LoadBitmap(string path)
    {
        using var codec = SKCodec.Create(path)
            ?? throw new InvalidDataException($"Couldn't read image header: {path}");
        ValidateDimensions(codec.Info.Width, codec.Info.Height, path);

        using var bitmap = SKBitmap.Decode(path)
            ?? throw new InvalidDataException($"Couldn't decode image: {path}");
        return ToBitmap(bitmap);
    }

    private static Bitmap ToBitmap(SKBitmap skBitmap)
    {
        var bitmap = new Bitmap(skBitmap.Width, skBitmap.Height, PixelFormat.Format32bppArgb);
        try
        {
            var rect = new Rectangle(0, 0, skBitmap.Width, skBitmap.Height);
            var bitmapData = bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < skBitmap.Height; y++)
                {
                    IntPtr rowPtr = bitmapData.Scan0 + y * bitmapData.Stride;
                    for (int x = 0; x < skBitmap.Width; x++)
                    {
                        SKColor color = skBitmap.GetPixel(x, y);
                        int argb = (color.Alpha << 24) | (color.Red << 16) | (color.Green << 8) | color.Blue;
                        System.Runtime.InteropServices.Marshal.WriteInt32(rowPtr, x * 4, argb);
                    }
                }
            }
            finally
            {
                bitmap.UnlockBits(bitmapData);
            }

            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Scales the source image to fit within targetWidth x targetHeight while preserving its
    /// aspect ratio (no stretching/distortion), then centers it on a canvas of exactly that
    /// size with transparent padding on whichever sides are needed.
    /// </summary>
    public static Bitmap ResizeToFit(Bitmap source, int targetWidth, int targetHeight)
    {
        double scale = Math.Min((double)targetWidth / source.Width, (double)targetHeight / source.Height);
        int newWidth = Math.Max(1, (int)Math.Round(source.Width * scale));
        int newHeight = Math.Max(1, (int)Math.Round(source.Height * scale));

        var result = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(result))
        {
            g.Clear(Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            int x = (targetWidth - newWidth) / 2;
            int y = (targetHeight - newHeight) / 2;
            g.DrawImage(source, x, y, newWidth, newHeight);
        }
        return result;
    }
}
