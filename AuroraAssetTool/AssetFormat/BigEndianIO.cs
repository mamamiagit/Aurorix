namespace AuroraAssetTool.AssetFormat;

/// <summary>
/// The Xbox 360 is a big-endian PowerPC machine, so every multi-byte field in a .asset file's
/// header is stored big-endian - the opposite of .NET's default BinaryReader/BinaryWriter
/// (which assume little-endian, matching Windows' x86/x64 byte order). These helpers read and
/// write big-endian values explicitly so the header round-trips correctly on a Windows PC.
/// </summary>
public static class BigEndianIO
{
    public static uint ReadUInt32BE(this BinaryReader reader)
    {
        Span<byte> bytes = stackalloc byte[4];
        int offset = 0;
        while (offset < bytes.Length)
        {
            int read = reader.Read(bytes[offset..]);
            if (read == 0)
                throw new EndOfStreamException("Expected 4 bytes for a big-endian uint32.");
            offset += read;
        }
        return (uint)((bytes[0] << 24) | (bytes[1] << 16) | (bytes[2] << 8) | bytes[3]);
    }

    public static void WriteUInt32BE(this BinaryWriter writer, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        bytes[0] = (byte)(value >> 24);
        bytes[1] = (byte)(value >> 16);
        bytes[2] = (byte)(value >> 8);
        bytes[3] = (byte)value;
        writer.Write(bytes);
    }
}
