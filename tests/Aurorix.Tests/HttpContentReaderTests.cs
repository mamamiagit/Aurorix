using AuroraAssetTool.AssetFormat;
using Xunit;

namespace Aurorix.Tests;

public sealed class HttpContentReaderTests
{
    [Fact]
    public async Task ReadLimitedAsync_AcceptsContentAtTheLimit()
    {
        using var content = new ByteArrayContent(new byte[] { 1, 2, 3, 4 });

        byte[] result = await HttpContentReader.ReadLimitedAsync(content, 4);

        Assert.Equal(new byte[] { 1, 2, 3, 4 }, result);
    }

    [Fact]
    public async Task ReadLimitedAsync_RejectsDeclaredOversizedContentBeforeReading()
    {
        using var content = new ByteArrayContent(new byte[9]);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpContentReader.ReadLimitedAsync(content, 8));
    }

    [Fact]
    public async Task ReadLimitedAsync_RejectsOversizedStreamingContentWithoutLength()
    {
        using var content = new StreamContent(new NonSeekableReadStream(new byte[9]));
        Assert.Null(content.Headers.ContentLength);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpContentReader.ReadLimitedAsync(content, 8));
    }

    [Fact]
    public async Task ReadLimitedAsync_HandlesShortReads()
    {
        using var content = new StreamContent(new NonSeekableReadStream(new byte[] { 1, 2, 3, 4, 5 }));
        Assert.Null(content.Headers.ContentLength);

        byte[] result = await HttpContentReader.ReadLimitedAsync(content, 5);

        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, result);
    }

    [Fact]
    public async Task CopyLimitedAsync_DoesNotWriteBytesBeyondTheLimit()
    {
        using var content = new StreamContent(new NonSeekableReadStream(new byte[10]));
        using var destination = new MemoryStream();

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            HttpContentReader.CopyLimitedAsync(content, destination, 8));

        Assert.Equal(8, destination.Length);
    }

    [Fact]
    public async Task ReadLimitedAsync_TimesOutWhenTheResponseBodyStopsProducingBytes()
    {
        using var content = new StreamContent(new StallingReadStream());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            HttpContentReader.ReadLimitedAsync(
                content,
                8,
                timeout: TimeSpan.FromMilliseconds(50)));
    }

    private sealed class StallingReadStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private sealed class NonSeekableReadStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) =>
            _inner.Read(buffer, offset, Math.Min(count, 2));

        public override int Read(Span<byte> buffer) =>
            _inner.Read(buffer[..Math.Min(buffer.Length, 2)]);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(buffer[..Math.Min(buffer.Length, 2)], cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
