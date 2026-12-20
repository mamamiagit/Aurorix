namespace AuroraAssetTool.AssetFormat;

/// <summary>
/// Bitflag values identifying which image slot a given AssetPackEntry represents.
/// Matches Aurora's AssetType enum (see aurora-0.7b.2r1655-assets developer docs).
/// </summary>
[Flags]
public enum AssetType : uint
{
    None = 0,
    Icon = 0x00000001,
    Banner = 0x00000002,
    Boxart = 0x00000004,
    Slot = 0x00000008,
    Background = 0x00000010,
    Screenshot1 = 0x00000020,
    Screenshot2 = 0x00000040,
    Screenshot3 = 0x00000080,
    Screenshot4 = 0x00000100,
    Screenshot5 = 0x00000200,
    Screenshot6 = 0x00000400,
    Screenshot7 = 0x00000800,
    Screenshot8 = 0x00001000,
    Screenshot9 = 0x00002000,
    Screenshot10 = 0x00004000,
    Screenshot11 = 0x00008000,
    Screenshot12 = 0x00010000,
    Screenshot13 = 0x00020000,
    Screenshot14 = 0x00040000,
    Screenshot15 = 0x00080000,
    Screenshot16 = 0x00100000,
    Screenshot17 = 0x00200000,
    Screenshot18 = 0x00400000,
    Screenshot19 = 0x00800000,
    Screenshot20 = 0x01000000,
}

/// <summary>
/// Byte-swap mode applied to the raw texture bytes. Aurora-authored assets use ENDIAN_8_IN_16.
/// </summary>
public enum TextureEndian : uint
{
    None = 0,
    Endian8In16 = 1,
    Endian8In32 = 2,
    Endian16In32 = 3,
}

/// <summary>
/// Pixel format of the image data. Only the two documented values are modeled here;
/// Aurora-authored assets use Bc3.
/// </summary>
public enum TextureFormat : uint
{
    Rgba8 = 0x06,
    Bc3 = 0x14,
}

public static class AssetTypeExtensions
{
    /// <summary>True if this AssetType represents one of the 20 screenshot slots.</summary>
    public static bool IsScreenshot(this AssetType type) =>
        type >= AssetType.Screenshot1 && type <= AssetType.Screenshot20;
}
