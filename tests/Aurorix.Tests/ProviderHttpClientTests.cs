using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using AuroraAssetTool.AssetFormat;
using Xunit;

namespace AuroraAssetTool.Tests;

public sealed class ProviderHttpClientTests
{
    [Fact]
    public async Task GetAsync_RetriesTransientServerResponseOnce()
    {
        int requests = 0;
        using var handler = CreateHandler((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(
                requests == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
        });
        using var client = new HttpClient(handler);

        using HttpResponseMessage response = await client.GetAsync("https://provider.test/artwork");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task GetAsync_DoesNotRetryPermanentNotFound()
    {
        int requests = 0;
        using var handler = CreateHandler((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using var client = new HttpClient(handler);

        using HttpResponseMessage response = await client.GetAsync("https://provider.test/missing");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task PostAsync_IsNeverRetried()
    {
        int requests = 0;
        string? receivedBody = null;
        using var handler = CreateHandler(async (request, cancellationToken) =>
        {
            requests++;
            receivedBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        using var client = new HttpClient(handler);

        using HttpResponseMessage response = await client.PostAsync(
            "https://provider.test/query",
            new StringContent("query"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, requests);
        Assert.Equal("query", receivedBody);
    }

    [Fact]
    public async Task ConcurrentGets_AreBoundedToEightRequestsPerProvider()
    {
        int active = 0;
        int maximumActive = 0;
        var handler = new ProviderDiagnosticsHandler(
            "Concurrency fixture",
            delay: (_, _) => Task.CompletedTask,
            jitterMilliseconds: _ => 0)
        {
            InnerHandler = new DelegateHandler(async (_, cancellationToken) =>
            {
                int current = Interlocked.Increment(ref active);
                int seen;
                do
                {
                    seen = Volatile.Read(ref maximumActive);
                    if (current <= seen)
                        break;
                }
                while (Interlocked.CompareExchange(ref maximumActive, current, seen) != seen);

                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(30), cancellationToken);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            })
        };
        using var client = new HttpClient(handler);

        HttpResponseMessage[] responses = await Task.WhenAll(
            Enumerable.Range(0, 20)
                .Select(_ => client.GetAsync("https://provider.test/concurrency")));

        Assert.All(responses, response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            response.Dispose();
        });
        Assert.Equal(8, maximumActive);
        Assert.Equal(0, active);
    }

    [Fact]
    public async Task GetAsync_HonorsRetryAfterHeader()
    {
        int requests = 0;
        TimeSpan? observedDelay = null;
        var handler = new ProviderDiagnosticsHandler(
            "Retry-After fixture",
            delay: (delay, _) =>
            {
                observedDelay = delay;
                return Task.CompletedTask;
            },
            jitterMilliseconds: _ => 0)
        {
            InnerHandler = new DelegateHandler((_, _) =>
            {
                requests++;
                var response = new HttpResponseMessage(
                    requests == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK);
                if (requests == 1)
                    response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
                        TimeSpan.FromSeconds(2));
                return Task.FromResult(response);
            })
        };
        using var client = new HttpClient(handler);

        using HttpResponseMessage response = await client.GetAsync("https://provider.test/rate-limited");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, requests);
        Assert.Equal(TimeSpan.FromSeconds(2), observedDelay);
    }

    [Fact]
    public async Task GetAsync_DoesNotRetryBeforeLongRetryAfterExpires()
    {
        int requests = 0;
        var handler = new ProviderDiagnosticsHandler(
            "Long Retry-After fixture",
            delay: (_, _) => throw new InvalidOperationException("Long Retry-After must not be shortened."),
            jitterMilliseconds: _ => 0)
        {
            InnerHandler = new DelegateHandler((_, _) =>
            {
                requests++;
                var response = new HttpResponseMessage(
                    requests == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK);
                if (requests == 1)
                    response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
                        TimeSpan.FromSeconds(60));
                return Task.FromResult(response);
            })
        };
        using var client = new HttpClient(handler);

        using HttpResponseMessage response = await client.GetAsync("https://provider.test/long-retry-after");

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task GetAsync_RetriesOneTransientConnectionError()
    {
        int requests = 0;
        var handler = new ProviderDiagnosticsHandler(
            "Connection fixture",
            delay: (_, _) => Task.CompletedTask,
            jitterMilliseconds: _ => 0)
        {
            InnerHandler = new DelegateHandler((_, _) =>
            {
                requests++;
                if (requests == 1)
                    throw new HttpRequestException("Temporary connection reset.");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            })
        };
        using var client = new HttpClient(handler);

        using HttpResponseMessage response = await client.GetAsync("https://provider.test/connect");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task GetAsync_DoesNotRetryConnectionRefused()
    {
        int requests = 0;
        var handler = new ProviderDiagnosticsHandler(
            "Connection refused fixture",
            delay: (_, _) => Task.CompletedTask,
            jitterMilliseconds: _ => 0)
        {
            InnerHandler = new DelegateHandler((_, _) =>
            {
                requests++;
                return Task.FromException<HttpResponseMessage>(
                    new HttpRequestException(
                        "Connection refused.",
                        new SocketException((int)SocketError.ConnectionRefused)));
            })
        };
        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetAsync("https://provider.test/refused"));

        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task ProviderRequestGateLimitsConcurrentRequestsToEight()
    {
        int active = 0;
        int maximumActive = 0;
        var handler = new ProviderDiagnosticsHandler(
            "Concurrency fixture",
            enableRetries: false)
        {
            InnerHandler = new DelegateHandler(async (_, cancellationToken) =>
            {
                int current = Interlocked.Increment(ref active);
                int seen;
                do
                {
                    seen = Volatile.Read(ref maximumActive);
                    if (current <= seen)
                        break;
                }
                while (Interlocked.CompareExchange(ref maximumActive, current, seen) != seen);

                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(30), cancellationToken);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            })
        };
        using var client = new HttpClient(handler);

        HttpResponseMessage[] responses = await Task.WhenAll(
            Enumerable.Range(0, 24).Select(_ => client.GetAsync("https://provider.test/concurrency")));

        Assert.All(responses, response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            response.Dispose();
        });
        Assert.InRange(maximumActive, 2, 8);
        Assert.Equal(0, active);
    }

    [Fact]
    public async Task RetryBackoffDoesNotOccupyProviderConcurrencySlots()
    {
        int firstAttemptCount = 0;
        int backoffCount = 0;
        var allBackoffsEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBackoffs = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new ProviderDiagnosticsHandler(
            "Retry slot fixture",
            delay: async (_, cancellationToken) =>
            {
                if (Interlocked.Increment(ref backoffCount) == 8)
                    allBackoffsEntered.TrySetResult();
                await releaseBackoffs.Task.WaitAsync(cancellationToken);
            },
            jitterMilliseconds: _ => 0)
        {
            InnerHandler = new DelegateHandler((_, _) =>
            {
                int attempt = Interlocked.Increment(ref firstAttemptCount);
                return Task.FromResult(new HttpResponseMessage(
                    attempt <= 8 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
            })
        };
        using var client = new HttpClient(handler);

        Task<HttpResponseMessage>[] retryingRequests = Enumerable.Range(0, 8)
            .Select(_ => client.GetAsync("https://provider.test/retry-slot"))
            .ToArray();

        await allBackoffsEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using HttpResponseMessage unrelatedResponse = await client.GetAsync(
            "https://provider.test/unrelated").WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(HttpStatusCode.OK, unrelatedResponse.StatusCode);

        releaseBackoffs.TrySetResult();
        HttpResponseMessage[] responses = await Task.WhenAll(retryingRequests);
        Assert.All(responses, response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            response.Dispose();
        });
    }

    [Fact]
    public async Task CallerCancellationStopsAnOutstandingRequestWithoutRetry()
    {
        int requests = 0;
        var handler = new ProviderDiagnosticsHandler(
            "Cancellation fixture",
            delay: (_, _) => Task.CompletedTask,
            jitterMilliseconds: _ => 0)
        {
            InnerHandler = new DelegateHandler(async (_, cancellationToken) =>
            {
                Interlocked.Increment(ref requests);
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK);
            })
        };
        using var client = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            using HttpResponseMessage _ = await client.GetAsync(
                "https://provider.test/slow",
                cancellation.Token);
        });

        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task RedirectResponsesAreLoggedSeparatelyFromProviderFailures()
    {
        string directory = Path.Combine(Path.GetTempPath(), "AurorixNetworkTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string logPath = Path.Combine(directory, "artwork-network.log");

        try
        {
            using ArtworkNetworkOperationScope scope =
                ArtworkNetworkDiagnostics.Begin("4D530004", logPath, workflow: "GetArtCovers");
            var handler = new ProviderDiagnosticsHandler(
                "Redirect fixture",
                delay: (_, _) => Task.CompletedTask,
                jitterMilliseconds: _ => 0)
            {
                InnerHandler = new DelegateHandler((_, _) =>
                {
                    var response = new HttpResponseMessage(HttpStatusCode.Found);
                    response.Headers.Location = new Uri("https://provider.test/final-image");
                    return Task.FromResult(response);
                })
            };
            using var client = new HttpClient(handler);

            using HttpResponseMessage response = await client.GetAsync("https://provider.test/redirect");
            Assert.Equal(HttpStatusCode.Found, response.StatusCode);
            await scope.Operation.CompleteAsync("redirect fixture completed");

            string log = await File.ReadAllTextAsync(logPath);
            Assert.Contains("ProviderRedirectReceived", log);
            Assert.DoesNotContain("ProviderHttpStatusFailure", log);
            Assert.Contains("\"httpStatusFailures\":0", log);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task DiagnosticsRecordRetryTriggerAndActualBackoffDuration()
    {
        string directory = Path.Combine(Path.GetTempPath(), "AurorixNetworkTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string logPath = Path.Combine(directory, "artwork-network.log");
        int requests = 0;

        try
        {
            using ArtworkNetworkOperationScope scope =
                ArtworkNetworkDiagnostics.Begin("4D530004", logPath, workflow: "GetArtCovers");
            var handler = new ProviderDiagnosticsHandler(
                "Retry timing fixture",
                delay: (_, _) => Task.CompletedTask,
                jitterMilliseconds: _ => 0)
            {
                InnerHandler = new DelegateHandler((_, _) =>
                {
                    requests++;
                    return Task.FromResult(new HttpResponseMessage(
                        requests == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
                })
            };
            using var client = new HttpClient(handler);

            using HttpResponseMessage response = await client.GetAsync("https://provider.test/retry");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await scope.Operation.CompleteAsync("retry fixture completed");

            string log = await File.ReadAllTextAsync(logPath);
            Assert.Contains("ProviderRetryScheduled", log);
            Assert.Contains("http-status", log);
            Assert.Contains("delayMilliseconds", log);
            Assert.Contains("\"retries\":1", log);
            Assert.Equal(2, requests);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task ConcurrentOperationsCanAppendToOneDiagnosticLogWithoutLosingEvents()
    {
        string directory = Path.Combine(Path.GetTempPath(), "AurorixNetworkTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string logPath = Path.Combine(directory, "artwork-network.log");

        try
        {
            async Task FinishOperationAsync(string titleId)
            {
                using ArtworkNetworkOperationScope scope =
                    ArtworkNetworkDiagnostics.Begin(titleId, logPath, workflow: "GetArtCovers");
                scope.Operation.Record("ParallelDiagnosticFixture", new { titleId });
                await scope.Operation.CompleteAsync("parallel fixture completed");
            }

            await Task.WhenAll(
                FinishOperationAsync("4D530004"),
                FinishOperationAsync("4D5307E6"));

            string[] logLines = await File.ReadAllLinesAsync(logPath);
            // Each operation writes its clicked/started event, initialized event, fixture
            // event, and completion summary.
            Assert.Equal(8, logLines.Length);
            Assert.All(logLines, line => Assert.True(
                System.Text.Json.JsonDocument.Parse(line).RootElement.TryGetProperty("operationId", out _)));
            Assert.Equal(2, logLines.Count(line => line.Contains("ArtworkOperationCompleted", StringComparison.Ordinal)));
            Assert.Equal(2, logLines.Count(line => line.Contains("ParallelDiagnosticFixture", StringComparison.Ordinal)));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task BeginningAnIntegrationSmokeDoesNotPretendAWinFormsButtonWasClicked()
    {
        string directory = Path.Combine(Path.GetTempPath(), "AurorixNetworkTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string logPath = Path.Combine(directory, "artwork-network.log");

        try
        {
            using ArtworkNetworkOperationScope scope =
                ArtworkNetworkDiagnostics.Begin("5343080B", logPath, workflow: "GetArtCovers");
            await scope.Operation.CompleteAsync("smoke fixture completed");

            string log = await File.ReadAllTextAsync(logPath);
            Assert.Contains("ArtworkProviderOperationStarted", log);
            Assert.DoesNotContain("GetArtCoversClicked", log);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task DiagnosticsCaptureProviderTimingAndRemoveEndpointSecrets()
    {
        string directory = Path.Combine(Path.GetTempPath(), "AurorixNetworkTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string logPath = Path.Combine(directory, "artwork-network.log");

        try
        {
            using ArtworkNetworkOperationScope scope =
                ArtworkNetworkDiagnostics.Begin(
                    "4D530004",
                    logPath,
                    workflow: "GetArtCovers",
                    startEvent: "GetArtCoversClicked");
            var handler = new ProviderDiagnosticsHandler(
                "Sanitization fixture",
                delay: (_, _) => Task.CompletedTask,
                jitterMilliseconds: _ => 0)
            {
                InnerHandler = new DelegateHandler((_, _) =>
                    Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(new byte[] { 1, 2, 3 })
                    }))
            };
            using var client = new HttpClient(handler);

            using HttpResponseMessage response = await client.GetAsync(
                "https://provider.test/artwork?api_key=secret-value");
            byte[] bodyBytes = await ArtworkNetworkDiagnostics.ReadResponseBytesAsync(
                "Sanitization fixture",
                response.RequestMessage?.RequestUri,
                response.Content,
                maxBytes: 1024,
                CancellationToken.None,
                "fixture artwork body");
            Assert.Equal(new byte[] { 1, 2, 3 }, bodyBytes);
            await scope.Operation.CompleteAsync("test completed");

            string log = await File.ReadAllTextAsync(logPath);
            Assert.Contains("GetArtCoversClicked", log);
            Assert.Contains("ProviderRequestStarted", log);
            Assert.Contains("ProviderResponseReceived", log);
            Assert.Contains("ProviderBodyDownloadStarted", log);
            Assert.Contains("ProviderBodyDownloadCompleted", log);
            Assert.Contains("averageQueueWaitMilliseconds", log);
            Assert.Contains("totalQueueWaitMilliseconds", log);
            Assert.Contains("averageResponseMilliseconds", log);
            Assert.Contains("averageBodyDownloadMilliseconds", log);
            Assert.Contains("downloadedBodyBytes", log);
            Assert.Contains("ArtworkOperationCompleted", log);
            Assert.Contains("Sanitization fixture", log);
            Assert.DoesNotContain("secret-value", log);
            Assert.Contains("totalElapsedMilliseconds", log);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static ProviderDiagnosticsHandler CreateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) =>
        new(
            "HTTP fixture",
            delay: (_, _) => Task.CompletedTask,
            jitterMilliseconds: _ => 0)
        {
            InnerHandler = new DelegateHandler(responder)
        };

    private sealed class DelegateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }
}