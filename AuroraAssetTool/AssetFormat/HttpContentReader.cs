using System.IO;

namespace AuroraAssetTool.AssetFormat;

/// <summary>
/// Reads HTTP content with an explicit byte limit. This prevents a remote endpoint from
/// exhausting memory or disk by returning an unexpectedly large body.
/// </summary>
public static class HttpContentReader
{
    public const int MaxJsonResponseBytes = 4 * 1024 * 1024;
    public const int MaxArtworkResponseBytes = 32 * 1024 * 1024;
    public const int MaxOriginalXboxMetadataBytes = 64 * 1024 * 1024;
    public const int MaxTokenResponseBytes = 64 * 1024;
    public static readonly TimeSpan DefaultReadTimeout = TimeSpan.FromMinutes(2);

    public static async Task<byte[]> ReadLimitedAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        using var output = new MemoryStream();
        await CopyLimitedAsync(content, output, maxBytes, cancellationToken, timeout);
        return output.ToArray();
    }

    public static async Task<long> CopyLimitedAsync(
        HttpContent content,
        Stream destination,
        int maxBytes,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        if (content.Headers.ContentLength is long contentLength && contentLength > maxBytes)
            throw new InvalidDataException($"HTTP response exceeded the {maxBytes}-byte size limit.");

        using var timeoutSource = new CancellationTokenSource(timeout ?? DefaultReadTimeout);
        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, timeoutSource.Token);
        using var limitedDestination = new LimitedWriteStream(destination, maxBytes);
        await content.CopyToAsync(limitedDestination, linkedSource.Token);
        return limitedDestination.BytesWritten;
    }

    private sealed class LimitedWriteStream(Stream destination, long maxBytes) : Stream
    {
        public long BytesWritten { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => BytesWritten;

        public override long Position
        {
            get => BytesWritten;
            set => throw new NotSupportedException();
        }

        public override void Flush() => destination.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) =>
            destination.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) =>
            throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            EnsureWithinLimit(count);
            destination.Write(buffer, offset, count);
            BytesWritten += count;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            EnsureWithinLimit(buffer.Length);
            destination.Write(buffer);
            BytesWritten += buffer.Length;
        }

        public override Task WriteAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            EnsureWithinLimit(buffer.Length);
            await destination.WriteAsync(buffer, cancellationToken);
            BytesWritten += buffer.Length;
        }

        private void EnsureWithinLimit(int count)
        {
            if (count < 0 || BytesWritten > maxBytes - count)
                throw new InvalidDataException($"HTTP response exceeded the {maxBytes}-byte size limit.");
        }
    }

    public static async Task<long> CopyStreamLimitedAsync(
        Stream source,
        Stream destination,
        long maxBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        byte[] buffer = new byte[81920];
        long total = 0;

        while (true)
        {
            int read = await source.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0)
                break;

            if (total + read > maxBytes)
                throw new InvalidDataException($"HTTP response exceeded the {maxBytes}-byte size limit.");

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            total += read;
        }

        return total;
    }
}
