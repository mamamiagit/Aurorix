namespace AuroraAssetTool.AssetFormat;

public static class ArtworkSaveStatus
{
    public static string Format(string slotName, int savedCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slotName);
        if (savedCount < 0)
            throw new ArgumentOutOfRangeException(nameof(savedCount));

        if (savedCount == 0)
            return $"No matching GameData folders were saved. {slotName} was not written.";
        if (savedCount > 1)
            return $"{slotName} saved to {savedCount} matching folders.";
        return $"{slotName} saved.";
    }
}
