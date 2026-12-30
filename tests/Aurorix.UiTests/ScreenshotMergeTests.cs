using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Threading;
using AuroraAssetTool.AssetFormat;
using AuroraAssetTool.Forms;
using Xunit;

namespace Aurorix.UiTests;

public sealed class ScreenshotMergeTests
{
    [Fact]
    public void ScreenshotPreparationAndMergeSkipDuplicatesAcrossProviderResultsAndExistingSlots()
    {
        byte[] first = CreatePng(Color.FromArgb(255, 220, 80, 40));
        byte[] duplicate = CreatePng(Color.FromArgb(255, 220, 80, 40));
        byte[] unique = CreatePng(Color.FromArgb(255, 40, 190, 90));

        MethodInfo prepareMethod = typeof(MainForm).GetMethod(
            "PrepareScreenshotImages",
            BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("Screenshot preparation method was not found.");

        object prepared = prepareMethod.Invoke(
            null,
            new object?[] { new[] { first, duplicate, unique }, false, null, CancellationToken.None })
            ?? throw new InvalidOperationException("Screenshot preparation returned no result.");

        Type preparedType = prepared.GetType();
        Assert.Equal(2, GetProperty<int>(preparedType, prepared, "Count"));
        Assert.Equal(1, GetProperty<int>(preparedType, prepared, "DuplicateImages"));
        Assert.Equal(0, GetProperty<int>(preparedType, prepared, "InvalidImages"));

        AssetFile preparedAsset = GetProperty<AssetFile>(preparedType, prepared, "Asset");
        object fingerprints = GetPropertyObject(preparedType, prepared, "Fingerprints");

        AssetFile existing = AssetFile.CreateNew();
        using (Bitmap existingImage = ImageIO.LoadBitmap(first))
            existing.ReplaceImage(AssetType.Screenshot1, existingImage, useCompression: false);

        MethodInfo mergeMethod = typeof(MainForm).GetMethod(
            "AppendPreparedScreenshotImages",
            BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("Screenshot merge method was not found.");

        object merge = mergeMethod.Invoke(
            null,
            new[] { existing, preparedAsset, fingerprints })
            ?? throw new InvalidOperationException("Screenshot merge returned no result.");

        Type mergeType = merge.GetType();
        Assert.Equal(2, GetProperty<int>(mergeType, merge, "TotalCount"));
        Assert.Equal(1, GetProperty<int>(mergeType, merge, "AddedCount"));
        Assert.Equal(1, GetProperty<int>(mergeType, merge, "DuplicateCount"));
        Assert.True(existing.HasImage(AssetType.Screenshot1));
        Assert.True(existing.HasImage(AssetType.Screenshot2));
        Assert.False(existing.HasImage(AssetType.Screenshot3));
    }

    private static T GetProperty<T>(Type type, object instance, string name) =>
        (T)GetPropertyObject(type, instance, name);

    private static object GetPropertyObject(Type type, object instance, string name) =>
        type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(instance)
        ?? throw new InvalidOperationException($"Property '{name}' was not found or returned null.");

    private static byte[] CreatePng(Color color)
    {
        using var bitmap = new Bitmap(8, 8, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.Clear(color);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}
