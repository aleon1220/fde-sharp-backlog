using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;

namespace SmartBacklogAssistant.Services;

public readonly record struct AiHttpResponseSnapshot(
    HttpStatusCode StatusCode,
    string ReasonPhrase,
    string Body,
    TimeSpan? RetryAfter,
    string? ETag = null)
{
    public int StatusCodeValue => (int)StatusCode;

    public bool IsSuccessStatusCode => (int)StatusCode is >= 200 and <= 299;
}

/// <summary>
/// Shared bounded exponential backoff with jitter and Retry-After support
/// for direct HTTP AI provider calls, failing fast on permanent quota errors.
/// </summary>
public sealed class AiHttpResiliencePolicy
{
    public const int DefaultMaxRetries = 3;
    public static readonly TimeSpan DefaultBaseDelay = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan DefaultMaxRetryDelay = TimeSpan.FromSeconds(15);

    public static AiHttpResiliencePolicy Default { get; } = new();

    private readonly Action<TimeSpan>? _customSleep;
    private readonly Func<TimeSpan, CancellationToken, Task>? _delayAsync;
    private readonly Func<double> _nextJitterSample;
    private readonly Func<DateTimeOffset> _utcNow;

    public AiHttpResiliencePolicy(
        int maxRetries = DefaultMaxRetries,
        TimeSpan? baseDelay = null,
        TimeSpan? maxRetryDelay = null,
        Action<TimeSpan>? sleep = null,
        Func<double>? nextJitterSample = null,
        Func<DateTimeOffset>? utcNow = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        if (maxRetries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRetries), "Max retries must be non-negative.");
        }

        MaxRetries = maxRetries;
        BaseDelay = baseDelay ?? DefaultBaseDelay;
        MaxRetryDelay = maxRetryDelay ?? DefaultMaxRetryDelay;
        _customSleep = sleep;
        _delayAsync = delayAsync;
        _nextJitterSample = nextJitterSample ?? (() => Random.Shared.NextDouble());
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public int MaxRetries { get; }

    public TimeSpan BaseDelay { get; }

    public TimeSpan MaxRetryDelay { get; }

    public static bool IsPermanentQuotaOrBillingError(string? responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return false;
        }

        return responseBody.Contains("insufficient_quota", StringComparison.OrdinalIgnoreCase)
               || responseBody.Contains("billing_hard_limit_reached", StringComparison.OrdinalIgnoreCase)
               || responseBody.Contains("hard_limit_reached", StringComparison.OrdinalIgnoreCase)
               || responseBody.Contains("check your plan and billing details", StringComparison.OrdinalIgnoreCase)
               || responseBody.Contains("credit balance is too low", StringComparison.OrdinalIgnoreCase)
               || responseBody.Contains("account_deactivated", StringComparison.OrdinalIgnoreCase)
               || responseBody.Contains("quota_limit_zero", StringComparison.OrdinalIgnoreCase)
               || responseBody.Contains("limit: 0", StringComparison.OrdinalIgnoreCase)
               || responseBody.Contains("\"limit\":0", StringComparison.OrdinalIgnoreCase)
               || responseBody.Contains("\"limit\": 0", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsTransientStatusCode(HttpStatusCode statusCode, string? responseBody)
    {
        var code = (int)statusCode;
        if (code is 408 or 500 or 502 or 503 or 504 or 529)
        {
            return true;
        }

        if (code == 429)
        {
            return !IsPermanentQuotaOrBillingError(responseBody);
        }

        return false;
    }

    public static TimeSpan? TryGetRetryAfterDelay(HttpResponseHeaders? headers, DateTimeOffset? utcNow = null)
    {
        var retryAfter = headers?.RetryAfter;
        if (retryAfter is null)
        {
            return null;
        }

        if (retryAfter.Delta is { } delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (retryAfter.Date is { } date)
        {
            var diff = date - (utcNow ?? DateTimeOffset.UtcNow);
            return diff < TimeSpan.Zero ? TimeSpan.Zero : diff;
        }

        return null;
    }

    public TimeSpan ComputeDelay(int retryAttempt, TimeSpan? retryAfter)
    {
        if (retryAfter is { } serverDelay && serverDelay > TimeSpan.Zero)
        {
            return serverDelay <= MaxRetryDelay ? serverDelay : MaxRetryDelay;
        }

        var expMs = BaseDelay.TotalMilliseconds * Math.Pow(2, Math.Max(0, retryAttempt - 1));
        var jitterMultiplier = 0.75 + (0.5 * Math.Clamp(_nextJitterSample(), 0.0, 1.0));
        var delayMs = Math.Min(MaxRetryDelay.TotalMilliseconds, expMs * jitterMultiplier);
        return TimeSpan.FromMilliseconds(Math.Max(0, delayMs));
    }

    public AiHttpResponseSnapshot SendWithRetry(
        HttpClient httpClient,
        Func<HttpRequestMessage> requestFactory,
        string providerLabel,
        ILogger logger,
        Action<string, string>? onAttemptStart = null,
        Action<string, string, int, int, long>? onAttemptResponse = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(requestFactory);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerLabel);
        ArgumentNullException.ThrowIfNull(logger);

        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var request = requestFactory();
            var method = request.Method.Method;
            var endpoint = request.RequestUri?.AbsolutePath ?? providerLabel;
            onAttemptStart?.Invoke(method, endpoint);

            var sw = Stopwatch.StartNew();
            try
            {
                using var response = httpClient.SendAsync(request, cancellationToken).GetAwaiter().GetResult();
                var body = response.Content.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult();
                sw.Stop();

                var retryAfter = TryGetRetryAfterDelay(response.Headers, _utcNow());
                onAttemptResponse?.Invoke(method, endpoint, (int)response.StatusCode, body.Length, sw.ElapsedMilliseconds);

                if (!response.IsSuccessStatusCode &&
                    attempt < MaxRetries &&
                    IsTransientStatusCode(response.StatusCode, body) &&
                    (retryAfter is null || retryAfter.Value <= MaxRetryDelay))
                {
                    var delay = ComputeDelay(attempt + 1, retryAfter);
                    LogEvents.AiHttpRetryScheduled(
                        logger,
                        providerLabel,
                        method,
                        endpoint,
                        (int)response.StatusCode,
                        response.ReasonPhrase ?? string.Empty,
                        attempt + 1,
                        MaxRetries,
                        (long)delay.TotalMilliseconds);
                    SleepSync(delay, cancellationToken);
                    continue;
                }

                return new AiHttpResponseSnapshot(
                    response.StatusCode,
                    response.ReasonPhrase ?? string.Empty,
                    body,
                    retryAfter,
                    ExtractETag(response.Headers));
            }
            catch (HttpRequestException ex) when (!cancellationToken.IsCancellationRequested && attempt < MaxRetries)
            {
                sw.Stop();
                var delay = ComputeDelay(attempt + 1, retryAfter: null);
                LogEvents.AiHttpRetryScheduled(
                    logger,
                    providerLabel,
                    method,
                    endpoint,
                    0,
                    ex.GetType().Name,
                    attempt + 1,
                    MaxRetries,
                    (long)delay.TotalMilliseconds);
                SleepSync(delay, cancellationToken);
            }
        }
    }

    public async Task<AiHttpResponseSnapshot> SendWithRetryAsync(
        HttpClient httpClient,
        Func<HttpRequestMessage> requestFactory,
        string providerLabel,
        ILogger logger,
        Action<string, string>? onAttemptStart = null,
        Action<string, string, int, int, long>? onAttemptResponse = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(requestFactory);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerLabel);
        ArgumentNullException.ThrowIfNull(logger);

        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var request = requestFactory();
            var method = request.Method.Method;
            var endpoint = request.RequestUri?.AbsolutePath ?? providerLabel;
            onAttemptStart?.Invoke(method, endpoint);

            var sw = Stopwatch.StartNew();
            try
            {
                using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                sw.Stop();

                var retryAfter = TryGetRetryAfterDelay(response.Headers, _utcNow());
                onAttemptResponse?.Invoke(method, endpoint, (int)response.StatusCode, body.Length, sw.ElapsedMilliseconds);

                if (!response.IsSuccessStatusCode &&
                    attempt < MaxRetries &&
                    IsTransientStatusCode(response.StatusCode, body) &&
                    (retryAfter is null || retryAfter.Value <= MaxRetryDelay))
                {
                    var delay = ComputeDelay(attempt + 1, retryAfter);
                    LogEvents.AiHttpRetryScheduled(
                        logger,
                        providerLabel,
                        method,
                        endpoint,
                        (int)response.StatusCode,
                        response.ReasonPhrase ?? string.Empty,
                        attempt + 1,
                        MaxRetries,
                        (long)delay.TotalMilliseconds);
                    await DelayAsync(delay, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                return new AiHttpResponseSnapshot(
                    response.StatusCode,
                    response.ReasonPhrase ?? string.Empty,
                    body,
                    retryAfter,
                    ExtractETag(response.Headers));
            }
            catch (HttpRequestException ex) when (!cancellationToken.IsCancellationRequested && attempt < MaxRetries)
            {
                sw.Stop();
                var delay = ComputeDelay(attempt + 1, retryAfter: null);
                LogEvents.AiHttpRetryScheduled(
                    logger,
                    providerLabel,
                    method,
                    endpoint,
                    0,
                    ex.GetType().Name,
                    attempt + 1,
                    MaxRetries,
                    (long)delay.TotalMilliseconds);
                await DelayAsync(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private void SleepSync(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (_customSleep is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _customSleep(delay);
            return;
        }

        if (delay > TimeSpan.Zero)
        {
            if (cancellationToken.CanBeCanceled)
            {
                if (cancellationToken.WaitHandle.WaitOne(delay))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            else
            {
                Thread.Sleep(delay);
            }
        }
    }

    private Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (_delayAsync is not null)
        {
            return _delayAsync(delay, cancellationToken);
        }

        if (_customSleep is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _customSleep(delay);
            return Task.CompletedTask;
        }

        if (delay <= TimeSpan.Zero)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        return Task.Delay(delay, cancellationToken);
    }

    private static string? ExtractETag(HttpResponseHeaders headers)
    {
        if (headers.ETag is { } etag)
        {
            return etag.ToString();
        }

        if (headers.TryGetValues("ETag", out var values))
        {
            foreach (var value in values)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }
        }

        return null;
    }
}
