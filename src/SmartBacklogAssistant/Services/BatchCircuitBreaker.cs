using System.Globalization;
using SmartBacklogAssistant.Domain;

namespace SmartBacklogAssistant.Services;

public sealed record FallbackProviderTarget(
    bool IsOffline,
    AiProviderType? Provider,
    string DisplayName);

public sealed record BatchCircuitBreakerSummary(
    string PrimaryProvider,
    string FallbackTarget,
    int ConsecutiveFailureThreshold,
    int FailureCount,
    int FallbackRoutedCount,
    int TotalFiles,
    bool CircuitTripped,
    string? LastFailureReason);

/// <summary>
/// Tracks consecutive transient/timeout/outage failures during a <c>process all</c> batch run
/// and trips open after reaching the configured threshold so subsequent items route directly
/// to a configured fallback target without repeated upstream stalls.
/// </summary>
public sealed class BatchCircuitBreaker
{
    public const int DefaultFailureThreshold = 2;
    public const int MinFailureThreshold = 1;
    public const int MaxFailureThreshold = 20;

    public BatchCircuitBreaker(int threshold = DefaultFailureThreshold)
    {
        if (threshold < MinFailureThreshold || threshold > MaxFailureThreshold)
        {
            throw new ArgumentOutOfRangeException(
                nameof(threshold),
                $"Circuit-breaker threshold must be between {MinFailureThreshold} and {MaxFailureThreshold}.");
        }

        Threshold = threshold;
    }

    public int Threshold { get; }

    public int ConsecutiveFailures { get; private set; }

    public int TotalFailures { get; private set; }

    public bool IsOpen { get; private set; }

    public string? LastFailureReason { get; private set; }

    public void RecordSuccess()
    {
        if (!IsOpen)
        {
            ConsecutiveFailures = 0;
        }
    }

    public bool RecordFailure(Exception ex, string? safeReason = null)
    {
        ArgumentNullException.ThrowIfNull(ex);

        TotalFailures++;
        ConsecutiveFailures++;
        LastFailureReason = !string.IsNullOrWhiteSpace(safeReason)
            ? safeReason.Trim()
            : SecretRedactor.RedactPatterns(ex.Message);

        if (!IsOpen && ConsecutiveFailures >= Threshold)
        {
            IsOpen = true;
            return true;
        }

        return false;
    }

    public static int ResolveThreshold(
        Func<string, string?>? environmentReader = null,
        int? explicitOverride = null)
    {
        if (explicitOverride is { } ov)
        {
            if (ov < MinFailureThreshold || ov > MaxFailureThreshold)
            {
                throw new ArgumentException(
                    $"Invalid circuit-breaker threshold '{ov}'. Expected integer between {MinFailureThreshold} and {MaxFailureThreshold}.");
            }

            return ov;
        }

        var readEnv = environmentReader ?? Environment.GetEnvironmentVariable;
        var rawEnv = readEnv(AiHttpClientFactory.CircuitBreakerThresholdEnvVar);
        if (string.IsNullOrWhiteSpace(rawEnv))
        {
            return DefaultFailureThreshold;
        }

        if (!int.TryParse(rawEnv.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
            parsed < MinFailureThreshold ||
            parsed > MaxFailureThreshold)
        {
            throw new ArgumentException(
                $"Invalid threshold '{rawEnv}' for '{AiHttpClientFactory.CircuitBreakerThresholdEnvVar}'. Expected integer between {MinFailureThreshold} and {MaxFailureThreshold}.");
        }

        return parsed;
    }

    public static FallbackProviderTarget ParseFallbackTarget(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            throw new ArgumentException(
                "Missing value for '--fallback-provider'. Expected: offline, manual, gemini, copilot-sdk, openai, grok, azure, or claude.");
        }

        var normalized = rawValue.Trim().ToLowerInvariant();
        if (normalized is "offline" or "local" or "deterministic")
        {
            return new FallbackProviderTarget(
                IsOffline: true,
                Provider: null,
                DisplayName: "offline (deterministic)");
        }

        if (normalized is "manual" or "manual-prompt" or "manualprompt")
        {
            return new FallbackProviderTarget(
                IsOffline: false,
                Provider: AiProviderType.ManualPrompt,
                DisplayName: "manual");
        }

        AiProviderType? provider = normalized switch
        {
            "azure" or "azure-openai" or "azureopenai" => AiProviderType.AzureOpenAi,
            "gemini" or "google" or "google-gemini" or "googlegemini" => AiProviderType.GoogleGemini,
            "claude" or "anthropic" or "anthropic-claude" or "anthropicclaude" => AiProviderType.AnthropicClaude,
            "copilot-sdk" or "github-copilot" or "gh-copilot" or "ghcp" or "copilot_sdk" => AiProviderType.GitHubCopilot,
            "openai" or "openai-gateway" or "openaigateway" or "openai_gateway" or "gateway" or "openai-api" => AiProviderType.OpenAiGateway,
            "grok" or "xai" or "x.ai" or "xai-grok" or "xai_grok" or "grok-api" => AiProviderType.XaiGrok,
            _ => null
        };

        if (provider is null)
        {
            throw new ArgumentException(
                $"Invalid '--fallback-provider' value '{rawValue}'. Supported targets: offline, manual, gemini, copilot-sdk, openai, grok, azure, claude.");
        }

        return new FallbackProviderTarget(
            IsOffline: false,
            Provider: provider.Value,
            DisplayName: RuntimeEnvironmentService.FormatProviderCode(provider.Value));
    }

    public static bool IsEligibleFailure(Exception ex)
    {
        if (ex is AggregateException agg && agg.InnerException is not null)
        {
            ex = agg.InnerException;
        }

        if (ex is OperationCanceledException or
            ApiKeyValidationException or
            EgressBlockedException or
            ArgumentException or
            FileNotFoundException)
        {
            return ex is OperationCanceledException && ex.InnerException is TimeoutException;
        }

        if (ex is TimeoutException or HttpRequestException)
        {
            return true;
        }

        if (ex is InvalidOperationException)
        {
            var msg = ex.Message;
            if (msg.Contains("HTTP 401", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("HTTP 403", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("invalid_api_key", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("authentication_error", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("Incorrect API key", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return msg.Contains("HTTP 408", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("HTTP 429", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("HTTP 500", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("HTTP 502", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("HTTP 503", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("HTTP 504", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("HTTP 529", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("overloaded", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("Service Unavailable", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("Bad Gateway", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("Gateway Timeout", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("Copilot SDK", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("API request failed", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("Gateway", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }
}
