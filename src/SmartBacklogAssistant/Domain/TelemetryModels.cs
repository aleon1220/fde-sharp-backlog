using System.Text.Json;
using System.Text.Json.Serialization;
using SmartBacklogAssistant.Services;

namespace SmartBacklogAssistant.Domain;

/// <summary>
/// Provider-reported LLM token usage metrics (never locally estimated when omitted by an API).
/// </summary>
public sealed record TokenUsageMetrics(
    [property: JsonPropertyName("inputTokens")] int? InputTokens,
    [property: JsonPropertyName("outputTokens")] int? OutputTokens,
    [property: JsonPropertyName("cacheReadTokens")] int? CacheReadTokens = null,
    [property: JsonPropertyName("reasoningTokens")] int? ReasoningTokens = null,
    [property: JsonPropertyName("totalTokens")] int? TotalTokens = null)
{
    [JsonIgnore]
    public bool HasAnyCount =>
        InputTokens is not null ||
        OutputTokens is not null ||
        CacheReadTokens is not null ||
        ReasoningTokens is not null ||
        TotalTokens is not null;

    public static TokenUsageMetrics? Combine(TokenUsageMetrics? first, TokenUsageMetrics? second)
    {
        if (first is null || !first.HasAnyCount)
        {
            return second is not null && second.HasAnyCount ? second : null;
        }

        if (second is null || !second.HasAnyCount)
        {
            return first;
        }

        return new TokenUsageMetrics(
            InputTokens: SumNullable(first.InputTokens, second.InputTokens),
            OutputTokens: SumNullable(first.OutputTokens, second.OutputTokens),
            CacheReadTokens: SumNullable(first.CacheReadTokens, second.CacheReadTokens),
            ReasoningTokens: SumNullable(first.ReasoningTokens, second.ReasoningTokens),
            TotalTokens: SumNullable(first.TotalTokens, second.TotalTokens));
    }

    private static int? SumNullable(int? left, int? right) =>
        left is null && right is null
            ? null
            : (left ?? 0) + (right ?? 0);
}

/// <summary>
/// Records start/end UTC timestamps, duration, and status for a single pipeline stage.
/// </summary>
public sealed record StageLatencyMetric(
    [property: JsonPropertyName("stage")] string Stage,
    [property: JsonPropertyName("startedAtUtc")] DateTimeOffset StartedAtUtc,
    [property: JsonPropertyName("endedAtUtc")] DateTimeOffset EndedAtUtc,
    [property: JsonPropertyName("durationMs")] long DurationMs,
    [property: JsonPropertyName("status")] string Status);

/// <summary>
/// Secret-free JSON run audit manifest persisted via <c>--audit-out &lt;path&gt;</c>.
/// Contains only digests and character lengths (never raw prompts, inputs, or credentials).
/// </summary>
public sealed record RunAuditManifest(
    [property: JsonPropertyName("schemaVersion")] string SchemaVersion,
    [property: JsonPropertyName("runId")] string RunId,
    [property: JsonPropertyName("timestampUtc")] DateTimeOffset TimestampUtc,
    [property: JsonPropertyName("buildVersion")] string BuildVersion,
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("promptSource")] string PromptSource,
    [property: JsonPropertyName("promptHash")] string PromptHash,
    [property: JsonPropertyName("promptCharLength")] int PromptCharLength,
    [property: JsonPropertyName("inputCharLength")] int InputCharLength,
    [property: JsonPropertyName("usedLiveProvider")] bool UsedLiveProvider,
    [property: JsonPropertyName("offlineFallback")] bool OfflineFallback,
    [property: JsonPropertyName("latencySamplingPolicy")] string LatencySamplingPolicy,
    [property: JsonPropertyName("stages")] IReadOnlyList<StageLatencyMetric> Stages,
    [property: JsonPropertyName("tokenUsage")] TokenUsageMetrics? TokenUsage,
    [property: JsonPropertyName("estimatedCostUsd")] decimal? EstimatedCostUsd,
    [property: JsonPropertyName("costEstimateBasis")] string? CostEstimateBasis,
    [property: JsonPropertyName("generatedArtifacts")] IReadOnlyList<string> GeneratedArtifacts,
    [property: JsonPropertyName("exitCode")] int ExitCode,
    [property: JsonPropertyName("outcome")] string Outcome,
    [property: JsonPropertyName("errorSummary")] string? ErrorSummary)
{
    public const string CurrentSchemaVersion = "1.0.0";
    public const string DefaultLatencySamplingPolicy = "per-run-full-capture";
}

/// <summary>
/// Computes transparent reference USD cost estimates strictly from provider-reported token counts.
/// Returns <c>null</c> if token usage was not reported by the provider or the model is unlisted.
/// </summary>
public static class TelemetryCostEstimator
{
    private readonly record struct ModelPricingPerMillion(string Prefix, decimal InputUsdPerMillion, decimal OutputUsdPerMillion);

    private static readonly ModelPricingPerMillion[] PublicRates =
    [
        new("gemini-2.5-flash", 0.30m, 2.50m),
        new("gemini-3.8-flash", 0.30m, 2.50m),
        new("gemini-2.5-pro", 1.25m, 10.00m),
        new("gpt-4.1-mini", 0.40m, 1.60m),
        new("gpt-4.1", 2.00m, 8.00m),
        new("gpt-4o-mini", 0.15m, 0.60m),
        new("gpt-4o", 2.50m, 10.00m),
        new("claude-sonnet-4", 3.00m, 15.00m),
        new("claude-haiku-4", 0.80m, 4.00m),
        new("grok-4", 3.00m, 15.00m)
    ];

    public static decimal? EstimateUsd(string? model, TokenUsageMetrics? usage, out string? basis)
    {
        basis = null;
        if (string.IsNullOrWhiteSpace(model) ||
            usage?.InputTokens is not int inputTokens ||
            usage.OutputTokens is not int outputTokens)
        {
            return null;
        }

        var normalized = model.Trim().ToLowerInvariant();
        if (normalized.StartsWith("models/", StringComparison.Ordinal))
        {
            normalized = normalized["models/".Length..];
        }

        foreach (var entry in PublicRates)
        {
            if (normalized.StartsWith(entry.Prefix, StringComparison.OrdinalIgnoreCase))
            {
                var usd = ((inputTokens * entry.InputUsdPerMillion) + (outputTokens * entry.OutputUsdPerMillion)) / 1_000_000m;
                basis = $"{entry.Prefix} (${entry.InputUsdPerMillion}/1M in, ${entry.OutputUsdPerMillion}/1M out)";
                return Math.Round(usd, 6, MidpointRounding.AwayFromZero);
            }
        }

        return null;
    }
}

/// <summary>
/// Serializes and writes secret-redacted <see cref="RunAuditManifest"/> JSON files atomically.
/// </summary>
public static class RunAuditManifestWriter
{
    internal static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        WriteIndented = true
    };

    public static string WriteRedacted(
        string filePath,
        RunAuditManifest manifest,
        SecretRedactor? redactor = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(manifest);

        var sanitized = manifest with
        {
            Model = RedactString(manifest.Model, redactor),
            PromptSource = RedactString(manifest.PromptSource, redactor) ?? string.Empty,
            CostEstimateBasis = RedactString(manifest.CostEstimateBasis, redactor),
            ErrorSummary = RedactString(manifest.ErrorSummary, redactor),
            GeneratedArtifacts = manifest.GeneratedArtifacts
                .Select(path => RedactString(path, redactor) ?? string.Empty)
                .ToArray()
        };

        var fullPath = Path.GetFullPath(filePath);
        var parentDir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        var json = JsonSerializer.Serialize(sanitized, ManifestJsonOptions);
        if (redactor is not null)
        {
            json = redactor.Redact(json);
        }

        json = SecretRedactor.RedactPatterns(json);
        File.WriteAllText(fullPath, json);
        return fullPath;
    }

    private static string? RedactString(string? value, SecretRedactor? redactor)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var scrubbed = redactor is not null ? redactor.Redact(value) : value;
        return SecretRedactor.RedactPatterns(scrubbed);
    }
}
