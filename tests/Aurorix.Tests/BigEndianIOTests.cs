using System.Buffers.Binary;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class BigEndianIOTests
{
    [Fact]
    public void ReadUInt32BE_HandlesStreamsThatReturnPartialReads()
    {
        using var stream = new ShortReadStream(new byte[] { 0x12, 0x34, 0x56, 0x78 });
        using var reader = new BinaryReader(stream);

        Assert.Equal(0x12345678u, reader.ReadUInt32BE());
    }

    [Fact]
    public void ReadUInt32BE_ThrowsWhenStreamEndsBeforeFourBytes()
    {
        using var stream = new ShortReadStream(new byte[] { 0x12, 0x34, 0x56 });
        using var reader = new BinaryReader(stream);

        Assert.Throws<EndOfStreamException>(() => reader.ReadUInt32BE());
    }

    private sealed class ShortReadStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes);

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) =>
            _inner.Read(buffer, offset, Math.Min(count, 1));
        public override int Read(Span<byte> buffer) =>
            _inner.Read(buffer[..Math.Min(buffer.Length, 1)]);
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
