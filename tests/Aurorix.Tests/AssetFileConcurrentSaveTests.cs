using System.Drawing;
using System.Drawing.Imaging;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace Aurorix.Tests;

public sealed class AssetFileConcurrentSaveTests
{
    [Fact]
    public async Task ConcurrentSavesToSameDestinationUseIndependentTemporaryFiles()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"aurorix-concurrent-save-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "GC12345678.asset");
        try
        {
            var assets = new List<AssetFile>();
            var expectedColors = new List<Color>();
            foreach (Color color in new[] { Color.Red, Color.Green, Color.Blue, Color.Gold })
            {
                var asset = AssetFile.CreateNew();
                using var bitmap = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
                using (Graphics graphics = Graphics.FromImage(bitmap))
                    graphics.Clear(color);
                asset.ReplaceImage(AssetType.Boxart, bitmap, useCompression: false);
                assets.Add(asset);
                expectedColors.Add(color);
            }

            await Task.WhenAll(assets.Select(asset => Task.Run(() => asset.Save(path))));

            var saved = AssetFile.Load(path);
            Assert.True(saved.HasImage(AssetType.Boxart));
            using Bitmap? image = saved.GetImage(AssetType.Boxart);
            Assert.NotNull(image);
            Assert.Contains(expectedColors, color => color.ToArgb() == image!.GetPixel(16, 16).ToArgb());
            Assert.Empty(Directory.GetFiles(directory, ".GC12345678.asset.*.tmp"));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
