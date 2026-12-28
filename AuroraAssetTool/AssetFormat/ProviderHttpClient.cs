using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace AuroraAssetTool.AssetFormat;

internal static class ProviderHttpClient
{
    internal static readonly HttpRequestOptionsKey<string> ProviderNameOption =
        new("Aurorix.ProviderName");

    internal static HttpClient Create(
        string providerName,
        TimeSpan timeout,
        HttpMessageHandler? innerHandler = null,
        bool useProxy = true,
        bool enableRetries = true)
    {
        HttpMessageHandler transport = innerHandler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = useProxy,
            AutomaticDecompression = DecompressionMethods.GZip |
                DecompressionMethods.Deflate |
                DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(8),
            MaxConnectionsPerServer = 8,
            ResponseDrainTimeout = TimeSpan.FromSeconds(2)
        };

        var diagnostics = new ProviderDiagnosticsHandler(
            providerName,
            enableRetries: enableRetries && innerHandler is null)
        {
            InnerHandler = transport
        };
        return new HttpClient(diagnostics, disposeHandler: true) { Timeout = timeout };
    }
}

internal sealed class ProviderDiagnosticsHandler : DelegatingHandler
{
    private const int MaxConcurrentRequestsPerProvider = 8;
    private readonly SemaphoreSlim _requestGate = new(MaxConcurrentRequestsPerProvider, MaxConcurrentRequestsPerProvider);
    private readonly string _providerName;
    private readonly bool _enableRetries;

    internal ProviderDiagnosticsHandler(
        string providerName,
        bool enableRetries = true,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<int, int>? jitterMilliseconds = null)
    {
        _providerName = providerName;
        _enableRetries = enableRetries;
        DelayAsync = delay ?? ((duration, token) => Task.Delay(duration, token));
        JitterMilliseconds = jitterMilliseconds ?? (_ => Random.Shared.Next(50, 201));
    }

    internal Func<TimeSpan, CancellationToken, Task> DelayAsync { get; }
    internal Func<int, int> JitterMilliseconds { get; }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        bool retrySafe = request.Method == HttpMethod.Get || request.Method == HttpMethod.Head;
        int maxAttempts = _enableRetries && retrySafe ? 2 : 1;
        string providerName =
            request.Options.TryGetValue(ProviderHttpClient.ProviderNameOption, out string? overrideProvider) &&
            !string.IsNullOrWhiteSpace(overrideProvider)
                ? overrideProvider
                : _providerName;

        // MaxConnectionsPerServer bounds transport connections, but HTTP/2 can multiplex
        // many streams over one connection. This request gate enforces a real per-client
        // concurrency ceiling, and the queue time records the time the request spent waiting
        // for an available provider slot before the HTTP request actually began.
        Stopwatch queueTimer = Stopwatch.StartNew();
        ArtworkNetworkOperation? queuedOperation = ArtworkNetworkDiagnostics.Current;
        try
        {
            await _requestGate.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            queueTimer.Stop();
            queuedOperation?.Record("ProviderRequestQueueCancelled", new
            {
                provider = providerName,
                endpoint = ArtworkNetworkDiagnostics.SanitizeEndpoint(request.RequestUri),
                queueWaitMilliseconds = queueTimer.Elapsed.TotalMilliseconds
            });
            throw;
        }

        queueTimer.Stop();
        queuedOperation?.RecordQueueWait(
            providerName,
            request.RequestUri,
            queueTimer.Elapsed.TotalMilliseconds);

        bool requestGateHeld = true;
        try
        {
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            // Retried GET/HEAD requests are cloned so each attempt has a fresh request.
            // Non-idempotent requests are sent unchanged, including their body and content headers.
            HttpRequestMessage? clone = retrySafe ? CloneRequest(request) : null;
            HttpRequestMessage attemptRequest = clone ?? request;
            DateTimeOffset startedAtUtc = DateTimeOffset.UtcNow;
            Stopwatch timer = Stopwatch.StartNew();
            ArtworkNetworkOperation? operation = ArtworkNetworkDiagnostics.Current;
            operation?.RequestStarted(providerName, attemptRequest.RequestUri, attempt);

            try
            {
                HttpResponseMessage response = await base.SendAsync(attemptRequest, cancellationToken);
                timer.Stop();
                operation?.ResponseReceived(
                    providerName,
                    response.RequestMessage?.RequestUri ?? attemptRequest.RequestUri,
                    attempt,
                    startedAtUtc,
                    timer.Elapsed.TotalMilliseconds,
                    response.StatusCode,
                    response.Content.Headers.ContentLength);

                if ((int)response.StatusCode is >= 300 and < 400)
                {
                    operation?.Record("ProviderRedirectReceived", new
                    {
                        provider = providerName,
                        endpoint = ArtworkNetworkDiagnostics.SanitizeEndpoint(attemptRequest.RequestUri),
                        statusCode = (int)response.StatusCode,
                        status = response.StatusCode.ToString(),
                        attempt
                    });
                }
                else if ((int)response.StatusCode is < 200 or >= 400)
                {
                    operation?.Record("ProviderHttpStatusFailure", new
                    {
                        provider = providerName,
                        endpoint = ArtworkNetworkDiagnostics.SanitizeEndpoint(attemptRequest.RequestUri),
                        statusCode = (int)response.StatusCode,
                        status = response.StatusCode.ToString(),
                        retryAfter = response.Headers.RetryAfter?.ToString(),
                        attempt
                    });
                }

                if (attempt < maxAttempts && IsTransientStatus(response.StatusCode))
                {
                    TimeSpan? retryDelay = GetRetryDelay(response, attempt);
                    if (retryDelay is TimeSpan delay)
                    {
                        operation?.Record("ProviderRetryScheduled", new
                        {
                            provider = providerName,
                            endpoint = ArtworkNetworkDiagnostics.SanitizeEndpoint(attemptRequest.RequestUri),
                            attempt,
                            nextAttempt = attempt + 1,
                            trigger = "http-status",
                            statusCode = (int)response.StatusCode,
                            retryAfter = response.Headers.RetryAfter?.ToString(),
                            delayMilliseconds = delay.TotalMilliseconds
                        });
                        response.Dispose();
                        clone?.Dispose();

                        // A backoff wait is not an active provider request. Release the
                        // concurrency slot so unrelated artwork requests can use it.
                        _requestGate.Release();
                        requestGateHeld = false;
                        await DelayAsync(delay, cancellationToken);
                        await _requestGate.WaitAsync(cancellationToken);
                        requestGateHeld = true;
                        continue;
                    }
                }
                clone?.Dispose();
                return response;
            }
            catch (Exception exception) when (
                attempt < maxAttempts &&
                !cancellationToken.IsCancellationRequested &&
                (exception is HttpRequestException or IOException) &&
                !IsConnectionRefused(exception))
            {
                timer.Stop();
                operation?.RequestFailed(
                    providerName, attemptRequest.RequestUri, attempt,
                    startedAtUtc, timer.Elapsed.TotalMilliseconds, exception);
                TimeSpan retryDelay = GetBackoff(attempt);
                operation?.Record("ProviderRetryScheduled", new
                {
                    provider = providerName,
                    endpoint = ArtworkNetworkDiagnostics.SanitizeEndpoint(attemptRequest.RequestUri),
                    attempt,
                    nextAttempt = attempt + 1,
                    trigger = "transport-failure",
                    failureReason = ArtworkNetworkDiagnostics.SafeFailureMessage(exception),
                    delayMilliseconds = retryDelay.TotalMilliseconds
                });
                clone?.Dispose();

                // Do not let a failing provider occupy a concurrency slot while waiting
                // for retry backoff. Other requests should continue through the provider.
                _requestGate.Release();
                requestGateHeld = false;
                await DelayAsync(retryDelay, cancellationToken);
                await _requestGate.WaitAsync(cancellationToken);
                requestGateHeld = true;
            }
            catch (Exception exception)
            {
                timer.Stop();
                operation?.RequestFailed(
                    providerName, attemptRequest.RequestUri, attempt,
                    startedAtUtc, timer.Elapsed.TotalMilliseconds, exception);
                clone?.Dispose();
                throw;
            }
        }
        throw new InvalidOperationException("The provider HTTP retry loop ended without a response.");
        }
        finally
        {
            if (requestGateHeld)
                _requestGate.Release();
        }
    }

    private TimeSpan? GetRetryDelay(HttpResponseMessage response, int attempt)
    {
        if (response.Headers.RetryAfter is { } retryAfter)
        {
            TimeSpan? requested = retryAfter.Delta;
            if (requested is null && retryAfter.Date is DateTimeOffset retryDate)
                requested = retryDate - DateTimeOffset.UtcNow;
            if (requested is TimeSpan delay)
            {
                if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
                return delay <= TimeSpan.FromSeconds(30) ? delay : null;
            }
        }
        return GetBackoff(attempt);
    }

    private TimeSpan GetBackoff(int attempt)
    {
        double baseMilliseconds = Math.Min(2_000, 200 * Math.Pow(2, attempt - 1));
        int jitter = Math.Clamp(JitterMilliseconds(attempt), 0, 1_000);
        return TimeSpan.FromMilliseconds(baseMilliseconds + jitter);
    }

    private static bool IsConnectionRefused(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
                return true;
        }

        return false;
    }

    private static bool IsTransientStatus(HttpStatusCode status) =>
        (int)status is 408 or 425 or 429 or 500 or 502 or 503 or 504;

    private static HttpRequestMessage CloneRequest(HttpRequestMessage source)
    {
        var clone = new HttpRequestMessage(source.Method, source.RequestUri)
        {
            Version = source.Version,
            VersionPolicy = source.VersionPolicy
        };
        foreach (var header in source.Headers)
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        foreach (var option in source.Options)
            clone.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
        return clone;
    }
}