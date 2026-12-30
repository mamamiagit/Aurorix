using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace AuroraAssetTool.AssetFormat;

internal sealed class ArtworkNetworkOperation
{
    private const long MaxLogBytes = 5 * 1024 * 1024;
    private static readonly SemaphoreSlim LogWriteGate = new(1, 1);
    private readonly ConcurrentQueue<DiagnosticEvent> _events = new();
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private readonly DateTimeOffset _startedAtUtc = DateTimeOffset.UtcNow;
    private readonly string _logPath;
    private int _completed;
    private int _requests;
    private int _responses;
    private int _failures;
    private int _retries;
    private int _timeouts;
    private int _httpStatusFailures;
    private int _cacheHits;
    private int _cacheMisses;
    private int _localArtworkCacheHits;
    private readonly ConcurrentDictionary<string, ProviderMetrics> _providerMetrics =
        new(StringComparer.OrdinalIgnoreCase);

    private ProviderMetrics GetProviderMetrics(string provider) =>
        _providerMetrics.GetOrAdd(provider, _ => new ProviderMetrics());

    internal ArtworkNetworkOperation(
        string? titleId,
        string workflow,
        string? logPath = null,
        string? startEvent = null)
    {
        TitleId = titleId ?? string.Empty;
        Workflow = workflow;
        Id = Guid.NewGuid().ToString("N");
        _logPath = logPath ?? ArtworkNetworkDiagnostics.DefaultLogPath;
        Record(
            startEvent ?? "ArtworkProviderOperationStarted",
            new
            {
                titleId = TitleId,
                workflow = Workflow,
                source = startEvent is null ? "provider-operation" : "WinForms"
            });
    }

    internal string Id { get; }
    internal string TitleId { get; }
    internal string Workflow { get; }

    internal void Record(string name, object? details = null) =>
        _events.Enqueue(new DiagnosticEvent(DateTimeOffset.UtcNow, _elapsed.Elapsed.TotalMilliseconds, name, details));

    internal void RecordQueueWait(string provider, Uri? uri, double elapsedMs)
    {
        ProviderMetrics metrics = GetProviderMetrics(provider);
        Interlocked.Increment(ref metrics.QueuedRequests);
        Interlocked.Add(ref metrics.QueueTimeMicroseconds, (long)Math.Max(0, elapsedMs * 1000));
        Record("ProviderRequestQueued", new
        {
            provider,
            endpoint = ArtworkNetworkDiagnostics.SanitizeEndpoint(uri),
            queueWaitMilliseconds = elapsedMs
        });
    }

    internal void RequestStarted(string provider, Uri? uri, int attempt)
    {
        ProviderMetrics metrics = GetProviderMetrics(provider);
        Interlocked.Increment(ref _requests);
        Interlocked.Increment(ref metrics.Requests);
        if (attempt > 1)
        {
            Interlocked.Increment(ref _retries);
            Interlocked.Increment(ref metrics.Retries);
        }
        Record("ProviderRequestStarted", new
        {
            provider,
            endpoint = ArtworkNetworkDiagnostics.SanitizeEndpoint(uri),
            attempt
        });
    }

    internal void ResponseReceived(
        string provider, Uri? uri, int attempt, DateTimeOffset startedUtc,
        double elapsedMs, System.Net.HttpStatusCode status, long? bytes)
    {
        ProviderMetrics metrics = GetProviderMetrics(provider);
        Interlocked.Increment(ref _responses);
        Interlocked.Increment(ref metrics.Responses);
        Interlocked.Add(ref metrics.ResponseTimeMicroseconds, (long)Math.Max(0, elapsedMs * 1000));
        if (bytes is long contentLength && contentLength > 0)
            Interlocked.Add(ref metrics.DeclaredResponseBytes, contentLength);
        if ((int)status is < 200 or >= 400)
        {
            Interlocked.Increment(ref _httpStatusFailures);
            Interlocked.Increment(ref metrics.HttpStatusFailures);
        }
        Record("ProviderResponseReceived", new
        {
            provider,
            endpoint = ArtworkNetworkDiagnostics.SanitizeEndpoint(uri),
            attempt,
            requestStartedAtUtc = startedUtc,
            responseReceivedAtUtc = DateTimeOffset.UtcNow,
            durationMilliseconds = elapsedMs,
            statusCode = (int)status,
            status = status.ToString(),
            responseBytes = bytes
        });
    }

    internal void RequestFailed(
        string provider, Uri? uri, int attempt, DateTimeOffset startedUtc,
        double elapsedMs, Exception exception)
    {
        ProviderMetrics metrics = GetProviderMetrics(provider);
        Interlocked.Increment(ref _failures);
        Interlocked.Increment(ref metrics.TransportFailures);
        if (exception is OperationCanceledException)
        {
            Interlocked.Increment(ref _timeouts);
            Interlocked.Increment(ref metrics.TimeoutsOrCancellations);
        }
        Record("ProviderRequestFailed", new
        {
            provider,
            endpoint = ArtworkNetworkDiagnostics.SanitizeEndpoint(uri),
            attempt,
            requestStartedAtUtc = startedUtc,
            failedAtUtc = DateTimeOffset.UtcNow,
            durationMilliseconds = elapsedMs,
            exceptionType = exception.GetType().Name,
            failureReason = ArtworkNetworkDiagnostics.SafeFailureMessage(exception),
            innerExceptionType = exception.InnerException?.GetType().Name,
            innerFailureReason = exception.InnerException is null
                ? null
                : ArtworkNetworkDiagnostics.SafeFailureMessage(exception.InnerException),
            timeoutOrCancellation = exception is OperationCanceledException,
            connectionError = exception is HttpRequestException
        });
    }

    internal void HttpStatusFailure(string provider)
    {
        Interlocked.Increment(ref GetProviderMetrics(provider).HttpStatusFailures);
    }

    internal void RetryScheduled(string provider)
    {
        Interlocked.Increment(ref _retries);
        Interlocked.Increment(ref GetProviderMetrics(provider).Retries);
    }

    internal void BodyDownloadCompleted(string provider, double elapsedMs, long bytes)
    {
        ProviderMetrics metrics = GetProviderMetrics(provider);
        Interlocked.Increment(ref metrics.BodyDownloads);
        Interlocked.Add(ref metrics.BodyTimeMicroseconds, (long)Math.Max(0, elapsedMs * 1000));
        Interlocked.Add(ref metrics.DownloadedBodyBytes, Math.Max(0, bytes));
    }

    internal void BodyDownloadFailed(string provider, double elapsedMs, Exception exception)
    {
        ProviderMetrics metrics = GetProviderMetrics(provider);
        Interlocked.Increment(ref metrics.BodyDownloadFailures);
        Interlocked.Add(ref metrics.BodyTimeMicroseconds, (long)Math.Max(0, elapsedMs * 1000));
        if (exception is OperationCanceledException)
        {
            Interlocked.Increment(ref metrics.TimeoutsOrCancellations);
            Interlocked.Increment(ref _timeouts);
        }
    }

    internal void CacheHit(string provider, string key, string cacheType = "memory")
    {
        Interlocked.Increment(ref _cacheHits);
        Interlocked.Increment(ref GetProviderMetrics(provider).CacheHits);
        Record("ArtworkCacheHit", new { provider, cacheType, cacheKey = key });
    }

    internal void CacheMiss(string provider, string key, string cacheType = "memory")
    {
        Interlocked.Increment(ref _cacheMisses);
        Interlocked.Increment(ref GetProviderMetrics(provider).CacheMisses);
        Record("ArtworkCacheMiss", new { provider, cacheType, cacheKey = key });
    }

    internal void LocalArtworkCacheHit(string assetType)
    {
        Interlocked.Increment(ref _localArtworkCacheHits);
        Record("ArtworkLocalCacheHit", new { assetType });
    }

    internal async Task CompleteAsync(string outcome)
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0) return;
        _elapsed.Stop();
        DiagnosticEvent[] events = _events.ToArray();
        var summary = new
        {
            operationId = Id,
            titleId = TitleId,
            workflow = Workflow,
            startedAtUtc = _startedAtUtc,
            completedAtUtc = DateTimeOffset.UtcNow,
            totalElapsedMilliseconds = _elapsed.Elapsed.TotalMilliseconds,
            outcome,
            requestAttempts = Volatile.Read(ref _requests),
            responses = Volatile.Read(ref _responses),
            transportFailures = Volatile.Read(ref _failures),
            httpStatusFailures = Volatile.Read(ref _httpStatusFailures),
            cacheHits = Volatile.Read(ref _cacheHits),
            cacheMisses = Volatile.Read(ref _cacheMisses),
            localArtworkCacheHits = Volatile.Read(ref _localArtworkCacheHits),
            retries = Volatile.Read(ref _retries),
            timeoutsOrCancellations = Volatile.Read(ref _timeouts),
            providers = _providerMetrics
                .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .Select(entry => entry.Value.CreateSummary(entry.Key))
                .ToArray(),
            logFile = _logPath
        };

        try
        {
            // Multiple artwork operations can finish at the same time. Serialize the
            // rotation and append so one diagnostic file cannot reject or interleave writes.
            await LogWriteGate.WaitAsync();
            try
            {
                string? directory = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                if (File.Exists(_logPath) && new FileInfo(_logPath).Length >= MaxLogBytes)
                    File.Move(_logPath, _logPath + ".1", overwrite: true);

                await using var stream = new FileStream(
                    _logPath, FileMode.Append, FileAccess.Write, FileShare.Read,
                    16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using var writer = new StreamWriter(stream);
                foreach (DiagnosticEvent entry in events.OrderBy(item => item.TimestampUtc))
                {
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        operationId = Id,
                        titleId = TitleId,
                        timestampUtc = entry.TimestampUtc,
                        elapsedMilliseconds = entry.ElapsedMilliseconds,
                        eventName = entry.Name,
                        details = entry.Details
                    }));
                }
                await writer.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    operationId = Id,
                    titleId = TitleId,
                    timestampUtc = DateTimeOffset.UtcNow,
                    elapsedMilliseconds = _elapsed.Elapsed.TotalMilliseconds,
                    eventName = "ArtworkOperationCompleted",
                    details = summary
                }));
                await writer.FlushAsync();
            }
            finally
            {
                LogWriteGate.Release();
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine("Aurorix network diagnostics could not be written: " + exception.Message);
        }
    }

    private sealed class ProviderMetrics
    {
        internal int Requests;
        internal int Responses;
        internal int TransportFailures;
        internal int HttpStatusFailures;
        internal int Retries;
        internal int TimeoutsOrCancellations;
        internal int BodyDownloads;
        internal int BodyDownloadFailures;
        internal int CacheHits;
        internal int CacheMisses;
        internal int QueuedRequests;
        internal long QueueTimeMicroseconds;
        internal long ResponseTimeMicroseconds;
        internal long BodyTimeMicroseconds;
        internal long DeclaredResponseBytes;
        internal long DownloadedBodyBytes;

        internal object CreateSummary(string provider)
        {
            int responses = Volatile.Read(ref Responses);
            int bodyDownloads = Volatile.Read(ref BodyDownloads) +
                Volatile.Read(ref BodyDownloadFailures);
            long responseMicroseconds = Volatile.Read(ref ResponseTimeMicroseconds);
            long bodyMicroseconds = Volatile.Read(ref BodyTimeMicroseconds);
            return new
            {
                provider,
                requests = Volatile.Read(ref Requests),
                responses,
                transportFailures = Volatile.Read(ref TransportFailures),
                httpStatusFailures = Volatile.Read(ref HttpStatusFailures),
                retries = Volatile.Read(ref Retries),
                timeoutsOrCancellations = Volatile.Read(ref TimeoutsOrCancellations),
                bodyDownloads = Volatile.Read(ref BodyDownloads),
                bodyDownloadFailures = Volatile.Read(ref BodyDownloadFailures),
                cacheHits = Volatile.Read(ref CacheHits),
                cacheMisses = Volatile.Read(ref CacheMisses),
                queuedRequests = Volatile.Read(ref QueuedRequests),
                averageQueueWaitMilliseconds = Volatile.Read(ref QueuedRequests) == 0
                    ? 0
                    : Volatile.Read(ref QueueTimeMicroseconds) / 1000.0 / Volatile.Read(ref QueuedRequests),
                totalQueueWaitMilliseconds = Volatile.Read(ref QueueTimeMicroseconds) / 1000.0,
                averageResponseMilliseconds = responses == 0
                    ? 0
                    : responseMicroseconds / 1000.0 / responses,
                averageBodyDownloadMilliseconds = bodyDownloads == 0
                    ? 0
                    : bodyMicroseconds / 1000.0 / bodyDownloads,
                declaredResponseBytes = Volatile.Read(ref DeclaredResponseBytes),
                downloadedBodyBytes = Volatile.Read(ref DownloadedBodyBytes)
            };
        }
    }

    private sealed record DiagnosticEvent(
        DateTimeOffset TimestampUtc, double ElapsedMilliseconds, string Name, object? Details);
}

internal static class ArtworkNetworkDiagnostics
{
    private static readonly AsyncLocal<ArtworkNetworkOperation?> AmbientOperation = new();

    internal static string DefaultLogPath
    {
        get
        {
            // UI automation runs the application as a separate process and supplies an
            // isolated diagnostics path so timing assertions never depend on the runner's
            // shell/profile folder configuration.
            string? testOverride = Environment.GetEnvironmentVariable(
                "AURORIX_UI_TEST_NETWORK_DIAGNOSTICS_PATH");
            if (!string.IsNullOrWhiteSpace(testOverride))
                return Path.GetFullPath(testOverride);

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AuroraAssetTool", "Logs", "artwork-network.log");
        }
    }

    internal static ArtworkNetworkOperation? Current => AmbientOperation.Value;

    internal static ArtworkNetworkOperationScope Begin(
        string? titleId,
        string? logPath = null,
        string workflow = "DownloadAllArtwork",
        string? startEvent = null)
    {
        ArtworkNetworkOperation? previous = AmbientOperation.Value;
        var operation = new ArtworkNetworkOperation(titleId, workflow, logPath, startEvent);
        AmbientOperation.Value = operation;
        return new ArtworkNetworkOperationScope(operation, previous);
    }

    internal static void SetCurrent(ArtworkNetworkOperation? operation) => AmbientOperation.Value = operation;

    internal static async Task<byte[]> ReadResponseBytesAsync(
        string provider,
        Uri? uri,
        HttpContent content,
        long maxBytes,
        CancellationToken cancellationToken,
        string purpose)
    {
        ArtworkNetworkOperation? operation = Current;
        Stopwatch timer = Stopwatch.StartNew();
        operation?.Record("ProviderBodyDownloadStarted", new
        {
            provider,
            endpoint = ArtworkNetworkDiagnostics.SanitizeEndpoint(uri),
            purpose,
            contentLength = content.Headers.ContentLength
        });

        try
        {
            if (maxBytes <= 0 || maxBytes > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(maxBytes), "Response byte limits must fit the supported reader size.");

            byte[] bytes = await HttpContentReader.ReadLimitedAsync(
                content, checked((int)maxBytes), cancellationToken);
            timer.Stop();
            operation?.BodyDownloadCompleted(provider, timer.Elapsed.TotalMilliseconds, bytes.LongLength);
            operation?.Record("ProviderBodyDownloadCompleted", new
            {
                provider,
                endpoint = ArtworkNetworkDiagnostics.SanitizeEndpoint(uri),
                purpose,
                durationMilliseconds = timer.Elapsed.TotalMilliseconds,
                responseBytes = bytes.LongLength,
                contentLength = content.Headers.ContentLength
            });
            return bytes;
        }
        catch (Exception exception)
        {
            timer.Stop();
            operation?.BodyDownloadFailed(provider, timer.Elapsed.TotalMilliseconds, exception);
            operation?.Record("ProviderBodyDownloadFailed", new
            {
                provider,
                endpoint = ArtworkNetworkDiagnostics.SanitizeEndpoint(uri),
                purpose,
                durationMilliseconds = timer.Elapsed.TotalMilliseconds,
                exceptionType = exception.GetType().Name,
                failureReason = SafeFailureMessage(exception),
                innerExceptionType = exception.InnerException?.GetType().Name,
                innerFailureReason = exception.InnerException is null
                    ? null
                    : SafeFailureMessage(exception.InnerException),
                timeoutOrCancellation = exception is OperationCanceledException
            });
            throw;
        }
    }

    internal static string SanitizeEndpoint(Uri? uri)
    {
        if (uri is null) return "(unknown endpoint)";
        try
        {
            var builder = new UriBuilder(uri)
            {
                UserName = string.Empty,
                Password = string.Empty,
                Query = string.Empty,
                Fragment = string.Empty
            };
            return builder.Uri.GetLeftPart(UriPartial.Path);
        }
        catch
        {
            return "(unavailable endpoint)";
        }
    }

    internal static string SafeFailureMessage(Exception exception)
    {
        string message = SafeFailureText(exception.Message);
        return string.IsNullOrWhiteSpace(message) ? exception.GetType().Name : message;
    }

    internal static string SafeFailureText(string? value)
    {
        string message = value ?? string.Empty;
        if (string.IsNullOrWhiteSpace(message))
            return string.Empty;

        // Never persist URL query strings from exception or provider status messages.
        int queryIndex = message.IndexOf('?');
        if (queryIndex >= 0)
        {
            int end = message.IndexOfAny(new[] { ' ', '\r', '\n', '"', '\'' }, queryIndex);
            message = end >= 0
                ? message[..queryIndex] + "?[redacted]" + message[end..]
                : message[..queryIndex] + "?[redacted]";
        }

        return message.Length > 500 ? message[..500] : message;
    }
}

internal sealed class ArtworkNetworkOperationScope : IDisposable
{
    private readonly ArtworkNetworkOperation? _previous;
    private bool _disposed;

    internal ArtworkNetworkOperationScope(ArtworkNetworkOperation operation, ArtworkNetworkOperation? previous)
    {
        Operation = operation;
        _previous = previous;
        Operation.Record("ArtworkOperationInitialized");
    }

    internal ArtworkNetworkOperation Operation { get; }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ArtworkNetworkDiagnostics.SetCurrent(_previous);
    }
}