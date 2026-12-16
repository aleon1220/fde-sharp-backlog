using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace SmartBacklogAssistant.Domain;

/// <summary>
/// Supported AI model providers for the Use Case 1 orchestrator.
/// </summary>
public enum AiProviderType
{
    [Description("Default: Load prompt from Markdown file and suggest running it in your desired AI model (e.g. Copilot)")]
    ManualPrompt = 0,

    [Description("Azure OpenAI / Foundry (Direct HTTP or Copilot SDK BYOK)")]
    AzureOpenAi = 1,

    [Description("Google Gemini API (Secret Key Injected at Runtime)")]
    GoogleGemini = 2,

    [Description("Mocked Anthropic Claude API")]
    AnthropicClaude = 3,

    [Description("GitHub Copilot SDK (Agentic Runtime / BYOK)")]
    GitHubCopilot = 4,

    [Description("OpenAI Gateway API (Direct HTTP /v1/chat/completions or /v1/responses)")]
    OpenAiGateway = 5,

    [Description("xAI Grok API (Direct HTTP https://api.x.ai/v1)")]
    XaiGrok = 6
}

/// <summary>
/// Captures runtime readiness and connection diagnostics for an AI provider.
/// </summary>
public sealed record ProviderAvailability(
    AiProviderType Provider,
    string Code,
    string DisplayName,
    bool IsReady,
    string Mode,
    string Detail);

/// <summary>
/// Indicates how the runtime AI secret key was supplied.
/// </summary>
public enum SecretSource
{
    None = 0,
    CliArgument = 1,
    EnvironmentVariable = 2,
    InteractiveCliPrompt = 3,
    UserSecrets = 4
}

/// <summary>
/// Controls the persistence scope when configuring or clearing provider API keys.
/// </summary>
public enum ApiKeyStorageScope
{
    /// <summary>
    /// Injects or clears keys in the active runtime process session only.
    /// </summary>
    Session = 0,

    /// <summary>
    /// Injects or clears keys in the active runtime session and OS User environment (Windows Registry; guidance on POSIX).
    /// </summary>
    User = 1,

    /// <summary>
    /// Clears keys across active runtime session and OS User environment scopes.
    /// </summary>
    All = 2
}

/// <summary>
/// Represents the resolved secret API key state at runtime.
/// </summary>
public sealed record GeminiSecretResolution(
    string? ApiKey,
    string MaskedKey,
    SecretSource Source,
    string SourceDetail,
    string KeyPortalUrl)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>
/// Captures runtime OS, build metadata, and enabled AI model telemetry.
/// </summary>
public sealed record RuntimeEnvironmentInfo(
    string OsPlatform,
    string OsDescription,
    string OsArchitecture,
    string ProcessArchitecture,
    string FrameworkDescription,
    string BuildVersion,
    string BuildConfiguration,
    AiProviderType EnabledProvider,
    string EnabledAiModel,
    string KeyPortalUrl);

/// <summary>
/// Backlog routing decision in the AI User Story Work Item Flow.
/// </summary>
public enum BacklogType
{
    /// <summary>
    /// Routes to 'complete': formats backlog item using Given / When / Then acceptance criteria.
    /// </summary>
    Type01 = 1,

    /// <summary>
    /// Routes to 'schedule': formats backlog item using Title + Description.
    /// </summary>
    Type02 = 2
}

/// <summary>
/// Controls how concise or detailed the generated backlog outcome is.
/// </summary>
public enum OutcomeVerbosity
{
    /// <summary>
    /// Ultra-brief (&lt;= 25 words): 1-line objective and at most 2 action bullets.
    /// </summary>
    Minimalistic = 1,

    /// <summary>
    /// Standard practical balance (&lt;= 57 words): Objective + 3 action bullets.
    /// </summary>
    Balanced = 2,

    /// <summary>
    /// Comprehensive context (&lt;= 95 words): Full Objective, Context/Web insights, action bullets, and 3 alternatives.
    /// </summary>
    Detailed = 3
}

/// <summary>
/// Represents a single Given / When / Then acceptance criterion.
/// </summary>
public sealed record GherkinScenario(
    string Given,
    string When,
    string Then);

/// <summary>
/// Represents an alternative enhanced Title &amp; concise Description angle generated from a Goal.
/// </summary>
public sealed record DraftAlternative(
    string Angle,
    string Title,
    string Description);

/// <summary>
/// Standardized engineering triage priority level (<c>P0</c>–<c>P3</c>).
/// </summary>
public enum TicketPriority
{
    P0 = 0,
    P1 = 1,
    P2 = 2,
    P3 = 3
}

/// <summary>
/// Versioned provenance metadata envelope persisted alongside serialized Jira ticket JSON artifacts.
/// </summary>
public sealed record TicketMetadata(
    [property: JsonPropertyName("schemaVersion")] string SchemaVersion,
    [property: JsonPropertyName("generatedAtUtc")] DateTimeOffset GeneratedAtUtc,
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("promptSource")] string PromptSource,
    [property: JsonPropertyName("promptHash")] string PromptHash)
{
    public const string CurrentSchemaVersion = "1.0.0";

    public static string ComputePromptHash(string content)
    {
        var normalized = (content ?? string.Empty).Replace("\r\n", "\n");
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }
}

/// <summary>
/// Outcome produced after collecting raw data, applying the prompt, and validating the result.
/// </summary>
public sealed record ProcessedOutcome(
    AiProviderType ProviderUsed,
    string RenderedPrompt,
    string GuidanceMessage,
    string Title,
    string Description,
    string UserStory,
    IReadOnlyList<GherkinScenario> Scenarios,
    IReadOnlyList<DraftAlternative>? Alternatives = null,
    TicketPriority? Priority = null);

/// <summary>
/// Final Jira-ready artifact after human review and backlog type decision.
/// </summary>
public sealed record JiraBacklogTicket(
    BacklogType BacklogType,
    string JiraStage,
    string Title,
    string? Description,
    string? UserStory,
    IReadOnlyList<GherkinScenario> AcceptanceCriteria,
    string FormattedMarkdown,
    IReadOnlyList<DraftAlternative>? Alternatives = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TicketPriority? Priority = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TicketMetadata? Metadata = null);

/// <summary>
/// Ergonomic terminal theme styles inspired by contemporary CLI tools (Issue #3 &amp; Issue #5).
/// </summary>
public enum CliThemeStyle
{
    [Description("Gemini Agy Style (Default) — Cyan headers, Blue steps, Yellow interactive prompts")]
    Agy = 0,

    [Description("Astral uv Style — Magenta headers, Cyan steps, Green interactive prompts")]
    Uv = 1,

    [Description("Kubernetes kubectl Style — Blue headers, DarkCyan steps, Cyan interactive prompts")]
    Kubectl = 2
}

/// <summary>
/// Controls diagnostic log output serialization written to <c>stderr</c>.
/// </summary>
public enum LogOutputFormat
{
    /// <summary>
    /// Compact timestamped human-readable lines (default).
    /// </summary>
    Text = 0,

    /// <summary>
    /// Structured newline-delimited JSON objects (NDJSON) for CI pipelines and log aggregators.
    /// </summary>
    Json = 1
}

/// <summary>
/// Persistent CLI configuration settings for Smart Backlog Assistant.
/// </summary>
public sealed record CliSettings(
    bool JsonFileOut = false,
    CliThemeStyle Theme = CliThemeStyle.Agy,
    string? ModelName = null,
    bool? GeminiLive = null,
    string? CustomInputDirectory = null,
    string? CustomOutputDirectory = null,
    AiProviderType? PreferredProvider = null,
    OutcomeVerbosity? DefaultVerbosity = null,
    Microsoft.Extensions.Logging.LogLevel? LogLevel = null,
    LogOutputFormat? LogFormat = null,
    string? OpenAiBaseUrl = null,
    string? OpenAiWireApi = null,
    string? XaiBaseUrl = null,
    bool CanonicalLatestPointer = false,
    int? ProviderTimeoutSeconds = null);
