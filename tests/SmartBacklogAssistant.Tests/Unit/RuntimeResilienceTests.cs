using System.Net;
using Microsoft.Extensions.Logging;
using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;

namespace SmartBacklogAssistant.Tests.Unit;

public sealed class RuntimeResilienceTests
{
    private static readonly AiHttpResiliencePolicy ZeroDelayPolicy = new(
        maxRetries: 1,
        baseDelay: TimeSpan.Zero,
        maxRetryDelay: TimeSpan.Zero,
        sleep: _ => { },
        nextJitterSample: () => 0.0);

    private sealed class DelayingHttpMessageHandler(Action? onRequest = null) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onRequest?.Invoke();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return TestHttp.Json("{}");
        }
    }

    private sealed class CapturingLoggerFactory : ILoggerFactory
    {
        public List<(EventId EventId, LogLevel Level, string Message)> Entries { get; } = [];

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public ILogger CreateLogger(string categoryName) => new CapturingLogger<object>(Entries);

        public ILogger<T> CreateLogger<T>() => new CapturingLogger<T>(Entries);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger<T>(List<(EventId EventId, LogLevel Level, string Message)> entries) : ILogger<T>
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                lock (entries)
                {
                    entries.Add((eventId, logLevel, formatter(state, exception)));
                }
            }
        }
    }

    [Fact]
    public void AiHttpClientFactory_SharedClientIsSingletonWithInfiniteTimeoutAndPooledSocketsHandler()
    {
        var first = AiHttpClientFactory.SharedClient;
        var second = AiHttpClientFactory.SharedClient;

        Assert.Same(first, second);
        Assert.Equal(Timeout.InfiniteTimeSpan, first.Timeout);

        using var handler = AiHttpClientFactory.CreateSocketsHttpHandler();
        Assert.Equal(AiHttpClientFactory.DefaultPooledConnectionLifetime, handler.PooledConnectionLifetime);
        Assert.True(handler.PooledConnectionLifetime > TimeSpan.Zero);
        Assert.Equal(
            DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            handler.AutomaticDecompression);
    }

    [Fact]
    public void ResolveEffectiveTimeout_HonorsPrecedenceAndRejectsInvalidBounds()
    {
        Assert.Equal(
            TimeSpan.FromSeconds(7),
            AiHttpClientFactory.ResolveEffectiveTimeout(
                cliTimeoutSeconds: 45,
                persistedTimeoutSeconds: 60,
                environmentReader: key => key == AiHttpClientFactory.ProviderTimeoutEnvVar ? "30" : null,
                explicitOverride: TimeSpan.FromSeconds(7)));

        Assert.Equal(
            TimeSpan.FromSeconds(45),
            AiHttpClientFactory.ResolveEffectiveTimeout(
                cliTimeoutSeconds: 45,
                persistedTimeoutSeconds: 60,
                environmentReader: key => key == AiHttpClientFactory.ProviderTimeoutEnvVar ? "30" : null));

        Assert.Equal(
            TimeSpan.FromSeconds(30),
            AiHttpClientFactory.ResolveEffectiveTimeout(
                cliTimeoutSeconds: null,
                persistedTimeoutSeconds: 60,
                environmentReader: key => key == AiHttpClientFactory.ProviderTimeoutEnvVar ? "30" : null));

        Assert.Equal(
            TimeSpan.FromSeconds(60),
            AiHttpClientFactory.ResolveEffectiveTimeout(
                cliTimeoutSeconds: null,
                persistedTimeoutSeconds: 60,
                environmentReader: _ => null));

        Assert.Equal(
            TimeSpan.FromSeconds(AiHttpClientFactory.DefaultProviderTimeoutSeconds),
            AiHttpClientFactory.ResolveEffectiveTimeout(
                cliTimeoutSeconds: null,
                persistedTimeoutSeconds: null,
                environmentReader: _ => null));

        Assert.Throws<ArgumentException>(() => AiHttpClientFactory.ParseTimeoutSecondsOrThrow("0", "--timeout"));
        Assert.Throws<ArgumentException>(() => AiHttpClientFactory.ParseTimeoutSecondsOrThrow("-5", "--timeout"));
        Assert.Throws<ArgumentException>(() => AiHttpClientFactory.ParseTimeoutSecondsOrThrow("3601", "--timeout"));
        Assert.Throws<ArgumentException>(() => AiHttpClientFactory.ParseTimeoutSecondsOrThrow("abc", "--timeout"));
        Assert.Throws<ArgumentException>(() => AiHttpClientFactory.ResolveEffectiveTimeout(
            cliTimeoutSeconds: null,
            persistedTimeoutSeconds: null,
            environmentReader: key => key == AiHttpClientFactory.ProviderTimeoutEnvVar ? "0" : null));
    }

    [Fact]
    public void GeminiClient_DistinguishesRequestTimeoutFromCallerCancellation()
    {
        using var handler = new DelayingHttpMessageHandler();
        using var httpClient = new HttpClient(handler);
        using var loggerFactory = new CapturingLoggerFactory();
        var client = new GeminiApiClient(httpClient, logger: loggerFactory.CreateLogger<GeminiApiClient>(), resiliencePolicy: ZeroDelayPolicy);

        var timeoutEx = Assert.Throws<TimeoutException>(() =>
            client.GenerateContent("AIzaTestKey1234567890", "gemini-2.5-flash", "prompt", CancellationToken.None, TimeSpan.FromMilliseconds(40)));
        Assert.Contains("timed out", timeoutEx.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(loggerFactory.Entries, e => e.EventId.Id == 4020);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(25));
        Assert.ThrowsAny<OperationCanceledException>(() =>
            client.GenerateContent("AIzaTestKey1234567890", "gemini-2.5-flash", "prompt", cts.Token, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void OpenAiGatewayClient_DistinguishesRequestTimeoutFromCallerCancellation()
    {
        using var handler = new DelayingHttpMessageHandler();
        using var httpClient = new HttpClient(handler);
        using var loggerFactory = new CapturingLoggerFactory();
        var client = new OpenAiGatewayClient(httpClient, logger: loggerFactory.CreateLogger<OpenAiGatewayClient>(), resiliencePolicy: ZeroDelayPolicy);

        var config = OpenAiGatewayClient.ResolveConfiguration(
            environmentReader: _ => null,
            explicitApiKey: "sk-proj-testkey-12345678");

        var timeoutEx = Assert.Throws<TimeoutException>(() =>
            client.ListModelCatalog(config, CancellationToken.None, TimeSpan.FromMilliseconds(40)));
        Assert.Contains("timed out", timeoutEx.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(loggerFactory.Entries, e => e.EventId.Id == 4020);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(25));
        Assert.ThrowsAny<OperationCanceledException>(() =>
            client.ListModelCatalog(config, cts.Token, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task AnthropicVerification_DistinguishesRequestTimeoutFromCallerCancellation()
    {
        using var handler = new DelayingHttpMessageHandler();
        using var httpClient = new HttpClient(handler);
        using var loggerFactory = new CapturingLoggerFactory();
        var store = new SessionEnvironmentStore(externalReader: _ => null);
        var service = new ApiKeyManagementService(
            environmentStore: store,
            verificationHttpClient: httpClient,
            loggerFactory: loggerFactory,
            resiliencePolicy: ZeroDelayPolicy);

        var timeoutEx = await Assert.ThrowsAsync<TimeoutException>(() =>
            service.ListAnthropicModelsAsync("sk-ant-api03-testkey1234", null, CancellationToken.None, TimeSpan.FromMilliseconds(40)));
        Assert.Contains("timed out", timeoutEx.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(loggerFactory.Entries, e => e.EventId.Id == 4020);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(25));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ListAnthropicModelsAsync("sk-ant-api03-testkey1234", null, cts.Token, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void TerminalUx_RunWithSpinner_HonorsPreCancelledTokenAndSeparatesTimeoutCancelNetworkHints()
    {
        using var writer = new StringWriter();
        var color = new ConsoleColorWriter(writer, enableColor: false);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var workInvoked = false;
        Assert.Throws<OperationCanceledException>(() =>
            TerminalUx.RunWithSpinner(
                "Working...",
                () =>
                {
                    workInvoked = true;
                    return 42;
                },
                color,
                allowSpinner: true,
                cancellationToken: cts.Token));
        Assert.False(workInvoked);

        var timeoutHint = TerminalUx.ResolveActionableHint(new TimeoutException("request timed out"));
        Assert.NotNull(timeoutHint);
        Assert.Contains("--timeout", timeoutHint, StringComparison.Ordinal);
        Assert.Contains(AiHttpClientFactory.ProviderTimeoutEnvVar, timeoutHint, StringComparison.Ordinal);

        var cancelHint = TerminalUx.ResolveActionableHint(new OperationCanceledException("cancelled by user"));
        Assert.NotNull(cancelHint);
        Assert.Contains("cancelled", cancelHint, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("--timeout", cancelHint, StringComparison.Ordinal);

        var networkHint = TerminalUx.ResolveActionableHint(new HttpRequestException("connection refused"));
        Assert.NotNull(networkHint);
        Assert.Contains("--offline", networkHint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopilotStopWithFallbackAsync_InvokesForceStopOnlyWhenGracefulStopHangsOrThrows()
    {
        using var loggerFactory = new CapturingLoggerFactory();
        var logger = loggerFactory.CreateLogger("CopilotStopTests");

        var forceCalls = 0;
        await GitHubCopilotSdkGateway.StopWithFallbackAsync(
            gracefulStop: () => Task.CompletedTask,
            forceStop: () =>
            {
                forceCalls++;
                return Task.CompletedTask;
            },
            logger: logger,
            gracePeriod: TimeSpan.FromMilliseconds(50));

        Assert.Equal(0, forceCalls);
        Assert.Empty(loggerFactory.Entries);

        var hungTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await GitHubCopilotSdkGateway.StopWithFallbackAsync(
            gracefulStop: () => hungTcs.Task,
            forceStop: () =>
            {
                forceCalls++;
                return Task.CompletedTask;
            },
            logger: logger,
            gracePeriod: TimeSpan.FromMilliseconds(25));

        Assert.Equal(1, forceCalls);
        Assert.Contains(loggerFactory.Entries, e => e.EventId.Id == 4022);
        hungTcs.TrySetResult();

        await GitHubCopilotSdkGateway.StopWithFallbackAsync(
            gracefulStop: () => Task.FromException(new InvalidOperationException("stop failed")),
            forceStop: () =>
            {
                forceCalls++;
                return Task.CompletedTask;
            },
            logger: logger,
            gracePeriod: TimeSpan.FromMilliseconds(50));

        Assert.Equal(2, forceCalls);
        Assert.Equal(2, loggerFactory.Entries.Count(e => e.EventId.Id == 4022));
    }

    [Fact]
    public void BatchCircuitBreaker_TracksConsecutiveFailuresTripsAtThresholdAndValidatesTargets()
    {
        Assert.Equal(2, BatchCircuitBreaker.ResolveThreshold(_ => null));
        Assert.Equal(4, BatchCircuitBreaker.ResolveThreshold(k => k == AiHttpClientFactory.CircuitBreakerThresholdEnvVar ? "4" : null));
        Assert.Throws<ArgumentException>(() => BatchCircuitBreaker.ResolveThreshold(k => k == AiHttpClientFactory.CircuitBreakerThresholdEnvVar ? "0" : null));

        var breaker = new BatchCircuitBreaker(threshold: 2);
        Assert.False(breaker.IsOpen);
        Assert.False(breaker.RecordFailure(new TimeoutException("first timeout")));
        Assert.Equal(1, breaker.ConsecutiveFailures);
        Assert.False(breaker.IsOpen);

        breaker.RecordSuccess();
        Assert.Equal(0, breaker.ConsecutiveFailures);

        Assert.False(breaker.RecordFailure(new HttpRequestException("first transient")));
        Assert.True(breaker.RecordFailure(new TimeoutException("second transient")));
        Assert.True(breaker.IsOpen);
        Assert.Equal(2, breaker.ConsecutiveFailures);
        Assert.Equal(3, breaker.TotalFailures);

        var offline = BatchCircuitBreaker.ParseFallbackTarget("offline");
        Assert.True(offline.IsOffline);
        Assert.Null(offline.Provider);

        var openai = BatchCircuitBreaker.ParseFallbackTarget("openai");
        Assert.False(openai.IsOffline);
        Assert.Equal(AiProviderType.OpenAiGateway, openai.Provider);

        Assert.Equal(AiProviderType.GitHubCopilot, BatchCircuitBreaker.ParseFallbackTarget("copilot-sdk").Provider);
        Assert.Equal(AiProviderType.GoogleGemini, BatchCircuitBreaker.ParseFallbackTarget("gemini").Provider);
        Assert.Equal(AiProviderType.XaiGrok, BatchCircuitBreaker.ParseFallbackTarget("grok").Provider);
        Assert.Equal(AiProviderType.AzureOpenAi, BatchCircuitBreaker.ParseFallbackTarget("azure").Provider);
        Assert.Equal(AiProviderType.AnthropicClaude, BatchCircuitBreaker.ParseFallbackTarget("claude").Provider);
        Assert.Equal(AiProviderType.ManualPrompt, BatchCircuitBreaker.ParseFallbackTarget("manual").Provider);

        Assert.Throws<ArgumentException>(() => BatchCircuitBreaker.ParseFallbackTarget(null));
        Assert.Throws<ArgumentException>(() => BatchCircuitBreaker.ParseFallbackTarget("bogus-provider"));

        Assert.True(BatchCircuitBreaker.IsEligibleFailure(new TimeoutException("timed out")));
        Assert.True(BatchCircuitBreaker.IsEligibleFailure(new HttpRequestException("503")));
        Assert.True(BatchCircuitBreaker.IsEligibleFailure(new InvalidOperationException("Gemini API request failed with HTTP 429 (Too Many Requests)")));
        Assert.True(BatchCircuitBreaker.IsEligibleFailure(new InvalidOperationException("OpenAI Gateway API request failed with HTTP 503 (Service Unavailable)")));

        Assert.False(BatchCircuitBreaker.IsEligibleFailure(new OperationCanceledException()));
        Assert.False(BatchCircuitBreaker.IsEligibleFailure(new ApiKeyValidationException("bad key", "hint")));
        Assert.False(BatchCircuitBreaker.IsEligibleFailure(new EgressBlockedException(
            "secret",
            new EgressDecision(EgressAction.Block, [new EgressFinding("TestKey", 1)], InputTruncated: false))));
        Assert.False(BatchCircuitBreaker.IsEligibleFailure(new InvalidOperationException("HTTP 401 (Unauthorized)")));
        Assert.False(BatchCircuitBreaker.IsEligibleFailure(new InvalidOperationException("HTTP 403 (Forbidden)")));
        Assert.False(BatchCircuitBreaker.IsEligibleFailure(new InvalidOperationException("Gemini HTTP 400 [API_KEY_INVALID]")));
    }
}
