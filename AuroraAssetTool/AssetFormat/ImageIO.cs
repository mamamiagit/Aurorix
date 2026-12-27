using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace AuroraAssetTool.AssetFormat;

/// <summary>
/// Loads image files into a System.Drawing.Bitmap for use with PictureBox/AssetFile.
/// SkiaSharp handles formats such as WebP that the Windows GDI+ codecs do not support.
/// </summary>
public static class ImageIO
{
    public const string OpenFileDialogFilter =
        "Images (*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif";

    public const int AuroraCoverWidth = 900;
    public const int AuroraCoverHeight = 600;

    // These limits apply to every image entering an Aurora asset, including remote downloads.
    // Check the encoded byte count and codec header before allocating a decoded bitmap.
    private const int MaxAssetImageDimension = 8192;
    private const long MaxAssetImagePixels = 32L * 1024 * 1024;
    private const long MaxAssetImageBytes = 128L * 1024 * 1024;
    private static readonly string[] SupportedExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".gif" };

    private static void ValidateDimensions(int width, int height, string source)
    {
        if (width <= 0 || height <= 0 || width > MaxAssetImageDimension || height > MaxAssetImageDimension)
        {
            throw new InvalidDataException(
                $"Image '{source}' has unsupported dimensions {width}x{height}. " +
                $"Asset images must be between 1 and {MaxAssetImageDimension} pixels on each side.");
        }

        long pixelCount = (long)width * height;
        if (pixelCount > MaxAssetImagePixels)
        {
            throw new InvalidDataException(
                $"Image '{source}' contains {pixelCount:N0} pixels, exceeding the {MaxAssetImagePixels:N0}-pixel safety limit.");
        }
    }

    public static bool IsSupportedImageFile(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return Array.IndexOf(SupportedExtensions, ext) >= 0;
    }

    /// <summary>
    /// Decodes image bytes into a detached bitmap. Dimensions are inspected before the full
    /// image is decoded, and the returned bitmap does not depend on the input buffer's lifetime.
    /// </summary>
    public static Bitmap LoadBitmap(byte[] imageBytes)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        ValidateEncodedSize(imageBytes.LongLength, "image data");
        using var stream = new SKMemoryStream(imageBytes);
        using var codec = SKCodec.Create(stream)
            ?? throw new InvalidDataException("Couldn't read image data.");
        ValidateDimensions(codec.Info.Width, codec.Info.Height, "image data");

        var outputInfo = new SKImageInfo(
            codec.Info.Width,
            codec.Info.Height,
            SKColorType.Bgra8888,
            SKAlphaType.Unpremul);
        using var skBitmap = new SKBitmap(outputInfo);
        SKCodecResult decodeResult = codec.GetPixels(
            outputInfo,
            skBitmap.GetPixels(),
            skBitmap.RowBytes,
            new SKCodecOptions());
        if (decodeResult != SKCodecResult.Success)
            throw new InvalidDataException($"Couldn't decode image data ({decodeResult}).");

        return ToBitmap(skBitmap);
    }

    /// <summary>Loads any supported image format (including WebP) into a System.Drawing.Bitmap.</summary>
    public static Bitmap LoadBitmap(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        ValidateEncodedSize(stream.Length, path);

        using var buffer = new MemoryStream(stream.CanSeek ? (int)stream.Length : 0);
        byte[] chunk = new byte[81920];
        long totalBytes = 0;
        while (true)
        {
            int read = stream.Read(chunk, 0, chunk.Length);
            if (read == 0) break;
            totalBytes += read;
            ValidateEncodedSize(totalBytes, path);
            buffer.Write(chunk, 0, read);
        }

        return LoadBitmap(buffer.ToArray());
    }

    private static void ValidateEncodedSize(long size, string source)
    {
        if (size > MaxAssetImageBytes)
            throw new InvalidDataException(
                $"Image '{source}' is {size:N0} bytes, exceeding the {MaxAssetImageBytes:N0}-byte safety limit.");
    }

    private static Bitmap ToBitmap(SKBitmap skBitmap)
    {
        if (skBitmap.ColorType != SKColorType.Bgra8888 ||
            skBitmap.AlphaType != SKAlphaType.Unpremul)
            throw new InvalidDataException("The decoded image did not use the expected BGRA pixel layout.");

        var bitmap = new Bitmap(skBitmap.Width, skBitmap.Height, PixelFormat.Format32bppArgb);
        try
        {
            var rect = new Rectangle(0, 0, skBitmap.Width, skBitmap.Height);
            var bitmapData = bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int rowLength = checked(skBitmap.Width * 4);
                byte[] rowBuffer = new byte[rowLength];
                IntPtr sourcePixels = skBitmap.GetPixels();
                if (sourcePixels == IntPtr.Zero)
                    throw new InvalidDataException("The decoded image has no pixel buffer.");

                for (int y = 0; y < skBitmap.Height; y++)
                {
                    IntPtr sourceRow = IntPtr.Add(sourcePixels, y * skBitmap.RowBytes);
                    IntPtr destinationRow = IntPtr.Add(bitmapData.Scan0, y * bitmapData.Stride);
                    Marshal.Copy(sourceRow, rowBuffer, 0, rowLength);
                    Marshal.Copy(rowBuffer, 0, destinationRow, rowLength);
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
    /// aspect ratio, then centers it on a transparent canvas of exactly that size.
    /// </summary>
    public static Bitmap ResizeToFit(Bitmap source, int targetWidth, int targetHeight)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (targetWidth <= 0) throw new ArgumentOutOfRangeException(nameof(targetWidth));
        if (targetHeight <= 0) throw new ArgumentOutOfRangeException(nameof(targetHeight));

        double scale = Math.Min((double)targetWidth / source.Width, (double)targetHeight / source.Height);
        int newWidth = Math.Max(1, (int)Math.Round(source.Width * scale));
        int newHeight = Math.Max(1, (int)Math.Round(source.Height * scale));

        var result = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(result);
            graphics.Clear(Color.Transparent);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.SmoothingMode = SmoothingMode.HighQuality;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            int x = (targetWidth - newWidth) / 2;
            int y = (targetHeight - newHeight) / 2;
            graphics.DrawImage(source, x, y, newWidth, newHeight);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }
}
