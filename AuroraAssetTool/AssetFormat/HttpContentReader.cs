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
    public const int MaxOriginalXboxMetadataBytes = 128 * 1024 * 1024;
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

        TimeSpan effectiveTimeout = timeout ?? DefaultReadTimeout;
        if (effectiveTimeout <= TimeSpan.Zero && effectiveTimeout != Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(nameof(timeout));

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (effectiveTimeout != Timeout.InfiniteTimeSpan)
            timeoutSource.CancelAfter(effectiveTimeout);
        CancellationToken readToken = timeoutSource.Token;

        await using var source = await content.ReadAsStreamAsync(readToken);
        byte[] buffer = new byte[81920];
        long total = 0;

        while (true)
        {
            int read = await source.ReadAsync(buffer.AsMemory(), readToken);
            if (read == 0)
                break;

            if (total + read > maxBytes)
                throw new InvalidDataException($"HTTP response exceeded the {maxBytes}-byte size limit.");

            await destination.WriteAsync(buffer.AsMemory(0, read), readToken);
            total += read;
        }

        return total;
    }
}
