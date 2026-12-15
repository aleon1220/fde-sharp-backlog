using System.Globalization;
using System.Net;

namespace SmartBacklogAssistant.Services;

/// <summary>
/// Provides a single shared <see cref="HttpClient"/> backed by a <see cref="SocketsHttpHandler"/>
/// with bounded pooled connection lifetimes, plus consistent per-provider timeout resolution
/// and cancellation-linked timeout scopes.
/// </summary>
public static class AiHttpClientFactory
{
    public const string ProviderTimeoutEnvVar = "SBA_PROVIDER_TIMEOUT_SECONDS";
    public const string CircuitBreakerThresholdEnvVar = "SBA_CIRCUIT_BREAKER_THRESHOLD";
    public const int DefaultProviderTimeoutSeconds = 120;
    public const int MinProviderTimeoutSeconds = 1;
    public const int MaxProviderTimeoutSeconds = 3600;

    public static readonly TimeSpan DefaultPooledConnectionLifetime = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan DefaultPooledConnectionIdleTimeout = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(15);

    private static readonly Lazy<HttpClient> SharedHttpClient = new(
        () => new HttpClient(CreateSocketsHttpHandler(), disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        },
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Shared <see cref="HttpClient"/> instance backed by <see cref="SocketsHttpHandler"/>.
    /// Configured with <see cref="Timeout.InfiniteTimeSpan"/> so callers enforce per-request
    /// timeouts via linked <see cref="CancellationTokenSource"/> instances without mutating shared state.
    /// </summary>
    public static HttpClient SharedClient => SharedHttpClient.Value;

    internal static SocketsHttpHandler CreateSocketsHttpHandler(
        TimeSpan? pooledConnectionLifetime = null,
        TimeSpan? connectTimeout = null) =>
        new()
        {
            PooledConnectionLifetime = pooledConnectionLifetime ?? DefaultPooledConnectionLifetime,
            PooledConnectionIdleTimeout = DefaultPooledConnectionIdleTimeout,
            ConnectTimeout = connectTimeout ?? DefaultConnectTimeout,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        };

    public static int ParseTimeoutSecondsOrThrow(string? rawValue, string sourceLabel = "--timeout")
    {
        if (string.IsNullOrWhiteSpace(rawValue) ||
            !int.TryParse(rawValue.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) ||
            seconds < MinProviderTimeoutSeconds ||
            seconds > MaxProviderTimeoutSeconds)
        {
            throw new ArgumentException(
                $"Invalid provider timeout '{rawValue}' for '{sourceLabel}'. Expected an integer between {MinProviderTimeoutSeconds} and {MaxProviderTimeoutSeconds} seconds.");
        }

        return seconds;
    }

    public static TimeSpan ResolveEffectiveTimeout(
        int? cliTimeoutSeconds,
        int? persistedTimeoutSeconds,
        Func<string, string?>? environmentReader = null,
        TimeSpan? explicitOverride = null)
    {
        if (explicitOverride is { } overrideTimeout && overrideTimeout > TimeSpan.Zero)
        {
            return overrideTimeout;
        }

        if (cliTimeoutSeconds is { } cliSec)
        {
            if (cliSec < MinProviderTimeoutSeconds || cliSec > MaxProviderTimeoutSeconds)
            {
                throw new ArgumentException(
                    $"Invalid provider timeout '{cliSec}' for '--timeout'. Expected an integer between {MinProviderTimeoutSeconds} and {MaxProviderTimeoutSeconds} seconds.");
            }

            return TimeSpan.FromSeconds(cliSec);
        }

        var readEnv = environmentReader ?? Environment.GetEnvironmentVariable;
        var rawEnv = readEnv(ProviderTimeoutEnvVar);
        if (!string.IsNullOrWhiteSpace(rawEnv))
        {
            return TimeSpan.FromSeconds(ParseTimeoutSecondsOrThrow(rawEnv, ProviderTimeoutEnvVar));
        }

        if (persistedTimeoutSeconds is { } persistedSec)
        {
            if (persistedSec < MinProviderTimeoutSeconds || persistedSec > MaxProviderTimeoutSeconds)
            {
                throw new ArgumentException(
                    $"Invalid persisted provider timeout '{persistedSec}'. Expected an integer between {MinProviderTimeoutSeconds} and {MaxProviderTimeoutSeconds} seconds.");
            }

            return TimeSpan.FromSeconds(persistedSec);
        }

        return TimeSpan.FromSeconds(DefaultProviderTimeoutSeconds);
    }

    public static TimeSpan ResolveEffectiveTimeout(
        TimeSpan? explicitTimeout,
        Func<string, string?>? environmentReader = null) =>
        ResolveEffectiveTimeout(
            cliTimeoutSeconds: null,
            persistedTimeoutSeconds: null,
            environmentReader: environmentReader,
            explicitOverride: explicitTimeout);

    public static CancellationTokenSource CreateTimeoutLinkedTokenSource(
        CancellationToken callerToken,
        TimeSpan timeout)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
        if (timeout > TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
        {
            linked.CancelAfter(timeout);
        }

        return linked;
    }

    public static string FormatTimeout(TimeSpan timeout)
    {
        if (timeout.TotalSeconds < 1.0)
        {
            return $"{Math.Max(1, (int)Math.Round(timeout.TotalMilliseconds))}ms";
        }

        var rounded = Math.Round(timeout.TotalSeconds);
        if (Math.Abs(timeout.TotalSeconds - rounded) < 0.001)
        {
            return $"{(int)rounded}s";
        }

        return $"{timeout.TotalSeconds.ToString("0.##", CultureInfo.InvariantCulture)}s";
    }
}
