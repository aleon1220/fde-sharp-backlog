using System.Text.RegularExpressions;

namespace SmartBacklogAssistant.Services;

/// <summary>
/// Centralized, thread-safe secret redaction engine that masks API keys, bearer tokens,
/// provider credentials, and sensitive HTTP headers via <see cref="GeminiSecretProvider.MaskKey"/>
/// before any diagnostic or exception text is written to <c>stderr</c>.
/// </summary>
public sealed partial class SecretRedactor
{
    private static readonly string[] SecretEnvVars =
    [
        GeminiSecretProvider.PrimaryEnvVar,
        GeminiSecretProvider.GoogleEnvVar,
        GeminiSecretProvider.FallbackEnvVar,
        GitHubCopilotSdkGateway.CopilotTokenEnvVar,
        GitHubCopilotSdkGateway.GitHubTokenEnvVar,
        GitHubCopilotSdkGateway.GhTokenEnvVar,
        "AZURE_OPENAI_API_KEY",
        "ANTHROPIC_API_KEY",
        "COPILOT_BYOK_API_KEY",
        OpenAiGatewayClient.ApiKeyEnvVar,
        OpenAiGatewayClient.XaiApiKeyEnvVar,
        OpenAiGatewayClient.GrokApiKeyEnvVar,
        "NUGET_AUTH_TOKEN",
        "VSS_NUGET_ACCESSTOKEN",
        "PROJECT_TOKEN",
        "GH_PROJECT_TOKEN"
    ];

    private readonly object _lock = new();
    private readonly HashSet<string> _registeredSecrets = new(StringComparer.Ordinal);
    private string[] _orderedSecrets = [];

    /// <summary>
    /// Registers an explicit runtime secret value so all exact occurrences are masked via
    /// <see cref="GeminiSecretProvider.MaskKey"/>.
    /// </summary>
    public void RegisterSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return;
        }

        var trimmed = secret.Trim();
        if (trimmed.Length < 4)
        {
            return;
        }

        lock (_lock)
        {
            if (_registeredSecrets.Add(trimmed))
            {
                _orderedSecrets = _registeredSecrets
                    .OrderByDescending(static s => s.Length)
                    .ToArray();
            }
        }
    }

    /// <summary>
    /// Scans known provider credential environment variables and registers any configured values for masking.
    /// </summary>
    public void RegisterEnvironmentSecrets(Func<string, string?>? environmentReader = null)
    {
        var reader = environmentReader ?? Environment.GetEnvironmentVariable;
        foreach (var variableName in SecretEnvVars)
        {
            RegisterSecret(reader(variableName));
        }
    }

    /// <summary>
    /// Redacts all registered runtime secrets and recognized credential/header patterns from <paramref name="text"/>.
    /// </summary>
    public string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = text;

        string[] snapshot;
        lock (_lock)
        {
            snapshot = _orderedSecrets;
        }

        foreach (var secret in snapshot)
        {
            if (result.Contains(secret, StringComparison.Ordinal))
            {
                result = result.Replace(secret, GeminiSecretProvider.MaskKey(secret), StringComparison.Ordinal);
            }
        }

        return RedactPatterns(result);
    }

    /// <summary>
    /// Redacts known credential patterns without requiring an instance with registered runtime secrets.
    /// </summary>
    public static string RedactPatterns(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = GeminiKeyRegex().Replace(text, static match => GeminiSecretProvider.MaskKey(match.Value));
        result = GitHubTokenRegex().Replace(result, static match => GeminiSecretProvider.MaskKey(match.Value));
        result = SkPrefixedKeyRegex().Replace(result, static match => GeminiSecretProvider.MaskKey(match.Value));
        result = XaiKeyRegex().Replace(result, static match => GeminiSecretProvider.MaskKey(match.Value));
        result = BearerHeaderRegex().Replace(
            result,
            static match => match.Groups[1].Value + GeminiSecretProvider.MaskKey(match.Groups[2].Value));
        result = StandaloneBearerRegex().Replace(
            result,
            static match =>
            {
                var token = match.Groups[2].Value;
                if (IsAllAsciiLetters(token) && token.Length < 16)
                {
                    return match.Value;
                }

                return match.Groups[1].Value + GeminiSecretProvider.MaskKey(token);
            });
        result = BasicAuthHeaderRegex().Replace(
            result,
            static match => match.Groups[1].Value + GeminiSecretProvider.MaskKey(match.Groups[2].Value));
        result = SensitiveHeaderOrFieldRegex().Replace(
            result,
            static match => match.Groups[1].Value + GeminiSecretProvider.MaskKey(match.Groups[2].Value));
        result = SensitiveQueryParamRegex().Replace(
            result,
            static match => match.Groups[1].Value + GeminiSecretProvider.MaskKey(match.Groups[2].Value));

        return result;
    }

    private static bool IsAllAsciiLetters(string value)
    {
        foreach (var ch in value)
        {
            if (!char.IsAsciiLetter(ch))
            {
                return false;
            }
        }

        return value.Length > 0;
    }

    /// <summary>
    /// Masks exact occurrences of <paramref name="rawSecret"/> (if non-trivial) and then applies
    /// registered runtime secret and regex pattern redaction.
    /// </summary>
    public static string RedactWithSecret(string? text, string? rawSecret, SecretRedactor? redactor = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = text;
        if (!string.IsNullOrWhiteSpace(rawSecret))
        {
            var trimmed = rawSecret.Trim();
            if (trimmed.Length >= 4 && result.Contains(trimmed, StringComparison.Ordinal))
            {
                result = result.Replace(trimmed, GeminiSecretProvider.MaskKey(trimmed), StringComparison.Ordinal);
            }
        }

        return redactor is not null
            ? redactor.Redact(result)
            : RedactPatterns(result);
    }

    // Google AI / Gemini API keys (AIza...)
    [GeneratedRegex(@"\bAIza[0-9A-Za-z\-_]{12,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex GeminiKeyRegex();

    // GitHub classic & fine-grained PATs / OAuth / Copilot tokens
    [GeneratedRegex(@"\b(?:(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9_]{12,}|github_pat_[A-Za-z0-9_]{16,})\b", RegexOptions.CultureInvariant)]
    private static partial Regex GitHubTokenRegex();

    // Anthropic / OpenAI sk-* keys
    [GeneratedRegex(@"\bsk-(?:ant-|proj-)?[A-Za-z0-9\-_]{12,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex SkPrefixedKeyRegex();

    // xAI Grok xai-* keys
    [GeneratedRegex(@"\bxai-[A-Za-z0-9\-_]{12,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex XaiKeyRegex();

    // Authorization: Bearer <token>
    [GeneratedRegex(@"(?i)(Authorization\s*[:=]\s*Bearer\s+)([^\s""',;]+)", RegexOptions.CultureInvariant)]
    private static partial Regex BearerHeaderRegex();

    // Standalone Bearer <token> (minimum 8 chars; short all-letter prose words filtered in callback; skips **** masks)
    [GeneratedRegex(@"(?i)\b(Bearer\s+)(?!\*{4})([^\s""',;]{8,})", RegexOptions.CultureInvariant)]
    private static partial Regex StandaloneBearerRegex();

    // Authorization: Basic <credentials>
    [GeneratedRegex(@"(?i)(Authorization\s*[:=]\s*Basic\s+)(?!\*{4})([^\s""',;]+)", RegexOptions.CultureInvariant)]
    private static partial Regex BasicAuthHeaderRegex();

    // Header or key=value pairs for API keys, access tokens, Azure/client secrets, and NuGet feed passwords (skip already-masked **** tokens)
    [GeneratedRegex(@"(?i)((?:x-goog-api-key|x-api-key|ocp-apim-subscription-key|x-functions-key|api[-_]?key|access[-_]?token|client[-_]?secret|refresh[-_]?token|private[-_]?key|ClearTextPassword|Password)\s*[:=]\s*[""']?)(?!\*{4})([^\s""',;&}]+)", RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveHeaderOrFieldRegex();

    // Sensitive query string parameters (?key=..., &api_key=..., &token=...)
    [GeneratedRegex(@"(?i)([?&](?:key|api_key|apikey|token)=)(?!\*{4})([^&\s""']+)", RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveQueryParamRegex();
}
