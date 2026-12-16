using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SmartBacklogAssistant.Domain;

namespace SmartBacklogAssistant.Services;

public sealed record MultiProviderGenerationRequest(
    AiProviderType Provider,
    string RenderedPrompt,
    BacklogType BacklogType,
    string? ApiKey = null,
    string? ModelName = null,
    bool LiveEnabled = true,
    string? WorkingDirectory = null,
    string? GatewayBaseUrl = null,
    string? GatewayWireApi = null,
    string? PersistedGatewayBaseUrl = null,
    string? PersistedGatewayWireApi = null,
    TimeSpan? Timeout = null);

public sealed record MultiProviderGenerationResult(
    AiProviderType ProviderUsed,
    string? GeneratedContent,
    string? ResolvedModel,
    string? ResolvedApiKey,
    bool UsedLiveProvider,
    TokenUsageMetrics? TokenUsage = null,
    long? ProviderDurationMs = null);

/// <summary>
/// Coordinates multi-provider AI execution across Google Gemini, GitHub Copilot SDK
/// (native Copilot CLI runtime and BYOK providers), OpenAI Gateway API (direct HTTP),
/// Azure OpenAI, Anthropic Claude, and Manual Prompt fallback while preserving
/// zero-regression deterministic behavior.
/// </summary>
public sealed class AiProviderOrchestrator
{
    private readonly GeminiApiClient _geminiApiClient;
    private readonly ICopilotSdkGateway _copilotGateway;
    private readonly OpenAiGatewayClient _openAiGatewayClient;
    private readonly Func<string, string?> _environmentReader;
    private readonly Func<string, bool>? _isUserSecretSource;
    private readonly ILogger<AiProviderOrchestrator> _logger;

    public AiProviderOrchestrator(
        GeminiApiClient? geminiApiClient = null,
        ICopilotSdkGateway? copilotGateway = null,
        Func<string, string?>? environmentReader = null,
        ILoggerFactory? loggerFactory = null,
        OpenAiGatewayClient? openAiGatewayClient = null,
        Func<string, bool>? isUserSecretSource = null)
    {
        var effectiveFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = effectiveFactory.CreateLogger<AiProviderOrchestrator>();
        _geminiApiClient = geminiApiClient ?? new GeminiApiClient(logger: effectiveFactory.CreateLogger<GeminiApiClient>());
        _copilotGateway = copilotGateway ?? new GitHubCopilotSdkGateway(environmentReader, loggerFactory: effectiveFactory);
        _openAiGatewayClient = openAiGatewayClient ?? new OpenAiGatewayClient(logger: effectiveFactory.CreateLogger<OpenAiGatewayClient>());
        _environmentReader = environmentReader ?? Environment.GetEnvironmentVariable;
        _isUserSecretSource = isUserSecretSource;
    }

    public ICopilotSdkGateway CopilotGateway => _copilotGateway;

    public OpenAiGatewayClient OpenAiGateway => _openAiGatewayClient;

    internal Func<string, string?> EnvironmentReader => _environmentReader;

    public OpenAiGatewayConfiguration ResolveOpenAiGatewayConfig(
        string? explicitApiKey = null,
        string? explicitBaseUrl = null,
        string? persistedBaseUrl = null,
        string? explicitWireApi = null,
        string? persistedWireApi = null,
        bool preferAzureEnvironment = false) =>
        OpenAiGatewayClient.ResolveConfiguration(
            _environmentReader,
            explicitApiKey,
            explicitBaseUrl,
            persistedBaseUrl,
            explicitWireApi,
            persistedWireApi,
            preferAzureEnvironment,
            _isUserSecretSource);

    public OpenAiGatewayConfiguration ResolveXaiGrokConfig(
        string? explicitApiKey = null,
        string? explicitBaseUrl = null,
        string? persistedXaiBaseUrl = null,
        string? explicitWireApi = null,
        string? persistedWireApi = null) =>
        OpenAiGatewayClient.ResolveXaiGrokConfiguration(
            _environmentReader,
            explicitApiKey,
            explicitBaseUrl,
            persistedXaiBaseUrl,
            explicitWireApi,
            persistedWireApi,
            _isUserSecretSource);

    public static string BuildStructuredJsonPrompt(string renderedPrompt, BacklogType backlogType)
    {
        var responseContract = backlogType == BacklogType.Type02
            ? "Return only a JSON object with string properties `title` and `description` (Objective, Context/Key Details, and Verification Checklist; keep `description` simple, max 57 words, and use `* ` markdown bullets for suggested actions), plus optional `alternatives` array of 3 `{angle, title, description}` objects. Do not include a user story or acceptance criteria."
            : "Return only a JSON object with string properties `title`, `description` (keep simple, max 57 words, and use `* ` markdown bullets for suggested actions), `userStory`, a `scenarios` array containing `given`, `when`, and `then`, plus optional `alternatives` array of 3 `{angle, title, description}` objects.";

        return $"{renderedPrompt.Trim()}\n\n{responseContract} Do not include Markdown fences or commentary.";
    }

    public static string BuildZeroHallucinationSystemPrompt(BacklogType backlogType)
    {
        var scopeRule = backlogType == BacklogType.Type02
            ? "Produce a Type 02 Schedule Item containing only `title` and `description` (plus `alternatives` when drafting from a Goal)."
            : "Produce a Type 01 Complete User Story containing `title`, `description`, `userStory`, and Given/When/Then `scenarios` (plus `alternatives` when drafting from a Goal).";

        return
            "You are a Senior Technical Project Manager and Forward Deployed Engineer. " +
            "Zero Hallucination rule: never invent internal owners, sprint dates, ticket IDs, or unstated internal commitments. " +
            "For detailed raw discovery notes, mark absent internal facts as 'Not specified in discovery notes.'. " +
            "For brief Goal/Title inputs without detailed notes, allow constructive creativity: do NOT write 'Not specified in discovery notes' boilerplate; apply User Story creation principles to enhance the title, keep `description` simple and strictly max 57 words (using `* ` markdown bullet points for suggested actions), incorporate any Context, Web Research Findings, Synthesized Goal Brief, or Refinement Instructions, and suggest 3 concise Title + Description alternatives. " +
            scopeRule;
    }

    public static string BuildGoalExpansionJsonPrompt(string renderedPrompt) =>
        $"{renderedPrompt.Trim()}\n\nReturn only a valid JSON object with properties `enhancedTitle`, `userStory`, `discoverySummary` (simple, max 57 words, using `* ` markdown bullets for suggested actions), `keyChecklist` (array of concise strings), and `alternatives` (array of 3 objects with `angle`, `title`, and `description`). Do not include Markdown fences or commentary.";

    public static string BuildGoalExpansionSystemPrompt() =>
        "You are a Senior Product Manager, Agile Coach, and Forward Deployed Engineer. " +
        "When given a brief Goal without detailed discovery notes, focus on simplicity and apply User Story creation principles (INVEST: clear Actor, Capability, Business Value, and action-oriented Title) to synthesize concise discovery context (max 57 words with `* ` bullet points for suggested actions) and 3 simple Title + Description alternatives. Never invent fake employee names or claim private sprint commitments already occurred.";

    public MultiProviderGenerationResult GenerateGoalExpansion(
        MultiProviderGenerationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.LiveEnabled)
        {
            return new MultiProviderGenerationResult(request.Provider, null, request.ModelName, request.ApiKey, false);
        }

        return ExecuteProviderCall(
            request,
            promptText: BuildGoalExpansionJsonPrompt(request.RenderedPrompt),
            systemPrompt: BuildGoalExpansionSystemPrompt(),
            cancellationToken);
    }

    public MultiProviderGenerationResult GenerateDraft(
        MultiProviderGenerationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteProviderCall(
            request,
            promptText: BuildStructuredJsonPrompt(request.RenderedPrompt, request.BacklogType),
            systemPrompt: BuildZeroHallucinationSystemPrompt(request.BacklogType),
            cancellationToken);
    }

    private MultiProviderGenerationResult ExecuteProviderCall(
        MultiProviderGenerationRequest request,
        string promptText,
        string systemPrompt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LogEvents.ProviderCallDispatching(
            _logger,
            request.Provider.ToString(),
            request.ModelName ?? "default",
            request.BacklogType.ToString(),
            request.LiveEnabled);
        var sw = Stopwatch.StartNew();
        var result = ExecuteProviderCallCore(request, promptText, systemPrompt, cancellationToken);
        sw.Stop();
        LogEvents.ProviderCallCompleted(
            _logger,
            result.ProviderUsed.ToString(),
            result.ResolvedModel ?? "default",
            result.UsedLiveProvider,
            result.GeneratedContent?.Length ?? 0,
            sw.ElapsedMilliseconds);
        return result with { ProviderDurationMs = sw.ElapsedMilliseconds };
    }

    private MultiProviderGenerationResult ExecuteProviderCallCore(
        MultiProviderGenerationRequest request,
        string promptText,
        string systemPrompt,
        CancellationToken cancellationToken)
    {
        switch (request.Provider)
        {
            case AiProviderType.GitHubCopilot:
            {
                if (!request.LiveEnabled)
                {
                    return new MultiProviderGenerationResult(
                        ProviderUsed: AiProviderType.GitHubCopilot,
                        GeneratedContent: null,
                        ResolvedModel: request.ModelName ?? RuntimeEnvironmentService.DefaultCopilotModel,
                        ResolvedApiKey: request.ApiKey,
                        UsedLiveProvider: false);
                }

                var modelId = string.IsNullOrWhiteSpace(request.ModelName)
                    ? _environmentReader(RuntimeEnvironmentService.CopilotModelEnvVar)?.Trim()
                      ?? RuntimeEnvironmentService.DefaultCopilotModel
                    : request.ModelName.Trim();

                var content = _copilotGateway.GenerateContentAsync(
                    new CopilotGenerationRequest(
                        Prompt: promptText,
                        SystemPrompt: systemPrompt,
                        ModelId: modelId,
                        GitHubToken: request.ApiKey,
                        WorkingDirectory: request.WorkingDirectory,
                        Timeout: request.Timeout),
                    cancellationToken)
                    .GetAwaiter()
                    .GetResult();

                return new MultiProviderGenerationResult(
                    ProviderUsed: AiProviderType.GitHubCopilot,
                    GeneratedContent: content,
                    ResolvedModel: modelId,
                    ResolvedApiKey: request.ApiKey,
                    UsedLiveProvider: true);
            }

            case AiProviderType.OpenAiGateway:
            {
                var gatewayConfig = ResolveOpenAiGatewayConfig(
                    explicitApiKey: request.ApiKey,
                    explicitBaseUrl: request.GatewayBaseUrl,
                    persistedBaseUrl: request.PersistedGatewayBaseUrl,
                    explicitWireApi: request.GatewayWireApi,
                    persistedWireApi: request.PersistedGatewayWireApi);

                var modelId = ResolveOpenAiModelId(request.ModelName, gatewayConfig);

                if (!request.LiveEnabled)
                {
                    LogEvents.OpenAiGatewayFallback(_logger, "Offline mode active (--offline / --live off).");
                    return new MultiProviderGenerationResult(
                        ProviderUsed: AiProviderType.OpenAiGateway,
                        GeneratedContent: null,
                        ResolvedModel: modelId,
                        ResolvedApiKey: gatewayConfig.ApiKey,
                        UsedLiveProvider: false);
                }

                if (!gatewayConfig.IsValidBaseUrl)
                {
                    throw new InvalidOperationException(gatewayConfig.ValidationError ?? "Invalid OpenAI Gateway URL.");
                }

                if (!gatewayConfig.HasApiKey)
                {
                    LogEvents.OpenAiGatewayFallback(_logger, "No OPENAI_API_KEY configured; falling back to deterministic synthesis.");
                    return new MultiProviderGenerationResult(
                        ProviderUsed: AiProviderType.OpenAiGateway,
                        GeneratedContent: null,
                        ResolvedModel: modelId,
                        ResolvedApiKey: null,
                        UsedLiveProvider: false);
                }

                ValidateRuntimeKeyPreflight(
                    AiProviderType.OpenAiGateway,
                    gatewayConfig.ApiKey!,
                    _environmentReader,
                    explicitBaseUrl: request.GatewayBaseUrl,
                    persistedBaseUrl: request.PersistedGatewayBaseUrl,
                    sourceDetail: gatewayConfig.ApiKeySourceDetail);

                var payload = _openAiGatewayClient.GenerateContentWithUsage(
                    new OpenAiGatewayGenerationRequest(
                        ModelId: modelId,
                        Prompt: promptText,
                        SystemPrompt: systemPrompt,
                        ApiKey: gatewayConfig.ApiKey,
                        BaseUrl: gatewayConfig.BaseUrl,
                        WireApi: gatewayConfig.WireApi,
                        Timeout: request.Timeout),
                    gatewayConfig,
                    cancellationToken);

                return new MultiProviderGenerationResult(
                    ProviderUsed: AiProviderType.OpenAiGateway,
                    GeneratedContent: payload.Text,
                    ResolvedModel: modelId,
                    ResolvedApiKey: gatewayConfig.ApiKey,
                    UsedLiveProvider: true,
                    TokenUsage: payload.TokenUsage);
            }

            case AiProviderType.XaiGrok:
            {
                var xaiConfig = ResolveXaiGrokConfig(
                    explicitApiKey: request.ApiKey,
                    explicitBaseUrl: request.GatewayBaseUrl,
                    persistedXaiBaseUrl: request.PersistedGatewayBaseUrl,
                    explicitWireApi: request.GatewayWireApi,
                    persistedWireApi: request.PersistedGatewayWireApi);

                var modelId = ResolveXaiModelId(request.ModelName);

                if (!request.LiveEnabled)
                {
                    LogEvents.OpenAiGatewayFallback(_logger, "Offline mode active for xAI Grok (--offline / --live off).");
                    return new MultiProviderGenerationResult(
                        ProviderUsed: AiProviderType.XaiGrok,
                        GeneratedContent: null,
                        ResolvedModel: modelId,
                        ResolvedApiKey: xaiConfig.ApiKey,
                        UsedLiveProvider: false);
                }

                if (!xaiConfig.IsValidBaseUrl)
                {
                    throw new InvalidOperationException(xaiConfig.ValidationError ?? "Invalid xAI Grok URL.");
                }

                if (!xaiConfig.HasApiKey)
                {
                    LogEvents.OpenAiGatewayFallback(_logger, "No XAI_API_KEY configured; falling back to deterministic synthesis.");
                    return new MultiProviderGenerationResult(
                        ProviderUsed: AiProviderType.XaiGrok,
                        GeneratedContent: null,
                        ResolvedModel: modelId,
                        ResolvedApiKey: null,
                        UsedLiveProvider: false);
                }

                ValidateRuntimeKeyPreflight(
                    AiProviderType.XaiGrok,
                    xaiConfig.ApiKey!,
                    _environmentReader,
                    explicitBaseUrl: request.GatewayBaseUrl,
                    persistedBaseUrl: request.PersistedGatewayBaseUrl,
                    sourceDetail: xaiConfig.ApiKeySourceDetail);

                var payload = _openAiGatewayClient.GenerateContentWithUsage(
                    new OpenAiGatewayGenerationRequest(
                        ModelId: modelId,
                        Prompt: promptText,
                        SystemPrompt: systemPrompt,
                        ApiKey: xaiConfig.ApiKey,
                        BaseUrl: xaiConfig.BaseUrl,
                        WireApi: xaiConfig.WireApi,
                        ProviderDisplayName: "xAI Grok API",
                        Timeout: request.Timeout),
                    xaiConfig,
                    cancellationToken);

                return new MultiProviderGenerationResult(
                    ProviderUsed: AiProviderType.XaiGrok,
                    GeneratedContent: payload.Text,
                    ResolvedModel: modelId,
                    ResolvedApiKey: xaiConfig.ApiKey,
                    UsedLiveProvider: true,
                    TokenUsage: payload.TokenUsage);
            }

            case AiProviderType.AzureOpenAi:
            {
                var azureEndpoint = _environmentReader("AZURE_OPENAI_ENDPOINT")?.Trim();
                var envAzureKey = _environmentReader("AZURE_OPENAI_API_KEY")?.Trim();
                var azureKey = !string.IsNullOrWhiteSpace(request.ApiKey)
                    ? request.ApiKey.Trim()
                    : envAzureKey;
                var copilotDiag = _copilotGateway.InspectDiagnostics();

                if (request.LiveEnabled &&
                    !string.IsNullOrWhiteSpace(azureEndpoint) &&
                    !string.IsNullOrWhiteSpace(azureKey) &&
                    copilotDiag.RuntimeAvailable)
                {
                    var isOpenAiV1 = azureEndpoint.TrimEnd('/').EndsWith("/openai/v1", StringComparison.OrdinalIgnoreCase);
                    var modelId = string.IsNullOrWhiteSpace(request.ModelName)
                        ? _environmentReader("AZURE_OPENAI_DEPLOYMENT")?.Trim() ?? "gpt-4o"
                        : request.ModelName.Trim();

                    var content = _copilotGateway.GenerateContentAsync(
                        new CopilotGenerationRequest(
                            Prompt: promptText,
                            SystemPrompt: systemPrompt,
                            ModelId: modelId,
                            WorkingDirectory: request.WorkingDirectory,
                            Byok: new CopilotByokOptions(
                                Type: isOpenAiV1 ? "openai" : "azure",
                                BaseUrl: azureEndpoint,
                                ApiKey: azureKey,
                                WireApi: isOpenAiV1 ? "responses" : null,
                                AzureApiVersion: _environmentReader("AZURE_OPENAI_API_VERSION")?.Trim() ?? (isOpenAiV1 ? null : "2024-10-21")),
                            Timeout: request.Timeout),
                        cancellationToken)
                        .GetAwaiter()
                        .GetResult();

                    return new MultiProviderGenerationResult(
                        ProviderUsed: AiProviderType.AzureOpenAi,
                        GeneratedContent: content,
                        ResolvedModel: modelId,
                        ResolvedApiKey: azureKey,
                        UsedLiveProvider: true);
                }

                // Direct HTTP OpenAI Gateway fallback for Azure OpenAI when AZURE_OPENAI_ENDPOINT + AZURE_OPENAI_API_KEY
                // are configured without requiring the external Copilot CLI runtime.
                if (request.LiveEnabled &&
                    !string.IsNullOrWhiteSpace(azureEndpoint) &&
                    !string.IsNullOrWhiteSpace(envAzureKey))
                {
                    var azureGatewayConfig = ResolveOpenAiGatewayConfig(
                        explicitApiKey: request.ApiKey,
                        explicitBaseUrl: request.GatewayBaseUrl,
                        persistedBaseUrl: request.PersistedGatewayBaseUrl,
                        explicitWireApi: request.GatewayWireApi,
                        persistedWireApi: request.PersistedGatewayWireApi,
                        preferAzureEnvironment: true);

                    if (azureGatewayConfig.IsConfiguredForLive)
                    {
                        ValidateRuntimeKeyPreflight(
                            AiProviderType.AzureOpenAi,
                            azureGatewayConfig.ApiKey!,
                            _environmentReader,
                            explicitBaseUrl: request.GatewayBaseUrl,
                            persistedBaseUrl: request.PersistedGatewayBaseUrl,
                            sourceDetail: azureGatewayConfig.ApiKeySourceDetail);

                        var modelId = string.IsNullOrWhiteSpace(request.ModelName)
                            ? _environmentReader("AZURE_OPENAI_DEPLOYMENT")?.Trim() ?? "gpt-4o"
                            : request.ModelName.Trim();

                        var payload = _openAiGatewayClient.GenerateContentWithUsage(
                            new OpenAiGatewayGenerationRequest(
                                ModelId: modelId,
                                Prompt: promptText,
                                SystemPrompt: systemPrompt,
                                ApiKey: azureGatewayConfig.ApiKey,
                                BaseUrl: azureGatewayConfig.BaseUrl,
                                WireApi: azureGatewayConfig.WireApi,
                                Timeout: request.Timeout),
                            azureGatewayConfig,
                            cancellationToken);

                        return new MultiProviderGenerationResult(
                            ProviderUsed: AiProviderType.AzureOpenAi,
                            GeneratedContent: payload.Text,
                            ResolvedModel: modelId,
                            ResolvedApiKey: azureGatewayConfig.ApiKey,
                            UsedLiveProvider: true,
                            TokenUsage: payload.TokenUsage);
                    }
                }

                // Preserve mocked / deterministic fallback when Azure endpoint/key or runtime is not configured
                return new MultiProviderGenerationResult(
                    ProviderUsed: AiProviderType.AzureOpenAi,
                    GeneratedContent: null,
                    ResolvedModel: request.ModelName ?? "gpt-4o",
                    ResolvedApiKey: azureKey,
                    UsedLiveProvider: false);
            }

            case AiProviderType.AnthropicClaude:
            {
                var anthropicKey = !string.IsNullOrWhiteSpace(request.ApiKey)
                    ? request.ApiKey.Trim()
                    : _environmentReader("ANTHROPIC_API_KEY")?.Trim();
                var copilotDiag = _copilotGateway.InspectDiagnostics();

                if (request.LiveEnabled &&
                    !string.IsNullOrWhiteSpace(_environmentReader("ANTHROPIC_API_KEY")) &&
                    !string.IsNullOrWhiteSpace(anthropicKey) &&
                    copilotDiag.RuntimeAvailable)
                {
                    var modelId = string.IsNullOrWhiteSpace(request.ModelName)
                        ? "claude-sonnet-4.5"
                        : request.ModelName.Trim();

                    var content = _copilotGateway.GenerateContentAsync(
                        new CopilotGenerationRequest(
                            Prompt: promptText,
                            SystemPrompt: systemPrompt,
                            ModelId: modelId,
                            WorkingDirectory: request.WorkingDirectory,
                            Byok: new CopilotByokOptions(
                                Type: "anthropic",
                                BaseUrl: _environmentReader("ANTHROPIC_BASE_URL")?.Trim() ?? "https://api.anthropic.com",
                                ApiKey: anthropicKey),
                            Timeout: request.Timeout),
                        cancellationToken)
                        .GetAwaiter()
                        .GetResult();

                    return new MultiProviderGenerationResult(
                        ProviderUsed: AiProviderType.AnthropicClaude,
                        GeneratedContent: content,
                        ResolvedModel: modelId,
                        ResolvedApiKey: anthropicKey,
                        UsedLiveProvider: true);
                }

                return new MultiProviderGenerationResult(
                    ProviderUsed: AiProviderType.AnthropicClaude,
                    GeneratedContent: null,
                    ResolvedModel: request.ModelName ?? "claude-sonnet-4.5",
                    ResolvedApiKey: anthropicKey,
                    UsedLiveProvider: false);
            }

            case AiProviderType.GoogleGemini:
            {
                if (!request.LiveEnabled)
                {
                    return new MultiProviderGenerationResult(
                        ProviderUsed: AiProviderType.GoogleGemini,
                        GeneratedContent: null,
                        ResolvedModel: request.ModelName,
                        ResolvedApiKey: request.ApiKey,
                        UsedLiveProvider: false);
                }

                ValidateRuntimeKeyPreflight(AiProviderType.GoogleGemini, request.ApiKey ?? string.Empty, _environmentReader);

                var modelId = string.IsNullOrWhiteSpace(request.ModelName)
                    ? RuntimeEnvironmentService.DefaultGeminiModel
                    : request.ModelName.Trim();
                var payload = _geminiApiClient.GenerateContentWithUsage(
                    request.ApiKey!,
                    modelId,
                    promptText,
                    cancellationToken,
                    request.Timeout);

                return new MultiProviderGenerationResult(
                    ProviderUsed: AiProviderType.GoogleGemini,
                    GeneratedContent: payload.Text,
                    ResolvedModel: modelId,
                    ResolvedApiKey: request.ApiKey,
                    UsedLiveProvider: true,
                    TokenUsage: payload.TokenUsage);
            }

            default:
                return new MultiProviderGenerationResult(
                    ProviderUsed: AiProviderType.ManualPrompt,
                    GeneratedContent: null,
                    ResolvedModel: request.ModelName,
                    ResolvedApiKey: request.ApiKey,
                    UsedLiveProvider: false);
        }
    }

    public IReadOnlyList<ProviderAvailability> InspectProviderMatrix(
        GeminiSecretResolution geminiSecret,
        AiProviderType activeProvider,
        bool liveEnabled) =>
        InspectProviderMatrix(geminiSecret, activeProvider, liveEnabled, explicitApiKey: null);

    public IReadOnlyList<ProviderAvailability> InspectProviderMatrix(
        GeminiSecretResolution geminiSecret,
        AiProviderType activeProvider,
        bool liveEnabled,
        string? explicitApiKey,
        string? explicitOpenAiBaseUrl = null,
        string? persistedOpenAiBaseUrl = null,
        string? explicitOpenAiWireApi = null,
        string? persistedOpenAiWireApi = null,
        string? persistedXaiBaseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(geminiSecret);

        var copilotDiag = _copilotGateway.InspectDiagnostics();
        var openAiGatewayKeyOverride = activeProvider == AiProviderType.OpenAiGateway ? explicitApiKey : null;
        var openAiDiag = ResolveOpenAiGatewayConfig(
            explicitApiKey: openAiGatewayKeyOverride,
            explicitBaseUrl: explicitOpenAiBaseUrl,
            persistedBaseUrl: persistedOpenAiBaseUrl,
            explicitWireApi: explicitOpenAiWireApi,
            persistedWireApi: persistedOpenAiWireApi);

        var xaiKeyOverride = activeProvider == AiProviderType.XaiGrok ? explicitApiKey : null;
        var xaiUrlOverride = activeProvider == AiProviderType.XaiGrok ? explicitOpenAiBaseUrl : null;
        var xaiDiag = ResolveXaiGrokConfig(
            explicitApiKey: xaiKeyOverride,
            explicitBaseUrl: xaiUrlOverride,
            persistedXaiBaseUrl: persistedXaiBaseUrl,
            explicitWireApi: activeProvider == AiProviderType.XaiGrok ? explicitOpenAiWireApi : null,
            persistedWireApi: persistedOpenAiWireApi);

        var azureEndpoint = _environmentReader(OpenAiGatewayClient.AzureEndpointEnvVar)?.Trim();
        var azureKey = _environmentReader(OpenAiGatewayClient.AzureApiKeyEnvVar)?.Trim();
        var anthropicKey = _environmentReader("ANTHROPIC_API_KEY")?.Trim();
        var azureEndpointConfigured = !string.IsNullOrWhiteSpace(azureEndpoint);
        var azureKeyConfigured = !string.IsNullOrWhiteSpace(azureKey);
        var anthropicKeyConfigured = !string.IsNullOrWhiteSpace(anthropicKey);

        var (copilotTokenVar, copilotTokenVal) = ResolveCopilotTokenEnv();
        var copilotDetail = copilotTokenVar is not null
            ? $"{copilotDiag.Summary} | {copilotTokenVar} [{GeminiSecretProvider.MaskKey(copilotTokenVal)}]"
            : copilotDiag.Summary;

        var openAiIsReady = !liveEnabled || openAiDiag.IsConfiguredForLive;
        var openAiMode = !liveEnabled
            ? "Offline"
            : !openAiDiag.IsValidBaseUrl
                ? "Invalid URL"
                : openAiDiag.HasApiKey
                    ? "Live API"
                    : "Needs Key";
        var openAiDetail = !openAiDiag.IsValidBaseUrl
            ? openAiDiag.ValidationError!
            : openAiDiag.HasApiKey
                ? $"{openAiDiag.ApiKeySourceDetail} [{openAiDiag.MaskedApiKey}] -> {openAiDiag.BaseUrl} ({openAiDiag.WireApiCode})"
                : openAiDiag.IsCustomBaseUrl
                    ? $"Gateway {openAiDiag.BaseUrl} ({openAiDiag.WireApiCode}) ready; set OPENAI_API_KEY (or --offline)"
                    : "Set OPENAI_API_KEY (+ optional OPENAI_BASE_URL, or --offline)";

        var xaiIsReady = !liveEnabled || xaiDiag.IsConfiguredForLive;
        var xaiMode = !liveEnabled
            ? "Offline"
            : !xaiDiag.IsValidBaseUrl
                ? "Invalid URL"
                : xaiDiag.HasApiKey
                    ? "Live API"
                    : "Needs Key";
        var xaiDetail = !xaiDiag.IsValidBaseUrl
            ? xaiDiag.ValidationError!
            : xaiDiag.HasApiKey
                ? $"{xaiDiag.ApiKeySourceDetail} [{xaiDiag.MaskedApiKey}] -> {xaiDiag.BaseUrl} ({xaiDiag.WireApiCode})"
                : $"Set XAI_API_KEY from {ApiKeyManagementService.XaiApiKeysUrl} (or pass --offline)";

        var azureLiveByok = azureEndpointConfigured && azureKeyConfigured && copilotDiag.RuntimeAvailable;
        var azureLiveDirect = azureEndpointConfigured && azureKeyConfigured && !copilotDiag.RuntimeAvailable;
        var azureReady = azureLiveByok || azureLiveDirect;
        var azureMode = azureLiveByok
            ? "BYOK Live"
            : azureLiveDirect
                ? (liveEnabled ? "Direct HTTP" : "Offline")
                : "Mock Fallback";
        var maskedAzureKey = GeminiSecretProvider.MaskKey(azureKey);
        var azureDetail = azureLiveByok
            ? $"AZURE_OPENAI_ENDPOINT configured [{maskedAzureKey}] (Copilot SDK BYOK)"
            : azureLiveDirect
                ? $"Direct OpenAI Gateway HTTP [{maskedAzureKey}] -> {azureEndpoint}"
                : azureEndpointConfigured
                    ? "AZURE_OPENAI_ENDPOINT set (needs AZURE_OPENAI_API_KEY)"
                    : azureKeyConfigured
                        ? $"AZURE_OPENAI_API_KEY [{maskedAzureKey}] configured (set AZURE_OPENAI_ENDPOINT for live HTTP)"
                        : "Mocked unless AZURE_OPENAI_ENDPOINT + AZURE_OPENAI_API_KEY set";

        var maskedAnthropicKey = GeminiSecretProvider.MaskKey(anthropicKey);
        var anthropicDetail = anthropicKeyConfigured
            ? copilotDiag.RuntimeAvailable
                ? $"ANTHROPIC_API_KEY [{maskedAnthropicKey}] configured (Copilot SDK BYOK)"
                : $"ANTHROPIC_API_KEY [{maskedAnthropicKey}] configured (needs Copilot CLI for BYOK live)"
            : "Mocked unless ANTHROPIC_API_KEY + Copilot CLI set";

        return
        [
            new ProviderAvailability(
                Provider: AiProviderType.GoogleGemini,
                Code: "gemini",
                DisplayName: "Google Gemini REST",
                IsReady: geminiSecret.IsConfigured || !liveEnabled,
                Mode: liveEnabled ? (geminiSecret.IsConfigured ? "Live API" : "Needs Key") : "Offline",
                Detail: geminiSecret.IsConfigured
                    ? $"{geminiSecret.SourceDetail} [{geminiSecret.MaskedKey}]"
                    : "Set GEMINI_API_KEY (or pass --offline)"),

            new ProviderAvailability(
                Provider: AiProviderType.GitHubCopilot,
                Code: "copilot-sdk",
                DisplayName: "GitHub Copilot SDK",
                IsReady: copilotDiag.RuntimeAvailable,
                Mode: copilotDiag.RuntimeAvailable
                    ? (copilotDiag.ByokConfigured ? "SDK + BYOK" : "SDK Ready")
                    : "CLI Missing",
                Detail: copilotDetail),

            new ProviderAvailability(
                Provider: AiProviderType.OpenAiGateway,
                Code: "openai",
                DisplayName: "OpenAI Gateway API",
                IsReady: openAiIsReady,
                Mode: openAiMode,
                Detail: openAiDetail),

            new ProviderAvailability(
                Provider: AiProviderType.XaiGrok,
                Code: "grok",
                DisplayName: "xAI Grok API",
                IsReady: xaiIsReady,
                Mode: xaiMode,
                Detail: xaiDetail),

            new ProviderAvailability(
                Provider: AiProviderType.AzureOpenAi,
                Code: "azure",
                DisplayName: "Azure OpenAI / Foundry",
                IsReady: azureReady,
                Mode: azureMode,
                Detail: azureDetail),

            new ProviderAvailability(
                Provider: AiProviderType.AnthropicClaude,
                Code: "claude",
                DisplayName: "Anthropic Claude",
                IsReady: anthropicKeyConfigured && copilotDiag.RuntimeAvailable,
                Mode: anthropicKeyConfigured && copilotDiag.RuntimeAvailable ? "BYOK Live" : "Mock Fallback",
                Detail: anthropicDetail),

            new ProviderAvailability(
                Provider: AiProviderType.ManualPrompt,
                Code: "manual",
                DisplayName: "Manual Prompt (Markdown)",
                IsReady: true,
                Mode: activeProvider == AiProviderType.ManualPrompt ? "Active" : "Always Ready",
                Detail: "Renders prompt Markdown + deterministic baseline draft")
        ];
    }

    private (string? VarName, string? Value) ResolveCopilotTokenEnv()
    {
        foreach (var varName in new[]
        {
            GitHubCopilotSdkGateway.CopilotTokenEnvVar,
            GitHubCopilotSdkGateway.GitHubTokenEnvVar,
            GitHubCopilotSdkGateway.GhTokenEnvVar
        })
        {
            var val = _environmentReader(varName);
            if (!string.IsNullOrWhiteSpace(val))
            {
                return (varName, val.Trim());
            }
        }

        return (null, null);
    }

    private string ResolveOpenAiModelId(string? requestModelName, OpenAiGatewayConfiguration gatewayConfig)
    {
        if (!string.IsNullOrWhiteSpace(requestModelName))
        {
            return requestModelName.Trim();
        }

        var envModel = _environmentReader(RuntimeEnvironmentService.OpenAiModelEnvVar)?.Trim();
        if (!string.IsNullOrWhiteSpace(envModel))
        {
            return envModel;
        }

        if (gatewayConfig.BaseUrlSource.Contains(OpenAiGatewayClient.AzureEndpointEnvVar, StringComparison.Ordinal))
        {
            var azureDeployment = _environmentReader(OpenAiGatewayClient.AzureDeploymentEnvVar)?.Trim();
            if (!string.IsNullOrWhiteSpace(azureDeployment))
            {
                return azureDeployment;
            }
        }

        return RuntimeEnvironmentService.DefaultOpenAiModel;
    }

    private string ResolveXaiModelId(string? requestModelName)
    {
        if (!string.IsNullOrWhiteSpace(requestModelName))
        {
            return requestModelName.Trim();
        }

        var envModel = _environmentReader(RuntimeEnvironmentService.XaiModelEnvVar)?.Trim();
        if (!string.IsNullOrWhiteSpace(envModel))
        {
            return envModel;
        }

        var grokEnvModel = _environmentReader(RuntimeEnvironmentService.GrokModelEnvVar)?.Trim();
        if (!string.IsNullOrWhiteSpace(grokEnvModel))
        {
            return grokEnvModel;
        }

        return RuntimeEnvironmentService.DefaultXaiModel;
    }

    public static void ValidateRuntimeKeyPreflight(
        AiProviderType provider,
        string apiKey,
        Func<string, string?>? environmentReader = null,
        string? explicitBaseUrl = null,
        string? persistedBaseUrl = null,
        string? sourceDetail = null)
    {
        if (provider is AiProviderType.ManualPrompt or AiProviderType.GitHubCopilot)
        {
            return;
        }

        var validation = ApiKeyManagementService.ValidateKeyFormat(
            provider,
            apiKey,
            environmentReader,
            explicitBaseUrl,
            persistedBaseUrl);
        if (validation.IsValid)
        {
            return;
        }

        var metadata = ApiKeyManagementService.GetMetadata(provider);
        var message = validation.ErrorMessage ?? $"Invalid {metadata.DisplayName} API key [{validation.MaskedKey}].";
        if (validation.IsCrossProviderMismatch)
        {
            message = $"{message} Expected: {metadata.ExpectedFormatHint}";
        }

        if (!string.IsNullOrWhiteSpace(sourceDetail) &&
            !message.Contains(sourceDetail, StringComparison.OrdinalIgnoreCase))
        {
            message = $"{message} (Source: {sourceDetail})";
        }

        var baseHint = string.IsNullOrWhiteSpace(validation.ActionableHint)
            ? $"Obtain a valid key from {metadata.KeyPortalUrl}."
            : validation.ActionableHint;
        var fullHint = $"{baseHint} Update via 'backlog keys set {metadata.Code}' ({metadata.KeyPortalUrl}) or rerun with '--offline'.";

        throw new ApiKeyValidationException(message, fullHint);
    }
}
