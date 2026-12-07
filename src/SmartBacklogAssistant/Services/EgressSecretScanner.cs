using System.Text.RegularExpressions;

namespace SmartBacklogAssistant.Services;

/// <summary>
/// A potential secret detected in outbound content. Never carries the secret value itself.
/// </summary>
/// <param name="Kind">Human-readable credential category (e.g. <c>Private key block</c>).</param>
/// <param name="LineNumber">1-based line number in the scanned content.</param>
public sealed record EgressFinding(string Kind, int LineNumber);

/// <summary>Outcome of the pre-egress policy evaluation.</summary>
public enum EgressAction
{
    /// <summary>Nothing to report (offline/manual run, or clean input).</summary>
    None,

    /// <summary>Findings or truncation detected; continue and warn (default policy).</summary>
    Warn,

    /// <summary>Operator passed <c>--allow-sensitive</c>; continue with an informational note.</summary>
    Override,

    /// <summary><c>--strict-egress</c> active; halt before any external API call.</summary>
    Block
}

/// <summary>Pre-egress decision combining secret findings and size-guardrail truncation.</summary>
public sealed record EgressDecision(
    EgressAction Action,
    IReadOnlyList<EgressFinding> Findings,
    bool InputTruncated)
{
    public bool HasConcerns => Findings.Count > 0 || InputTruncated;

    /// <summary>Comma-separated distinct finding kinds, e.g. <c>Private key block, AWS access key</c>.</summary>
    public string DescribeKinds() =>
        Findings.Count == 0
            ? "none"
            : string.Join(", ", Findings.Select(static f => f.Kind).Distinct(StringComparer.Ordinal));
}

/// <summary>
/// Thrown when <c>--strict-egress</c> blocks sending flagged or oversized input to a live external AI provider (#45).
/// </summary>
public sealed class EgressBlockedException : InvalidOperationException
{
    public const string DefaultHint =
        "Redact the flagged values or trim the input (SBA_MAX_INPUT_BYTES), rerun with '--offline' for a local draft, or pass '--allow-sensitive' to override.";

    public EgressBlockedException(string message, EgressDecision decision)
        : base(message)
    {
        Decision = decision;
    }

    public EgressDecision Decision { get; }

    public string ActionableHint => DefaultHint;
}

/// <summary>
/// Scans untrusted content for accidentally embedded credentials (private keys, provider API keys,
/// cloud access keys, JWTs, connection strings, credentialed URLs) before it leaves the machine for a
/// live AI provider, and applies the <c>--strict-egress</c> / <c>--allow-sensitive</c> policy (#45).
/// </summary>
public static partial class EgressSecretScanner
{
    private static readonly (string Kind, Func<Regex> Pattern)[] Detectors =
    [
        ("Private key block", PrivateKeyRegex),
        ("AWS access key", AwsAccessKeyRegex),
        ("Google API key", GoogleApiKeyRegex),
        ("GitHub token", GitHubTokenRegex),
        ("OpenAI/Anthropic API key", SkPrefixedKeyRegex),
        ("xAI API key", XaiKeyRegex),
        ("Slack token", SlackTokenRegex),
        ("JSON Web Token", JwtRegex),
        ("Bearer token", BearerRegex),
        ("Connection string credential", ConnectionStringRegex),
        ("Credentialed URL", CredentialedUrlRegex),
        ("Secret assignment", SecretAssignmentRegex)
    ];

    /// <summary>
    /// Returns one finding per (kind, line) without exposing the matched value.
    /// </summary>
    public static IReadOnlyList<EgressFinding> Scan(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return [];
        }

        var lines = content.Replace("\r\n", "\n").Split('\n');
        var findings = new List<EgressFinding>();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0)
            {
                continue;
            }

            foreach (var (kind, pattern) in Detectors)
            {
                if (pattern().IsMatch(line))
                {
                    findings.Add(new EgressFinding(kind, i + 1));
                }
            }
        }

        return findings;
    }

    /// <summary>
    /// Applies the egress policy. Offline/manual runs (<paramref name="willEgress"/> = false) never warn or block.
    /// </summary>
    public static EgressDecision Evaluate(
        string? content,
        bool inputTruncated,
        bool willEgress,
        bool strictEgress,
        bool allowSensitive)
    {
        if (!willEgress)
        {
            return new EgressDecision(EgressAction.None, [], inputTruncated);
        }

        var findings = Scan(content);
        var hasConcerns = findings.Count > 0 || inputTruncated;
        var action = !hasConcerns
            ? EgressAction.None
            : allowSensitive
                ? EgressAction.Override
                : strictEgress
                    ? EgressAction.Block
                    : EgressAction.Warn;

        return new EgressDecision(action, findings, inputTruncated);
    }

    [GeneratedRegex(@"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----", RegexOptions.CultureInvariant)]
    private static partial Regex PrivateKeyRegex();

    [GeneratedRegex(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b", RegexOptions.CultureInvariant)]
    private static partial Regex AwsAccessKeyRegex();

    [GeneratedRegex(@"\bAIza[0-9A-Za-z\-_]{30,}", RegexOptions.CultureInvariant)]
    private static partial Regex GoogleApiKeyRegex();

    [GeneratedRegex(@"\b(?:(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,})", RegexOptions.CultureInvariant)]
    private static partial Regex GitHubTokenRegex();

    [GeneratedRegex(@"\bsk-(?:ant-|proj-)?[A-Za-z0-9\-_]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex SkPrefixedKeyRegex();

    [GeneratedRegex(@"\bxai-[A-Za-z0-9\-_]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex XaiKeyRegex();

    [GeneratedRegex(@"\bxox[abposr]-[A-Za-z0-9-]{10,}", RegexOptions.CultureInvariant)]
    private static partial Regex SlackTokenRegex();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex JwtRegex();

    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9\-_\.=+/]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"(?i)(?:\b(?:Password|Pwd)\s*=\s*[^;\s""']{3,}\s*;|\bAccountKey\s*=\s*[A-Za-z0-9+/=]{20,}|\bSharedAccessKey\s*=\s*[A-Za-z0-9+/=]{20,})", RegexOptions.CultureInvariant)]
    private static partial Regex ConnectionStringRegex();

    [GeneratedRegex(@"(?i)\b[a-z][a-z0-9+.\-]{1,20}://[^\s/:@""']+:[^\s/@""']{3,}@[^\s/""']+", RegexOptions.CultureInvariant)]
    private static partial Regex CredentialedUrlRegex();

    [GeneratedRegex(@"(?i)\b(?:api[_-]?key|secret[_-]?key|client[_-]?secret|access[_-]?token|auth[_-]?token)\b[""']?\s*[:=]\s*[""']?[A-Za-z0-9\-_\./+=]{16,}", RegexOptions.CultureInvariant)]
    private static partial Regex SecretAssignmentRegex();
}
