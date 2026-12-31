using System.Buffers.Binary;

namespace AuroraAssetTool.AssetFormat;

/// <summary>
/// One of the 25 fixed image slots in an Asset file. Index in the array corresponds
/// directly to the bit position of its AssetType in AssetHeader.AssetTypesFlag
/// (0=Icon, 1=Banner, 2=Boxart, 3=Slot, 4=Background, 5..24=Screenshot1..20).
/// </summary>
public sealed class AssetPackEntry
{
    public const int EntrySize = 0x40; // 64 bytes: 0x14 header fields + 52-byte texture header

    public AssetType Type { get; set; }

    /// <summary>Original 64-byte slot record, retained so unmodeled Aurora fields survive round-trips.</summary>
    internal byte[]? PreservedRawEntry { get; set; }

    public bool HasImage { get; set; }
    public uint ImageDataIndex { get; set; }
    public uint ImageDataLength { get; set; }

    public TextureEndian Endian { get; set; } = TextureEndian.Endian8In16;
    public TextureFormat Format { get; set; } = TextureFormat.Bc3;

    /// <summary>Fetch constant dword 3 swizzle bits selecting X, Y, Z, W in that order.</summary>
    public const uint IdentitySwizzle = 0x0D10;

    /// <summary>Red and blue swapped: the swizzle of an A8R8G8B8 texture.</summary>
    public const uint BgraSwizzle = 0x0C14;

    public uint Swizzle { get; set; } = IdentitySwizzle;

    public int Width { get; set; }
    public int Height { get; set; }

    /// <summary>
    /// Row pitch, in 32-texel units, describing how far apart each row of this texture is in
    /// the stored data - NOT necessarily width rounded up, though it usually will be. Populated
    /// from the file's own header on Read() (so re-saving a loaded file preserves whatever
    /// value it actually had), or set explicitly by AssetFile.ReplaceImage() for a freshly
    /// replaced image. Write() falls back to ComputePitch(Width) only if this is still 0 (i.e.
    /// nothing has set it yet).
    /// </summary>
    public uint Pitch { get; set; }

    /// <summary>
    /// Reads one AssetPackEntry starting at the given absolute offset within the header bytes.
    /// </summary>
    public static AssetPackEntry Read(BinaryReader reader, AssetType type, long entryOffset)
    {
        reader.BaseStream.Position = entryOffset;
        byte[] rawEntry = reader.ReadBytes(EntrySize);
        if (rawEntry.Length != EntrySize)
            throw new EndOfStreamException($"Asset entry at offset {entryOffset} is truncated.");

        using var entryStream = new MemoryStream(rawEntry, writable: false);
        using var entryReader = new BinaryReader(entryStream);

        uint imageDataIndex = entryReader.ReadUInt32BE();
        uint imageDataLength = entryReader.ReadUInt32BE();
        entryReader.ReadUInt32BE(); // extendedInfo is retained in PreservedRawEntry

        entryReader.ReadUInt32BE(); // common (always 3)
        uint referenceCount = entryReader.ReadUInt32BE();
        entryReader.ReadUInt32BE(); // fence
        entryReader.ReadUInt32BE(); // readFence
        entryReader.ReadUInt32BE(); // identifier
        entryReader.ReadUInt32BE(); // baseFlush
        entryReader.ReadUInt32BE(); // mipFlush

        uint constant0 = entryReader.ReadUInt32BE();
        uint constant1 = entryReader.ReadUInt32BE();
        uint constant2 = entryReader.ReadUInt32BE();
        uint constant3 = entryReader.ReadUInt32BE(); // filtering/swizzle
        entryReader.ReadUInt32BE(); // constant4
        entryReader.ReadUInt32BE(); // constant5

        var endian = (TextureEndian)((constant1 & 0x000000C0) >> 6);
        var format = (TextureFormat)(constant1 & 0x0000003F);
        bool stacked = (constant1 & 0x00000400) != 0;
        uint pitch = (constant0 >> 22) & 0x1FF;

        int width = 0, height = 0;
        if (!stacked)
        {
            height = (int)((constant2 & 0x03FFE000) >> 13) + 1;
            width = (int)(constant2 & 0x00001FFF) + 1;
        }

        return new AssetPackEntry
        {
            Type = type,
            PreservedRawEntry = rawEntry,
            HasImage = referenceCount != 0,
            ImageDataIndex = imageDataIndex,
            ImageDataLength = imageDataLength,
            Endian = endian,
            Format = format,
            Swizzle = constant3 & 0x1FFE,
            Width = width,
            Height = height,
            Pitch = pitch,
        };
    }

    /// <summary>
    /// The row pitch, in 32-texel units, that the GPU will use to stride between rows of this
    /// texture: ceil(width / 32). Public/static so AssetFile can pad/crop the actual stored
    /// pixel bytes to match (Width * 32 texels) when encoding and decoding - the header's
    /// declared pitch and the on-disk row layout must always agree.
    /// </summary>
    public static int ComputePitch(int width) => (Math.Max(1, width) + 31) / 32;

    /// <summary>
    /// Writes this entry's 64-byte record at the given absolute offset within the header bytes.
    /// </summary>
    public void Write(BinaryWriter writer, long entryOffset)
    {
        if (PreservedRawEntry is { Length: EntrySize } originalEntry)
        {
            byte[] rawEntry = (byte[])originalEntry.Clone();
            BinaryPrimitives.WriteUInt32BigEndian(rawEntry.AsSpan(0, 4), ImageDataIndex);
            BinaryPrimitives.WriteUInt32BigEndian(rawEntry.AsSpan(4, 4), ImageDataLength);
            writer.BaseStream.Position = entryOffset;
            writer.Write(rawEntry);
            return;
        }

        writer.BaseStream.Position = entryOffset;
        writer.WriteUInt32BE(ImageDataIndex);
        writer.WriteUInt32BE(ImageDataLength);
        writer.WriteUInt32BE(0u); // extendedInfo - 0 for newly created entries

        writer.WriteUInt32BE(3u); // common
        writer.WriteUInt32BE(HasImage ? 1u : 0u); // referenceCount
        writer.WriteUInt32BE(0u); // fence
        writer.WriteUInt32BE(0u); // readFence
        writer.WriteUInt32BE(0u); // identifier
        writer.WriteUInt32BE(0xFFFF0000u); // baseFlush
        writer.WriteUInt32BE(0xFFFF0000u); // mipFlush

        // pitch = ceil(width / 32). The GPU addresses row N of a texture at
        // rowIndex * pitch * 32 texels, so pitch has to be able to cover a FULL row - it can
        // only round up, never down. A plain/floor division (Width / 32) produces a pitch
        // *smaller* than the actual row whenever Width isn't already a multiple of 32 (900,
        // our cover width, isn't) - that's not a rounding nitpick, it's a stride shorter than
        // one real row of pixels, which can't be right. Every row after the first then starts
        // reading at the wrong offset, and the error compounds going down the image - that's
        // exactly the diagonal shearing/streaking that was seen.
        // Declaring a wider pitch alone isn't sufficient, though: the bytes actually stored
        // for this image must also be padded out to this same pitch*32-texel row width, or the
        // two still won't agree. See AssetFile.ComputeStorageStride, which both ReplaceImage
        // and GetImage use to keep the two in sync.
        // Prefer whatever pitch is already on this entry (read from the file, or set explicitly
        // by ReplaceImage for a fresh replacement) over recomputing one - see the Pitch property
        // doc for why guessing instead of using the real/intended value causes corruption.
        uint pitch = Pitch != 0 ? Pitch : (uint)ComputePitch(Width);
        // fetchConstantType (bits 0-1) MUST be 2 ("this is a texture fetch constant") - this
        // was previously left as 0, which likely made the hardware treat the whole descriptor
        // as invalid/garbage. This was the other real bug behind the corrupted cover art.
        uint constant0 = ((pitch << 22) & 0x7FC00000) | 2u; // tiled=0, fetchConstantType=2
        writer.WriteUInt32BE(constant0);

        uint constant1 = ((uint)Endian << 6) | ((uint)Format & 0x3F);
        // stacked=0, dimension handled via constant5 below (2D)
        writer.WriteUInt32BE(constant1);

        // GPUTextureSize2D: height/width stored as (value - 1)
        uint heightField = (uint)Math.Max(0, Height - 1) & 0x1FFF;
        uint widthField = (uint)Math.Max(0, Width - 1) & 0x1FFF;
        uint constant2 = (heightField << 13) | widthField;
        writer.WriteUInt32BE(constant2);

        // constant3: filtering = 0, plus the channel swizzle
        writer.WriteUInt32BE(Swizzle);

        writer.WriteUInt32BE(0u); // constant4
        // constant5: dimension=1 (2D), packedMips=1 per spec defaults
        uint constant5 = (1u << 11) | (1u << 9);
        writer.WriteUInt32BE(constant5);
    }
}
