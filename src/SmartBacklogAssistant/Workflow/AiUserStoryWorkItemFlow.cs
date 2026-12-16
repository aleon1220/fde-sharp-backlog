using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;

namespace SmartBacklogAssistant.Workflow;

public sealed record WorkflowOptions(
    string InputFilePath,
    string PromptFilePath,
    string? ProviderInput = null,
    string? ApiKey = null,
    string? BacklogTypeInput = null,
    string? OutputDirectory = null,
    bool NonInteractive = false,
    string? ModelName = null,
    string? WorkspaceRoot = null,
    string? GoalTitle = null,
    bool ForceMenu = false,
    bool? JsonFileOut = null,
    bool? GeminiLive = null,
    bool ListGeminiModels = false,
    bool CombinedOutput = false,
    string? Subcommand = null,
    bool DryRun = false,
    bool ShowDoctorStatus = false,
    bool ShowVersion = false,
    string? CliTheme = null,
    string? GoalContext = null,
    bool WebSearchGrounding = false,
    string? RefinementFeedback = null,
    string? PreviousDraftContext = null,
    bool? ExpandGoalContext = null,
    bool Verbose = false,
    bool ShowAlternatives = false,
    OutcomeVerbosity Verbosity = OutcomeVerbosity.Balanced,
    string? LogLevelInput = null,
    string? LogFormatInput = null,
    bool Quiet = false,
    string? OpenAiBaseUrl = null,
    string? OpenAiWireApi = null,
    string? PersistedOpenAiBaseUrl = null,
    string? PersistedOpenAiWireApi = null,
    string? PersistedXaiBaseUrl = null,
    bool StrictEgress = false,
    bool AllowSensitive = false,
    bool? CanonicalLatestPointer = null,
    bool VerifyStatus = false,
    int? TimeoutSeconds = null,
    int? PersistedTimeoutSeconds = null,
    string? FallbackProviderInput = null,
    int? CircuitBreakerThresholdOverride = null,
    TimeSpan? TimeoutOverride = null,
    bool ShowMetrics = false,
    string? AuditOutputPath = null,
    bool MultiStory = false,
    string? PromptRepository = null,
    string? PromptBranch = null,
    bool RefreshPrompts = false,
    string? PromptSourceMode = null,
    string? PromptReference = null);

public sealed class AiUserStoryWorkItemFlow
{
    private const string DefaultGoalExpandFallbackTemplate = """
        # AI User Story Work Item Flow — Creative Goal-to-Notes Expansion (Step 1)
        Apply User Story creation principles (INVEST) and domain creativity to turn this Goal into structured discovery context, an enhanced title, a User Story, a checklist, and 3 intuitive Title & Description alternatives.
        {{RAW_DATA}}
        """;

    internal static readonly JsonSerializerOptions TicketJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static bool TryDeserializeTicketJson(string jsonContent, out JiraBacklogTicket? ticket)
    {
        ticket = null;
        if (string.IsNullOrWhiteSpace(jsonContent))
        {
            return false;
        }

        try
        {
            ticket = JsonSerializer.Deserialize<JiraBacklogTicket>(jsonContent, TicketJsonOptions);
            return ticket is not null &&
                   (!string.IsNullOrWhiteSpace(ticket.Title) || !string.IsNullOrWhiteSpace(ticket.FormattedMarkdown));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private readonly RawDataCollector _collector;
    private readonly PromptTemplateService _promptService;
    private readonly AiModelOrchestrator _orchestrator;
    private readonly JiraBacklogFormatter _formatter;
    private readonly RuntimeEnvironmentService _runtimeEnvService;
    private readonly GeminiSecretProvider _secretProvider;
    private readonly GeminiApiClient _geminiApiClient;
    private readonly AiProviderOrchestrator _providerOrchestrator;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<AiUserStoryWorkItemFlow> _logger;
    private readonly SecretRedactor? _secretRedactor;
    private readonly TimeProvider _timeProvider;
    private readonly ExternalPromptRepositoryService _externalPromptRepositoryService;

    public AiUserStoryWorkItemFlow(
        RawDataCollector collector,
        PromptTemplateService promptService,
        AiModelOrchestrator orchestrator,
        JiraBacklogFormatter formatter,
        RuntimeEnvironmentService? runtimeEnvService = null,
        GeminiSecretProvider? secretProvider = null,
        GeminiApiClient? geminiApiClient = null,
        AiProviderOrchestrator? providerOrchestrator = null,
        ILoggerFactory? loggerFactory = null,
        OpenAiGatewayClient? openAiGatewayClient = null,
        TimeProvider? timeProvider = null,
        ExternalPromptRepositoryService? externalPromptRepositoryService = null)
    {
        _collector = collector ?? throw new ArgumentNullException(nameof(collector));
        _promptService = promptService ?? throw new ArgumentNullException(nameof(promptService));
        _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
        _formatter = formatter ?? throw new ArgumentNullException(nameof(formatter));
        _runtimeEnvService = runtimeEnvService ?? new RuntimeEnvironmentService();
        _secretProvider = secretProvider ?? new GeminiSecretProvider();
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<AiUserStoryWorkItemFlow>();
        _secretRedactor = (_loggerFactory as StderrLoggerFactory)?.Redactor;
        _geminiApiClient = geminiApiClient ?? new GeminiApiClient(logger: _loggerFactory.CreateLogger<GeminiApiClient>());
        _providerOrchestrator = providerOrchestrator ?? new AiProviderOrchestrator(
            _geminiApiClient,
            loggerFactory: _loggerFactory,
            openAiGatewayClient: openAiGatewayClient);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _externalPromptRepositoryService = externalPromptRepositoryService ?? new ExternalPromptRepositoryService(
            timeProvider: _timeProvider,
            secretRedactor: _secretRedactor,
            logger: _loggerFactory.CreateLogger<ExternalPromptRepositoryService>());
    }

    public string? LastSelectedModel { get; private set; }

    public string? LastResolvedApiKey { get; private set; }

    public string? LastWebResearchFindings { get; private set; }

    public string? LastComposedPrompt { get; private set; }

    public string? LastPromptSource { get; private set; }

    public ProcessedOutcome? LastOutcome { get; private set; }

    public IReadOnlyList<ProcessedOutcome> LastExtractedOutcomes { get; private set; } = [];

    public BatchCircuitBreakerSummary? LastBatchCircuitBreakerSummary { get; private set; }

    public RunAuditManifest? LastRunAuditManifest { get; private set; }

    public IReadOnlyList<JiraBacklogTicket> LastGeneratedTickets { get; private set; } = [];

    public IReadOnlyList<string> LastMarkdownDocuments { get; private set; } = [];

    public string? LastSupplementalUserStory { get; private set; }

    public string? LastSupplementalDescription { get; private set; }

    public AiProviderOrchestrator ProviderOrchestrator => _providerOrchestrator;

    public TimeSpan ResolveEffectiveTimeout(WorkflowOptions? options = null) =>
        AiHttpClientFactory.ResolveEffectiveTimeout(
            options?.TimeoutSeconds,
            options?.PersistedTimeoutSeconds,
            _providerOrchestrator.EnvironmentReader,
            explicitOverride: options?.TimeoutOverride);

    public IReadOnlyList<GeminiModel> ListGeminiModels(
        string apiKey,
        CancellationToken cancellationToken = default,
        TimeSpan? requestTimeout = null) =>
        _geminiApiClient.ListGenerateContentModels(apiKey, cancellationToken, requestTimeout);

    public GeminiModelCatalogResult ListGeminiModelCatalog(
        string apiKey,
        CancellationToken cancellationToken = default,
        TimeSpan? requestTimeout = null) =>
        _geminiApiClient.ListModelCatalog(apiKey, cancellationToken, requestTimeout);

    public IReadOnlyList<CopilotModelDescriptor> ListCopilotModels(
        string? gitHubToken = null,
        CancellationToken cancellationToken = default,
        TimeSpan? requestTimeout = null) =>
        _providerOrchestrator.CopilotGateway.ListModelsAsync(gitHubToken, cancellationToken, requestTimeout).GetAwaiter().GetResult();

    public OpenAiModelCatalogResult ListOpenAiModelCatalog(
        string? apiKey = null,
        string? explicitBaseUrl = null,
        string? persistedBaseUrl = null,
        CancellationToken cancellationToken = default,
        TimeSpan? requestTimeout = null)
    {
        var config = _providerOrchestrator.ResolveOpenAiGatewayConfig(
            explicitApiKey: apiKey,
            explicitBaseUrl: explicitBaseUrl,
            persistedBaseUrl: persistedBaseUrl);
        return _providerOrchestrator.OpenAiGateway.ListModelCatalog(config, cancellationToken, requestTimeout);
    }

    public OpenAiModelCatalogResult ListXaiModelCatalog(
        string? apiKey = null,
        string? explicitBaseUrl = null,
        string? persistedXaiBaseUrl = null,
        CancellationToken cancellationToken = default,
        TimeSpan? requestTimeout = null)
    {
        var config = _providerOrchestrator.ResolveXaiGrokConfig(
            explicitApiKey: apiKey,
            explicitBaseUrl: explicitBaseUrl,
            persistedXaiBaseUrl: persistedXaiBaseUrl);
        return _providerOrchestrator.OpenAiGateway.ListModelCatalog(config, cancellationToken, requestTimeout);
    }

    public JiraBacklogTicket Execute(
        WorkflowOptions options,
        TextReader input,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        var tickets = ExecuteCore(options, input, output, out _, cancellationToken: cancellationToken);
        return tickets[0];
    }

    public IReadOnlyList<JiraBacklogTicket> ExecuteDraftPreview(
        WorkflowOptions options,
        TextReader input,
        TextWriter output,
        out ProcessedOutcome outcome,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ExecuteCore(
            options with { DryRun = true, OutputDirectory = null, ShowAlternatives = true },
            input,
            output,
            out outcome,
            simplifiedInteractivePreview: true,
            cancellationToken: cancellationToken);
    }

    public IReadOnlyList<JiraBacklogTicket> ReformatOutcome(
        ProcessedOutcome outcome,
        string? backlogTypeInput,
        bool combinedOutput,
        OutcomeVerbosity verbosity = OutcomeVerbosity.Balanced)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        var isCombinedType = combinedOutput ||
                             string.Equals(backlogTypeInput?.Trim(), "both", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(backlogTypeInput?.Trim(), "all", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(backlogTypeInput?.Trim(), "3", StringComparison.OrdinalIgnoreCase);

        if (isCombinedType)
        {
            return
            [
                _formatter.Format(outcome, BacklogType.Type01, verbosity),
                _formatter.Format(outcome, BacklogType.Type02, verbosity)
            ];
        }

        var resolvedType = _formatter.ResolveBacklogType(backlogTypeInput);
        return [_formatter.Format(outcome, resolvedType, verbosity)];
    }

    public IReadOnlyList<string> PersistTickets(
        IReadOnlyList<JiraBacklogTicket> tickets,
        string outputDirectory,
        bool jsonFileOut,
        TextWriter output,
        string? cliTheme = null,
        bool canonicalLatestPointer = false)
    {
        ArgumentNullException.ThrowIfNull(tickets);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(output);

        var colorWriter = new ConsoleColorWriter(output, theme: ConsoleColorWriter.ResolveTheme(cliTheme));
        var timestamp = _timeProvider.GetLocalNow();
        var savedMdPaths = new List<string>(tickets.Count);
        foreach (var ticket in tickets)
        {
            savedMdPaths.Add(SaveTicketArtifacts(ticket, outputDirectory, jsonFileOut, colorWriter, timestamp, canonicalLatestPointer));
        }

        return savedMdPaths;
    }

    public static string FormatOutcomeContext(ProcessedOutcome outcome, string? webResearchFindings = null)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Title: {outcome.Title}");
        sb.AppendLine($"Description: {outcome.Description}");
        if (!string.IsNullOrWhiteSpace(outcome.UserStory) &&
            !outcome.UserStory.Equals("Not specified in discovery notes.", StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine($"User Story: {outcome.UserStory}");
        }

        for (var i = 0; i < outcome.Scenarios.Count; i++)
        {
            var s = outcome.Scenarios[i];
            sb.AppendLine($"Scenario {i + 1}: Given {s.Given} | When {s.When} | Then {s.Then}");
        }

        if (!string.IsNullOrWhiteSpace(webResearchFindings))
        {
            sb.AppendLine();
            sb.AppendLine("Web Research Findings:");
            sb.AppendLine(webResearchFindings.Trim());
        }

        return sb.ToString().TrimEnd();
    }

    private IReadOnlyList<JiraBacklogTicket> ExecuteCore(
        WorkflowOptions options,
        TextReader input,
        TextWriter output,
        out ProcessedOutcome outcome,
        bool simplifiedInteractivePreview = false,
        CancellationToken cancellationToken = default,
        bool resetBatchSummary = true,
        bool emitAuditAndMetrics = true,
        string? runIdOverride = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        cancellationToken.ThrowIfCancellationRequested();

        if (resetBatchSummary)
        {
            LastBatchCircuitBreakerSummary = null;
        }

        if (emitAuditAndMetrics)
        {
            LastRunAuditManifest = null;
        }

        if (!string.IsNullOrWhiteSpace(options.FallbackProviderInput))
        {
            _ = BatchCircuitBreaker.ParseFallbackTarget(options.FallbackProviderInput);
        }

        var effectiveTimeout = ResolveEffectiveTimeout(options);

        if (string.IsNullOrWhiteSpace(options.GoalTitle) && Directory.Exists(options.InputFilePath))
        {
            var resolveSw = System.Diagnostics.Stopwatch.StartNew();
            var directoryFiles = _collector.GetInputFilesFromDirectory(options.InputFilePath);
            resolveSw.Stop();

            if (directoryFiles.Count == 0)
            {
                throw new FileNotFoundException($"No raw input files (.txt or .md) found in directory '{options.InputFilePath}'.", options.InputFilePath);
            }

            var batchColor = new ConsoleColorWriter(
                output,
                theme: ConsoleColorWriter.ResolveTheme(options.CliTheme));

            if (directoryFiles.Count == 1)
            {
                TerminalUx.WriteStepDone(batchColor, "Resolved", $"1 queued input file ({Path.GetFileName(directoryFiles[0])})", resolveSw.Elapsed);
            }
            else
            {
                TerminalUx.WriteStepDone(batchColor, "Resolved", $"{directoryFiles.Count} queued input files", resolveSw.Elapsed);
                var batchTicket = ExecuteDirectoryBatch(directoryFiles, options, input, output, cancellationToken);
                outcome = LastOutcome!;
                return LastGeneratedTickets.Count > 0 ? LastGeneratedTickets : [batchTicket];
            }
        }

        var executionStopwatch = System.Diagnostics.Stopwatch.StartNew();
        var colorWriter = new ConsoleColorWriter(
            output,
            theme: ConsoleColorWriter.ResolveTheme(options.CliTheme));

        // Runtime execution defaults to Google Gemini with a Gemini API Key unless another provider is explicitly requested.
        var provider = string.IsNullOrWhiteSpace(options.ProviderInput)
            ? AiProviderType.GoogleGemini
            : _orchestrator.ResolveProvider(options.ProviderInput);

        var sourceType = !string.IsNullOrWhiteSpace(options.GoalTitle) ? "goal" : "file";
        var modeLabel = options.GeminiLive == false ? "offline" : (options.GeminiLive == true ? "live" : "default");
        var runId = string.IsNullOrWhiteSpace(runIdOverride)
            ? Guid.NewGuid().ToString("N")
            : runIdOverride;

        var stageMetrics = new List<StageLatencyMetric>(5);
        var activeStage = "Collect";
        var activeStageStartedUtc = _timeProvider.GetUtcNow();
        var activeStageStopwatch = System.Diagnostics.Stopwatch.StartNew();
        var auditPromptSource = SanitizePromptSource(options.PromptFilePath);
        var auditPromptHashSource = _promptService.TryLoadTemplate(options.PromptFilePath, out var initialAuditPromptTemplate, out _)
            ? initialAuditPromptTemplate
            : auditPromptSource;
        var auditInputCharLength = 0;
        var auditPromptCharLength = 0;
        string? auditResolvedModel = options.ModelName;
        TokenUsageMetrics? aggregatedUsage = null;
        var usedLiveExpansion = false;
        var usedLiveGeneration = false;
        var writtenArtifactPaths = new List<string>();

        using var workflowScope = _logger.BeginScope(new Dictionary<string, object?>
        {
            ["runId"] = runId,
            ["provider"] = RuntimeEnvironmentService.FormatProviderCode(provider),
            ["source"] = sourceType,
            ["dryRun"] = options.DryRun
        });

        try
        {
            LogEvents.WorkflowStarted(_logger, RuntimeEnvironmentService.FormatProviderCode(provider), modeLabel, sourceType, options.DryRun);

            // Inspect OS, Build Info, Enabled AI Model, and initial secret status
            var initialSecret = _secretProvider.Resolve(provider == AiProviderType.GoogleGemini ? options.ApiKey : null);
            _secretRedactor?.RegisterSecret(initialSecret.ApiKey);
            _secretRedactor?.RegisterSecret(options.ApiKey);
            var runtimeInfo = _runtimeEnvService.Inspect(provider, options.ModelName);
            auditResolvedModel = runtimeInfo.EnabledAiModel;
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                LogEvents.RuntimeBannerLogged(_logger, _runtimeEnvService.FormatRuntimeBanner(runtimeInfo, initialSecret).TrimEnd());
            }

            // 1. Local: Collect raw data (either from Goal/Title or from InputFilePath)
            activeStage = "Collect";
            activeStageStartedUtc = _timeProvider.GetUtcNow();
            activeStageStopwatch.Restart();
            var collectSw = System.Diagnostics.Stopwatch.StartNew();
            string rawData;
            if (!string.IsNullOrWhiteSpace(options.GoalTitle))
            {
                LogEvents.WorkflowCollectStage(_logger, "goal", options.GoalTitle);

                var hasExtendedGoalContext = !string.IsNullOrWhiteSpace(options.GoalContext) ||
                                             !string.IsNullOrWhiteSpace(options.PreviousDraftContext) ||
                                             !string.IsNullOrWhiteSpace(options.RefinementFeedback);
                rawData = hasExtendedGoalContext
                    ? _collector.CollectFromGoalWithContext(
                        options.GoalTitle,
                        details: options.GoalContext,
                        previousDraftSummary: options.PreviousDraftContext,
                        refinementInstructions: options.RefinementFeedback)
                    : _collector.CollectFromGoal(options.GoalTitle);
            }
            else
            {
                LogEvents.WorkflowCollectStage(_logger, "file", options.InputFilePath);
                rawData = _collector.CollectFromFile(options.InputFilePath);
            }

            collectSw.Stop();
            activeStageStopwatch.Stop();
            stageMetrics.Add(new StageLatencyMetric(
                Stage: "Collect",
                StartedAtUtc: activeStageStartedUtc,
                EndedAtUtc: _timeProvider.GetUtcNow(),
                DurationMs: collectSw.ElapsedMilliseconds,
                Status: "ok"));
            auditInputCharLength = rawData.Length;

            LogEvents.WorkflowCollected(_logger, rawData.Length, collectSw.ElapsedMilliseconds);
            if (_logger.IsEnabled(LogLevel.Trace))
            {
                LogEvents.WorkflowRawDataTrace(_logger, rawData.Length, BuildSingleLinePreview(rawData));
            }

            var collectDetail = !string.IsNullOrWhiteSpace(options.GoalTitle)
                ? $"goal '{options.GoalTitle}'"
                : $"raw discovery context ({Path.GetFileName(options.InputFilePath)})";
            TerminalUx.WriteStepDone(colorWriter, "Collected", collectDetail, collectSw.Elapsed);
            var ingestionReport = _collector.LastIngestionReport;
            WriteIngestionNotices(colorWriter, ingestionReport);

        // 2. Local: Process & Inject Secret API Key at Runtime
        var apiKey = provider == AiProviderType.GoogleGemini ? initialSecret.ApiKey : null;
        string? interactiveApiKey = null;

        if (provider == AiProviderType.GoogleGemini && options.GeminiLive == true)
        {
            var resolvedSecret = _secretProvider.ResolveOrPrompt(
                options.ApiKey,
                input,
                output,
                options.NonInteractive);
            apiKey = resolvedSecret.ApiKey;
            LastResolvedApiKey = apiKey;
            _secretRedactor?.RegisterSecret(apiKey);
            LogEvents.SecretResolved(_logger, resolvedSecret.SourceDetail, resolvedSecret.MaskedKey);
        }
        else if (provider == AiProviderType.GoogleGemini)
        {
            apiKey = initialSecret.ApiKey;
            LogEvents.SecretResolved(_logger, initialSecret.SourceDetail, initialSecret.MaskedKey);
        }
        else if (provider == AiProviderType.GitHubCopilot)
        {
            apiKey = !string.IsNullOrWhiteSpace(options.ApiKey)
                ? options.ApiKey.Trim()
                : _providerOrchestrator.EnvironmentReader(GitHubCopilotSdkGateway.CopilotTokenEnvVar)?.Trim()
                  ?? _providerOrchestrator.EnvironmentReader(GitHubCopilotSdkGateway.GitHubTokenEnvVar)?.Trim()
                  ?? _providerOrchestrator.EnvironmentReader(GitHubCopilotSdkGateway.GhTokenEnvVar)?.Trim();
            LastResolvedApiKey = apiKey;
            _secretRedactor?.RegisterSecret(apiKey);
            var copilotSource = !string.IsNullOrWhiteSpace(options.ApiKey)
                ? "CLI Argument (--api-key)"
                : string.IsNullOrWhiteSpace(apiKey)
                    ? "Copilot runtime / env"
                    : "Environment Variable (Copilot/GitHub Token)";
            LogEvents.SecretResolved(_logger, copilotSource, GeminiSecretProvider.MaskKey(apiKey));
        }
        else if (provider == AiProviderType.OpenAiGateway)
        {
            var gatewayConfig = _providerOrchestrator.ResolveOpenAiGatewayConfig(
                explicitApiKey: options.ApiKey,
                explicitBaseUrl: options.OpenAiBaseUrl,
                persistedBaseUrl: options.PersistedOpenAiBaseUrl,
                explicitWireApi: options.OpenAiWireApi,
                persistedWireApi: options.PersistedOpenAiWireApi);
            apiKey = gatewayConfig.ApiKey;
            LastResolvedApiKey = apiKey;
            _secretRedactor?.RegisterSecret(apiKey);
            LogEvents.SecretResolved(_logger, gatewayConfig.ApiKeySourceDetail, gatewayConfig.MaskedApiKey);

            if (string.IsNullOrWhiteSpace(apiKey) && gatewayConfig.IsValidBaseUrl && !options.NonInteractive && options.GeminiLive != false)
            {
                colorWriter.WriteColored($"Enter OpenAI Gateway API key for {gatewayConfig.BaseUrl} (or press Enter for offline fallback): ", ConsoleColor.Yellow);
                var enteredKey = _secretProvider.ReadMaskedInput(input, output);
                if (!string.IsNullOrWhiteSpace(enteredKey))
                {
                    apiKey = enteredKey.Trim();
                    interactiveApiKey = apiKey;
                    LastResolvedApiKey = apiKey;
                    _secretRedactor?.RegisterSecret(apiKey);
                    LogEvents.SecretResolved(_logger, "Interactive CLI Prompt", GeminiSecretProvider.MaskKey(apiKey));
                    output.WriteLine($"  [OpenAI Gateway Key Injected] Key registered for runtime session ({GeminiSecretProvider.MaskKey(apiKey)}).");
                }
            }
        }
        else if (provider == AiProviderType.XaiGrok)
        {
            var xaiConfig = _providerOrchestrator.ResolveXaiGrokConfig(
                explicitApiKey: options.ApiKey,
                explicitBaseUrl: options.OpenAiBaseUrl,
                persistedXaiBaseUrl: options.PersistedXaiBaseUrl,
                explicitWireApi: options.OpenAiWireApi,
                persistedWireApi: options.PersistedOpenAiWireApi);
            apiKey = xaiConfig.ApiKey;
            LastResolvedApiKey = apiKey;
            _secretRedactor?.RegisterSecret(apiKey);
            LogEvents.SecretResolved(_logger, xaiConfig.ApiKeySourceDetail, xaiConfig.MaskedApiKey);

            if (string.IsNullOrWhiteSpace(apiKey) && xaiConfig.IsValidBaseUrl && !options.NonInteractive && options.GeminiLive != false)
            {
                colorWriter.WriteColored($"Enter xAI Grok API key ({ApiKeyManagementService.XaiApiKeysUrl}) for {xaiConfig.BaseUrl} (or press Enter for offline fallback): ", ConsoleColor.Yellow);
                var enteredKey = _secretProvider.ReadMaskedInput(input, output);
                if (!string.IsNullOrWhiteSpace(enteredKey))
                {
                    apiKey = enteredKey.Trim();
                    interactiveApiKey = apiKey;
                    LastResolvedApiKey = apiKey;
                    _secretRedactor?.RegisterSecret(apiKey);
                    LogEvents.SecretResolved(_logger, "Interactive CLI Prompt", GeminiSecretProvider.MaskKey(apiKey));
                    output.WriteLine($"  [xAI Grok Key Injected] Key registered for runtime session ({GeminiSecretProvider.MaskKey(apiKey)}).");
                }
            }
        }
        else if (provider == AiProviderType.AzureOpenAi)
        {
            var azureConfig = _providerOrchestrator.ResolveOpenAiGatewayConfig(
                explicitApiKey: options.ApiKey,
                explicitBaseUrl: options.OpenAiBaseUrl,
                persistedBaseUrl: options.PersistedOpenAiBaseUrl,
                explicitWireApi: options.OpenAiWireApi,
                persistedWireApi: options.PersistedOpenAiWireApi,
                preferAzureEnvironment: true);
            apiKey = azureConfig.ApiKey;
            LastResolvedApiKey = apiKey;
            _secretRedactor?.RegisterSecret(apiKey);
            LogEvents.SecretResolved(_logger, azureConfig.ApiKeySourceDetail, azureConfig.MaskedApiKey);
        }
        else if (provider == AiProviderType.AnthropicClaude)
        {
            var envClaudeKey = _providerOrchestrator.EnvironmentReader("ANTHROPIC_API_KEY")?.Trim();
            apiKey = !string.IsNullOrWhiteSpace(options.ApiKey)
                ? options.ApiKey.Trim()
                : envClaudeKey;
            LastResolvedApiKey = apiKey;
            _secretRedactor?.RegisterSecret(apiKey);
            var claudeSource = !string.IsNullOrWhiteSpace(options.ApiKey)
                ? "CLI Argument (--api-key)"
                : string.IsNullOrWhiteSpace(apiKey)
                    ? "None"
                    : "Environment Variable (ANTHROPIC_API_KEY)";
            LogEvents.SecretResolved(_logger, claudeSource, GeminiSecretProvider.MaskKey(apiKey));
        }

        if (provider != AiProviderType.ManualPrompt &&
            provider != AiProviderType.GoogleGemini &&
            provider != AiProviderType.GitHubCopilot &&
            provider != AiProviderType.OpenAiGateway &&
            provider != AiProviderType.XaiGrok &&
            string.IsNullOrWhiteSpace(apiKey) &&
            !options.NonInteractive)
        {
            colorWriter.WriteColored($"Enter API key for {provider} (or press Enter for mock key): ", ConsoleColor.Yellow);
            var enteredKey = _secretProvider.ReadMaskedInput(input, output);
            if (!string.IsNullOrWhiteSpace(enteredKey))
            {
                apiKey = enteredKey.Trim();
                LastResolvedApiKey = apiKey;
                _secretRedactor?.RegisterSecret(apiKey);
                LogEvents.SecretResolved(_logger, "Interactive CLI Prompt", GeminiSecretProvider.MaskKey(apiKey));
                output.WriteLine($"  [{provider} Secret Injected] Key registered for runtime session ({GeminiSecretProvider.MaskKey(apiKey)}).");
            }
            else
            {
                apiKey = enteredKey;
                LastResolvedApiKey = apiKey;
                _secretRedactor?.RegisterSecret(apiKey);
                LogEvents.SecretResolved(_logger, "Interactive CLI Prompt", "none");
            }
        }

        if (provider != AiProviderType.ManualPrompt &&
            provider != AiProviderType.GoogleGemini &&
            provider != AiProviderType.GitHubCopilot &&
            options.NonInteractive &&
            options.GeminiLive == true &&
            string.IsNullOrWhiteSpace(apiKey))
        {
            var hasValidEndpoint = provider switch
            {
                AiProviderType.OpenAiGateway => _providerOrchestrator.ResolveOpenAiGatewayConfig(
                    options.ApiKey,
                    options.OpenAiBaseUrl,
                    options.PersistedOpenAiBaseUrl,
                    options.OpenAiWireApi,
                    options.PersistedOpenAiWireApi).IsValidBaseUrl,
                AiProviderType.XaiGrok => _providerOrchestrator.ResolveXaiGrokConfig(
                    options.ApiKey,
                    options.OpenAiBaseUrl,
                    options.PersistedXaiBaseUrl,
                    options.OpenAiWireApi,
                    options.PersistedOpenAiWireApi).IsValidBaseUrl,
                AiProviderType.AzureOpenAi => _providerOrchestrator.ResolveOpenAiGatewayConfig(
                    options.ApiKey,
                    options.OpenAiBaseUrl,
                    options.PersistedOpenAiBaseUrl,
                    options.OpenAiWireApi,
                    options.PersistedOpenAiWireApi,
                    preferAzureEnvironment: true).IsValidBaseUrl,
                _ => true
            };

            if (hasValidEndpoint)
            {
                var metadata = ApiKeyManagementService.GetMetadata(provider);
                throw new MissingCredentialsException(
                    $"{metadata.DisplayName} API key is required in --non-interactive mode. Set {metadata.PrimaryEnvVar}, " +
                    $"pass --api-key <key>, or pass --offline for deterministic drafting.",
                    providerCode: metadata.Code,
                    actionableHint: $"Set {metadata.PrimaryEnvVar} (obtain key from {metadata.KeyPortalUrl}), run 'backlog keys set {metadata.Code}', or pass '--offline'.");
            }
        }

        var liveEnabled = options.GeminiLive ?? (provider is AiProviderType.GitHubCopilot or AiProviderType.OpenAiGateway or AiProviderType.XaiGrok);
        var isProviderLiveForGeneration = provider switch
        {
            AiProviderType.GoogleGemini => options.GeminiLive == true,
            AiProviderType.GitHubCopilot => liveEnabled,
            AiProviderType.OpenAiGateway => liveEnabled && !string.IsNullOrWhiteSpace(apiKey),
            AiProviderType.XaiGrok => liveEnabled && !string.IsNullOrWhiteSpace(apiKey),
            AiProviderType.AzureOpenAi or AiProviderType.AnthropicClaude => liveEnabled,
            _ => false
        };

        // Pre-egress guard (#45): scan collected input for embedded secrets / oversized content before any
        // live external AI call (model discovery, search grounding, goal expansion, draft generation).
        ApplyPreEgressGuard(colorWriter, provider, rawData, ingestionReport, isProviderLiveForGeneration, options);

        var backlogTypeSelection = options.BacklogTypeInput;
        if (options.CombinedOutput && string.IsNullOrWhiteSpace(backlogTypeSelection))
        {
            backlogTypeSelection = "both";
        }
        else if (string.IsNullOrWhiteSpace(backlogTypeSelection) && !options.NonInteractive)
        {
            output.WriteLine();
            colorWriter.WriteHeader("[4/5 Review -> Decide Backlog Type]");
            colorWriter.WriteMenuOption("1 / Type01", "complete", "Use Given / When / Then (default)");
            colorWriter.WriteMenuOption("2 / Type02", "schedule", "Use Title + Description");
            colorWriter.WriteMenuOption("3 / Both", "combined", "Generate both formats");
            colorWriter.WriteColored("Select backlog type (01, 02, or 3): ", ConsoleColor.Yellow);
            backlogTypeSelection = input.ReadLine();
        }

        var isCombinedType = options.CombinedOutput ||
                             string.Equals(backlogTypeSelection?.Trim(), "both", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(backlogTypeSelection?.Trim(), "all", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(backlogTypeSelection?.Trim(), "3", StringComparison.OrdinalIgnoreCase);
        var backlogType = _formatter.ResolveBacklogType(backlogTypeSelection);
        var promptType = isCombinedType ? BacklogType.Type01 : backlogType;
        var selectedPromptPath = _promptService.ResolvePromptFilePath(options.PromptFilePath, promptType);
        var existingSelectedPrompt = _promptService.TryFindExistingPromptPath(selectedPromptPath);

        var allowLiveSpinner = !_logger.IsEnabled(LogLevel.Information);
        var modelName = options.ModelName;
        if (provider == AiProviderType.GoogleGemini && options.GeminiLive == true)
        {
            AiProviderOrchestrator.ValidateRuntimeKeyPreflight(
                AiProviderType.GoogleGemini,
                apiKey!,
                _providerOrchestrator.EnvironmentReader);
            LogEvents.WorkflowProcessStage(_logger, "Calling Gemini API to list models supporting generateContent...");

            var availableModels = TerminalUx.RunWithSpinner(
                "Discovering compatible Gemini models...",
                () => _geminiApiClient.ListGenerateContentModels(apiKey!, cancellationToken, effectiveTimeout),
                colorWriter,
                allowSpinner: allowLiveSpinner,
                cancellationToken: cancellationToken);
            modelName = SelectGeminiModel(availableModels, modelName, input, output, options.NonInteractive);
            LastSelectedModel = modelName;
        }
        else if (options.GeminiLive == true &&
                 provider is not (AiProviderType.GoogleGemini or AiProviderType.GitHubCopilot or AiProviderType.OpenAiGateway or AiProviderType.XaiGrok or AiProviderType.AzureOpenAi or AiProviderType.AnthropicClaude))
        {
            throw new InvalidOperationException("--gemini-live can only be used with live AI providers.");
        }

        // Optional live Google Search grounding before structured prompt rendering
        auditResolvedModel = modelName ?? runtimeInfo.EnabledAiModel;
        auditPromptSource = SanitizePromptSource(existingSelectedPrompt ?? selectedPromptPath);
        LastWebResearchFindings = null;
        activeStage = "Ground";
        var groundStartedUtc = _timeProvider.GetUtcNow();
        activeStageStartedUtc = groundStartedUtc;
        activeStageStopwatch.Restart();
        var groundDurationMs = 0L;
        var groundStatus = "skipped";
        if (options.WebSearchGrounding)
        {
            var searchTopic = BuildWebSearchTopic(options.GoalTitle, options.GoalContext, rawData);
            if (provider == AiProviderType.GoogleGemini && options.GeminiLive == true)
            {
                LogEvents.WorkflowProcessStage(_logger, $"Running live Google Search grounding ({modelName})...");

                var searchSw = System.Diagnostics.Stopwatch.StartNew();
                var grounding = TerminalUx.RunWithSpinner(
                    $"Searching web context via Google Search ({modelName})...",
                    () => _geminiApiClient.GatherWebGrounding(apiKey!, modelName!, searchTopic, cancellationToken, effectiveTimeout),
                    colorWriter,
                    allowSpinner: allowLiveSpinner,
                    cancellationToken: cancellationToken);
                searchSw.Stop();
                groundDurationMs = searchSw.ElapsedMilliseconds;

                if (grounding.Succeeded && !string.IsNullOrWhiteSpace(grounding.Summary))
                {
                    var formattedFindings = FormatWebGroundingFindings(grounding);
                    LastWebResearchFindings = formattedFindings;
                    rawData = $"{rawData.TrimEnd()}\n\nWeb Research Findings:\n{formattedFindings}";
                    groundStatus = "ok";
                    LogEvents.WebGroundingCompleted(_logger, grounding.Sources.Count, searchSw.ElapsedMilliseconds);
                    TerminalUx.WriteStepDone(
                        colorWriter,
                        "Grounded",
                        grounding.Sources.Count > 0
                            ? $"web research from {grounding.Sources.Count} source(s)"
                            : "web research summary",
                        searchSw.Elapsed);
                }
                else if (!string.IsNullOrWhiteSpace(grounding.Warning))
                {
                    LogEvents.WebGroundingSkipped(_logger, grounding.Warning);
                    colorWriter.WriteWarning($"  [!] Google Search grounding skipped ({grounding.Warning}); continuing with standard draft.");
                }
            }
            else if (options.GeminiLive == true)
            {
                colorWriter.WriteMuted($"  [i] Google Search grounding (--search) runs with Google Gemini Live mode; continuing with {provider}.");
            }
        }

        stageMetrics.Add(new StageLatencyMetric(
            Stage: "Ground",
            StartedAtUtc: groundStartedUtc,
            EndedAtUtc: _timeProvider.GetUtcNow(),
            DurationMs: groundDurationMs,
            Status: groundStatus));

        cancellationToken.ThrowIfCancellationRequested();

        GoalExpansionResult? capturedExpansion = null;
        var isBareGoalDraft = GoalExpansionSynthesizer.IsBareGoalWithoutDiscoveryNotes(options.GoalTitle, rawData);
        var hasNoPreviousDraft = string.IsNullOrWhiteSpace(options.PreviousDraftContext);
        var shouldExpandLive = isBareGoalDraft &&
                               hasNoPreviousDraft &&
                               isProviderLiveForGeneration &&
                               (options.ExpandGoalContext ?? _promptService.IsBuiltInPromptPath(options.PromptFilePath));

        activeStage = "Expand";
        var expandStartedUtc = _timeProvider.GetUtcNow();
        activeStageStartedUtc = expandStartedUtc;
        activeStageStopwatch.Restart();
        var expandDurationMs = 0L;
        var expandStatus = "skipped";

        if (shouldExpandLive)
        {
            var renderedExpandPrompt = _promptService.TryLoadTemplate(PromptTemplateService.GoalExpandPromptFilePath, out var expandTemplate, out _)
                ? _promptService.RenderPromptFromTemplate(expandTemplate, rawData)
                : _promptService.RenderPromptFromTemplate(DefaultGoalExpandFallbackTemplate, rawData);

            var expandModelLabel = provider switch
            {
                AiProviderType.GoogleGemini => modelName ?? RuntimeEnvironmentService.DefaultGeminiModel,
                AiProviderType.GitHubCopilot => modelName ?? RuntimeEnvironmentService.DefaultCopilotModel,
                AiProviderType.OpenAiGateway => modelName ?? RuntimeEnvironmentService.DefaultOpenAiModel,
                AiProviderType.XaiGrok => modelName ?? RuntimeEnvironmentService.DefaultXaiModel,
                _ => modelName ?? provider.ToString()
            };

            if (provider is AiProviderType.GoogleGemini or AiProviderType.GitHubCopilot or AiProviderType.OpenAiGateway or AiProviderType.XaiGrok)
            {
                LogEvents.WorkflowProcessStage(_logger, $"Expanding goal with INVEST User Story principles ({expandModelLabel})...");
            }

            var expandRequest = new MultiProviderGenerationRequest(
                Provider: provider,
                RenderedPrompt: renderedExpandPrompt,
                BacklogType: promptType,
                ApiKey: provider is AiProviderType.OpenAiGateway or AiProviderType.XaiGrok ? (options.ApiKey ?? interactiveApiKey) : apiKey,
                ModelName: modelName,
                LiveEnabled: liveEnabled,
                WorkingDirectory: options.WorkspaceRoot,
                GatewayBaseUrl: options.OpenAiBaseUrl,
                GatewayWireApi: options.OpenAiWireApi,
                PersistedGatewayBaseUrl: provider == AiProviderType.XaiGrok ? options.PersistedXaiBaseUrl : options.PersistedOpenAiBaseUrl,
                PersistedGatewayWireApi: options.PersistedOpenAiWireApi,
                Timeout: effectiveTimeout);

            var expandSw = System.Diagnostics.Stopwatch.StartNew();
            var expansionGen = provider is AiProviderType.GoogleGemini or AiProviderType.GitHubCopilot or AiProviderType.OpenAiGateway or AiProviderType.XaiGrok
                ? TerminalUx.RunWithSpinner(
                    $"Synthesizing goal brief & 3 title alternatives ({expandModelLabel})...",
                    () => _providerOrchestrator.GenerateGoalExpansion(expandRequest, cancellationToken),
                    colorWriter,
                    allowSpinner: allowLiveSpinner,
                    cancellationToken: cancellationToken)
                : _providerOrchestrator.GenerateGoalExpansion(expandRequest, cancellationToken);
            expandSw.Stop();
            expandDurationMs = expandSw.ElapsedMilliseconds;
            aggregatedUsage = TokenUsageMetrics.Combine(aggregatedUsage, expansionGen.TokenUsage);

            if (expansionGen.UsedLiveProvider && !string.IsNullOrWhiteSpace(expansionGen.GeneratedContent))
            {
                usedLiveExpansion = true;
                try
                {
                    capturedExpansion = _orchestrator.ParseGoalExpansionResponse(expansionGen.GeneratedContent, options.GoalTitle!, options.Verbosity);
                    rawData = GoalExpansionSynthesizer.MergeExpansionIntoRawData(rawData, capturedExpansion, includeSyntheticGwt: false);
                    expandStatus = "ok";
                    TerminalUx.WriteStepDone(
                        colorWriter,
                        "Expanded",
                        $"goal brief & {capturedExpansion.Alternatives.Count} alternatives ({expansionGen.ResolvedModel ?? expandModelLabel})",
                        expandSw.Elapsed);
                }
                catch (System.Text.Json.JsonException jsonEx)
                {
                    expandStatus = "fallback";
                    LogEvents.GoalExpansionJsonFallback(_logger, jsonEx);
                    colorWriter.WriteWarning("  [!] Goal expansion response was not valid JSON; using deterministic creative synthesis.");
                    capturedExpansion = GoalExpansionSynthesizer.ExpandOffline(options.GoalTitle!, options.GoalContext, LastWebResearchFindings, options.Verbosity);
                    rawData = GoalExpansionSynthesizer.MergeExpansionIntoRawData(rawData, capturedExpansion, includeSyntheticGwt: false);
                }
            }
            else if (!expansionGen.UsedLiveProvider)
            {
                expandStatus = "fallback";
                capturedExpansion = GoalExpansionSynthesizer.ExpandOffline(options.GoalTitle!, options.GoalContext, LastWebResearchFindings, options.Verbosity);
                rawData = GoalExpansionSynthesizer.MergeExpansionIntoRawData(rawData, capturedExpansion, includeSyntheticGwt: true);
                TerminalUx.WriteStepDone(
                    colorWriter,
                    "Expanded",
                    $"goal brief & {capturedExpansion.Alternatives.Count} alternatives (offline)",
                    expandSw.Elapsed);
            }
        }
        else if (isBareGoalDraft &&
                 hasNoPreviousDraft &&
                 !isProviderLiveForGeneration &&
                 (options.ExpandGoalContext ?? true))
        {
            var expandOfflineSw = System.Diagnostics.Stopwatch.StartNew();
            capturedExpansion = GoalExpansionSynthesizer.ExpandOffline(options.GoalTitle!, options.GoalContext, LastWebResearchFindings, options.Verbosity);
            rawData = GoalExpansionSynthesizer.MergeExpansionIntoRawData(rawData, capturedExpansion, includeSyntheticGwt: true);
            expandOfflineSw.Stop();
            expandDurationMs = expandOfflineSw.ElapsedMilliseconds;
            expandStatus = "fallback";
            TerminalUx.WriteStepDone(
                colorWriter,
                "Expanded",
                $"goal brief & {capturedExpansion.Alternatives.Count} alternatives (offline)",
                expandOfflineSw.Elapsed);
        }

        stageMetrics.Add(new StageLatencyMetric(
            Stage: "Expand",
            StartedAtUtc: expandStartedUtc,
            EndedAtUtc: _timeProvider.GetUtcNow(),
            DurationMs: expandDurationMs,
            Status: expandStatus));

        string promptSourceName;
        string renderedPrompt;
        var dynamicPromptMode = !string.IsNullOrWhiteSpace(options.PromptSourceMode)
            ? DynamicUserStoryPromptComposer.ParsePromptSourceMode(options.PromptSourceMode)
            : !string.IsNullOrWhiteSpace(options.PromptReference)
                ? PromptSourceMode.Remote
                : PromptSourceMode.Local;

        DynamicComposedPrompt? composedDynamic = null;
        if (dynamicPromptMode is PromptSourceMode.Remote or PromptSourceMode.Auto)
        {
            var effectiveWorkspace = new WorkspacePathService(_providerOrchestrator.EnvironmentReader).Resolve(options.WorkspaceRoot);
            var githubToken = _providerOrchestrator.EnvironmentReader("GITHUB_TOKEN")
                ?? _providerOrchestrator.EnvironmentReader("GH_TOKEN");
            var loadResult = _externalPromptRepositoryService.LoadPrompts(
                effectiveWorkspace,
                repository: options.PromptRepository,
                branch: options.PromptBranch,
                refresh: options.RefreshPrompts,
                offline: options.GeminiLive == false,
                githubToken: githubToken,
                cancellationToken: cancellationToken);

            var matched = DynamicUserStoryPromptComposer.SelectMatchingPrompt(
                loadResult.Prompts,
                dynamicPromptMode,
                options.PromptReference,
                rawData,
                options.InputFilePath,
                out var selectionReason);

            if (matched is not null)
            {
                composedDynamic = DynamicUserStoryPromptComposer.Compose(
                    matched,
                    loadResult.Repository,
                    loadResult.Branch,
                    promptType,
                    options.Verbosity,
                    rawData,
                    multiStory: options.MultiStory);
                LogEvents.ExternalPromptComposed(_logger, dynamicPromptMode.ToString(), composedDynamic.PromptSourceId, selectionReason);
                colorWriter.WriteMuted($"  [prompt] Dynamic '{composedDynamic.PromptSourceId}' ({loadResult.Status}; {selectionReason})");
            }
            else
            {
                colorWriter.WriteMuted($"  [prompt] {selectionReason} Falling back to built-in template.");
            }
        }

        if (composedDynamic is not null)
        {
            promptSourceName = composedDynamic.PromptSourceId;
            auditPromptHashSource = composedDynamic.TemplateWithoutRawData;
            auditPromptSource = composedDynamic.PromptSourceId;
            renderedPrompt = composedDynamic.RenderedPrompt;
        }
        else
        {
            if (_promptService.TryLoadTemplate(selectedPromptPath, out var selectedTemplate, out var selectedSource))
            {
                promptSourceName = selectedSource;
                auditPromptHashSource = selectedTemplate;
                renderedPrompt = _promptService.RenderPromptFromTemplate(selectedTemplate, rawData);
            }
            else if (_promptService.TryLoadTemplate(options.PromptFilePath, out var fallbackTemplate, out var fallbackSource))
            {
                promptSourceName = fallbackSource;
                auditPromptHashSource = fallbackTemplate;
                renderedPrompt = _promptService.RenderPromptFromTemplate(fallbackTemplate, rawData);
            }
            else
            {
                promptSourceName = "built-in-fallback";
                auditPromptHashSource = "# AI User Story Work Item Flow\nAnalyze the following raw notes:\n{{RAW_DATA}}";
                renderedPrompt = _promptService.RenderPromptFromTemplate(auditPromptHashSource, rawData);
            }

            if (options.MultiStory)
            {
                renderedPrompt = PromptTemplateService.AppendMultiStoryInstructions(renderedPrompt, promptType);
            }

            auditPromptSource = SanitizePromptSource(existingSelectedPrompt ?? selectedPromptPath);
        }

        auditPromptCharLength = renderedPrompt.Length;
        LastComposedPrompt = renderedPrompt;
        LastPromptSource = auditPromptSource;
        LogEvents.PromptRendered(_logger, promptSourceName, promptType.ToString(), renderedPrompt.Length);

        if (provider == AiProviderType.ManualPrompt)
        {
            output.WriteLine();
            colorWriter.WriteHorizontalRule();
            colorWriter.WriteSubHeader("  Pre-Designed Prompt (Loaded from Markdown)");
            output.WriteLine(renderedPrompt);
            colorWriter.WriteHorizontalRule();
        }

        // 3. Local: Generate & Validate outcome
        string? generatedContent = null;
        var loggedLiveGenerationStep = false;
        activeStage = "Generate";
        var generateStartedUtc = _timeProvider.GetUtcNow();
        activeStageStartedUtc = generateStartedUtc;
        activeStageStopwatch.Restart();
        var processSw = System.Diagnostics.Stopwatch.StartNew();

        if (provider == AiProviderType.GoogleGemini && options.GeminiLive == true)
        {
            LogEvents.WorkflowProcessStage(_logger, $"Calling Google Gemini API ({modelName}) with '{Path.GetFileName(existingSelectedPrompt ?? selectedPromptPath)}'...");

            var aiSw = System.Diagnostics.Stopwatch.StartNew();
            var generationResult = TerminalUx.RunWithSpinner(
                $"Generating {promptType} draft via Google Gemini ({modelName})...",
                () => _providerOrchestrator.GenerateDraft(
                    new MultiProviderGenerationRequest(
                        Provider: provider,
                        RenderedPrompt: renderedPrompt,
                        BacklogType: promptType,
                        ApiKey: apiKey,
                        ModelName: modelName,
                        LiveEnabled: true,
                        WorkingDirectory: options.WorkspaceRoot,
                        Timeout: effectiveTimeout),
                    cancellationToken),
                colorWriter,
                allowSpinner: allowLiveSpinner,
                cancellationToken: cancellationToken);
            aiSw.Stop();
            generatedContent = generationResult.GeneratedContent;
            modelName = generationResult.ResolvedModel ?? modelName;
            auditResolvedModel = modelName;
            aggregatedUsage = TokenUsageMetrics.Combine(aggregatedUsage, generationResult.TokenUsage);
            usedLiveGeneration = generationResult.UsedLiveProvider;
            loggedLiveGenerationStep = true;
            TerminalUx.WriteStepDone(
                colorWriter,
                "Generated",
                $"structured {promptType} draft via Google Gemini ({modelName})",
                aiSw.Elapsed);
        }
        else if (provider == AiProviderType.GoogleGemini)
        {
            LogEvents.WorkflowProcessStage(_logger, "Live Gemini API is OFF; using the local deterministic draft.");
        }
        else if (provider == AiProviderType.GitHubCopilot)
        {
            var effectiveModel = modelName ?? RuntimeEnvironmentService.DefaultCopilotModel;
            if (liveEnabled)
            {
                LogEvents.WorkflowProcessStage(_logger, $"Calling GitHub Copilot SDK ({effectiveModel}) with '{Path.GetFileName(existingSelectedPrompt ?? selectedPromptPath)}'...");

                var aiSw = System.Diagnostics.Stopwatch.StartNew();
                var generationResult = TerminalUx.RunWithSpinner(
                    $"Generating {promptType} draft via GitHub Copilot SDK ({effectiveModel})...",
                    () => _providerOrchestrator.GenerateDraft(
                        new MultiProviderGenerationRequest(
                            Provider: AiProviderType.GitHubCopilot,
                            RenderedPrompt: renderedPrompt,
                            BacklogType: promptType,
                            ApiKey: apiKey,
                            ModelName: effectiveModel,
                            LiveEnabled: true,
                            WorkingDirectory: options.WorkspaceRoot,
                            Timeout: effectiveTimeout),
                        cancellationToken),
                    colorWriter,
                    allowSpinner: allowLiveSpinner,
                    cancellationToken: cancellationToken);
                aiSw.Stop();
                generatedContent = generationResult.GeneratedContent;
                modelName = generationResult.ResolvedModel ?? effectiveModel;
                auditResolvedModel = modelName;
                aggregatedUsage = TokenUsageMetrics.Combine(aggregatedUsage, generationResult.TokenUsage);
                usedLiveGeneration = generationResult.UsedLiveProvider;
                LastSelectedModel = modelName;
                loggedLiveGenerationStep = true;
                TerminalUx.WriteStepDone(colorWriter, "Generated", $"structured {promptType} draft via Copilot SDK ({modelName})", aiSw.Elapsed);
            }
            else
            {
                LogEvents.WorkflowProcessStage(_logger, "Offline mode active; using local deterministic draft.");
            }
        }
        else if (provider == AiProviderType.OpenAiGateway)
        {
            var gatewayDisplayModel = modelName ?? RuntimeEnvironmentService.DefaultOpenAiModel;
            if (liveEnabled)
            {
                var explicitOrInteractiveOpenAiKey = options.ApiKey ?? interactiveApiKey;
                var gatewayConfig = _providerOrchestrator.ResolveOpenAiGatewayConfig(
                    explicitApiKey: explicitOrInteractiveOpenAiKey,
                    explicitBaseUrl: options.OpenAiBaseUrl,
                    persistedBaseUrl: options.PersistedOpenAiBaseUrl,
                    explicitWireApi: options.OpenAiWireApi,
                    persistedWireApi: options.PersistedOpenAiWireApi);

                if (gatewayConfig.HasApiKey || !gatewayConfig.IsValidBaseUrl)
                {
                    LogEvents.WorkflowProcessStage(_logger, $"Calling OpenAI Gateway ({gatewayDisplayModel} @ {gatewayConfig.BaseUrl}) with '{Path.GetFileName(existingSelectedPrompt ?? selectedPromptPath)}'...");

                    var aiSw = System.Diagnostics.Stopwatch.StartNew();
                    var generationResult = TerminalUx.RunWithSpinner(
                        $"Generating {promptType} draft via OpenAI Gateway ({gatewayDisplayModel})...",
                        () => _providerOrchestrator.GenerateDraft(
                            new MultiProviderGenerationRequest(
                                Provider: AiProviderType.OpenAiGateway,
                                RenderedPrompt: renderedPrompt,
                                BacklogType: promptType,
                                ApiKey: explicitOrInteractiveOpenAiKey,
                                ModelName: modelName,
                                LiveEnabled: true,
                                WorkingDirectory: options.WorkspaceRoot,
                                GatewayBaseUrl: options.OpenAiBaseUrl,
                                GatewayWireApi: options.OpenAiWireApi,
                                PersistedGatewayBaseUrl: options.PersistedOpenAiBaseUrl,
                                PersistedGatewayWireApi: options.PersistedOpenAiWireApi,
                                Timeout: effectiveTimeout),
                            cancellationToken),
                        colorWriter,
                        allowSpinner: allowLiveSpinner,
                        cancellationToken: cancellationToken);
                    aiSw.Stop();
                    generatedContent = generationResult.GeneratedContent;
                    modelName = generationResult.ResolvedModel ?? gatewayDisplayModel;
                    auditResolvedModel = modelName;
                    aggregatedUsage = TokenUsageMetrics.Combine(aggregatedUsage, generationResult.TokenUsage);
                    if (generationResult.UsedLiveProvider)
                    {
                        usedLiveGeneration = true;
                        LastSelectedModel = modelName;
                        loggedLiveGenerationStep = true;
                        TerminalUx.WriteStepDone(colorWriter, "Generated", $"structured {promptType} draft via OpenAI Gateway ({modelName})", aiSw.Elapsed);
                    }
                }
                else
                {
                    LogEvents.WorkflowProcessStage(_logger, "No OpenAI Gateway API key configured; using local deterministic draft.");
                }
            }
            else
            {
                LogEvents.WorkflowProcessStage(_logger, "Offline mode active; using local deterministic draft.");
            }
        }
        else if (provider == AiProviderType.XaiGrok)
        {
            var xaiDisplayModel = modelName ?? RuntimeEnvironmentService.DefaultXaiModel;
            if (liveEnabled)
            {
                var explicitOrInteractiveXaiKey = options.ApiKey ?? interactiveApiKey;
                var xaiConfig = _providerOrchestrator.ResolveXaiGrokConfig(
                    explicitApiKey: explicitOrInteractiveXaiKey,
                    explicitBaseUrl: options.OpenAiBaseUrl,
                    persistedXaiBaseUrl: options.PersistedXaiBaseUrl,
                    explicitWireApi: options.OpenAiWireApi,
                    persistedWireApi: options.PersistedOpenAiWireApi);

                if (xaiConfig.HasApiKey || !xaiConfig.IsValidBaseUrl)
                {
                    LogEvents.WorkflowProcessStage(_logger, $"Calling xAI Grok API ({xaiDisplayModel} @ {xaiConfig.BaseUrl}) with '{Path.GetFileName(existingSelectedPrompt ?? selectedPromptPath)}'...");

                    var aiSw = System.Diagnostics.Stopwatch.StartNew();
                    var generationResult = TerminalUx.RunWithSpinner(
                        $"Generating {promptType} draft via xAI Grok ({xaiDisplayModel})...",
                        () => _providerOrchestrator.GenerateDraft(
                            new MultiProviderGenerationRequest(
                                Provider: AiProviderType.XaiGrok,
                                RenderedPrompt: renderedPrompt,
                                BacklogType: promptType,
                                ApiKey: explicitOrInteractiveXaiKey,
                                ModelName: modelName,
                                LiveEnabled: true,
                                WorkingDirectory: options.WorkspaceRoot,
                                GatewayBaseUrl: options.OpenAiBaseUrl,
                                GatewayWireApi: options.OpenAiWireApi,
                                PersistedGatewayBaseUrl: options.PersistedXaiBaseUrl,
                                PersistedGatewayWireApi: options.PersistedOpenAiWireApi,
                                Timeout: effectiveTimeout),
                            cancellationToken),
                        colorWriter,
                        allowSpinner: allowLiveSpinner,
                        cancellationToken: cancellationToken);
                    aiSw.Stop();
                    generatedContent = generationResult.GeneratedContent;
                    modelName = generationResult.ResolvedModel ?? xaiDisplayModel;
                    auditResolvedModel = modelName;
                    aggregatedUsage = TokenUsageMetrics.Combine(aggregatedUsage, generationResult.TokenUsage);
                    if (generationResult.UsedLiveProvider)
                    {
                        usedLiveGeneration = true;
                        LastSelectedModel = modelName;
                        loggedLiveGenerationStep = true;
                        TerminalUx.WriteStepDone(colorWriter, "Generated", $"structured {promptType} draft via xAI Grok ({modelName})", aiSw.Elapsed);
                    }
                }
                else
                {
                    LogEvents.WorkflowProcessStage(_logger, "No XAI_API_KEY configured; using local deterministic draft.");
                }
            }
            else
            {
                LogEvents.WorkflowProcessStage(_logger, "Offline mode active; using local deterministic draft.");
            }
        }
        else if (provider is AiProviderType.AzureOpenAi or AiProviderType.AnthropicClaude)
        {
            var byokSw = System.Diagnostics.Stopwatch.StartNew();
            var generationResult = _providerOrchestrator.GenerateDraft(
                new MultiProviderGenerationRequest(
                    Provider: provider,
                    RenderedPrompt: renderedPrompt,
                    BacklogType: promptType,
                    ApiKey: apiKey,
                    ModelName: modelName,
                    LiveEnabled: liveEnabled,
                    WorkingDirectory: options.WorkspaceRoot,
                    GatewayBaseUrl: options.OpenAiBaseUrl,
                    GatewayWireApi: options.OpenAiWireApi,
                    PersistedGatewayBaseUrl: options.PersistedOpenAiBaseUrl,
                    PersistedGatewayWireApi: options.PersistedOpenAiWireApi,
                    Timeout: effectiveTimeout),
                cancellationToken);
            byokSw.Stop();
            generatedContent = generationResult.GeneratedContent;
            modelName = generationResult.ResolvedModel ?? modelName;
            auditResolvedModel = modelName;
            aggregatedUsage = TokenUsageMetrics.Combine(aggregatedUsage, generationResult.TokenUsage);
            if (generationResult.UsedLiveProvider)
            {
                usedLiveGeneration = true;
                loggedLiveGenerationStep = true;
                TerminalUx.WriteStepDone(colorWriter, "Generated", $"structured {promptType} draft via {provider} ({modelName})", byokSw.Elapsed);
            }
        }

        if (generatedContent is null &&
            capturedExpansion is null &&
            isBareGoalDraft &&
            hasNoPreviousDraft &&
            (options.ExpandGoalContext ?? true))
        {
            capturedExpansion = GoalExpansionSynthesizer.ExpandOffline(options.GoalTitle!, options.GoalContext, LastWebResearchFindings, options.Verbosity);
            rawData = GoalExpansionSynthesizer.MergeExpansionIntoRawData(rawData, capturedExpansion, includeSyntheticGwt: true);
        }

        if (generatedContent is not null)
        {
            // Live AI responses are untrusted too: never let echoed escape sequences reach the terminal renderer (#45).
            generatedContent = InputSanitizer.StripUnsafeControlCharacters(generatedContent).Text;
        }

        IReadOnlyList<ProcessedOutcome> outcomes = options.MultiStory
            ? _orchestrator.ProcessMulti(
                rawData,
                renderedPrompt,
                provider,
                apiKey,
                generatedContent,
                modelName,
                promptType,
                options.Verbosity)
            : [
                _orchestrator.Process(
                    rawData,
                    renderedPrompt,
                    provider,
                    apiKey,
                    generatedContent,
                    modelName,
                    promptType,
                    options.Verbosity)
            ];
        outcome = outcomes[0];
        processSw.Stop();
        activeStageStopwatch.Stop();
        stageMetrics.Add(new StageLatencyMetric(
            Stage: "Generate",
            StartedAtUtc: generateStartedUtc,
            EndedAtUtc: _timeProvider.GetUtcNow(),
            DurationMs: processSw.ElapsedMilliseconds,
            Status: usedLiveGeneration ? "ok" : "fallback"));
        if (capturedExpansion is not null)
        {
            var resolvedAlternatives = outcome.Alternatives is { Count: > 0 }
                ? outcome.Alternatives
                : capturedExpansion.Alternatives;
            var resolvedUserStory = string.IsNullOrWhiteSpace(outcome.UserStory) ||
                                    outcome.UserStory.Equals("Not specified in discovery notes.", StringComparison.OrdinalIgnoreCase)
                ? capturedExpansion.UserStory
                : outcome.UserStory;

            outcome = outcome with
            {
                Alternatives = resolvedAlternatives,
                UserStory = resolvedUserStory
            };
        }
        else if (isBareGoalDraft && outcome.Alternatives is not { Count: > 0 })
        {
            outcome = outcome with
            {
                Alternatives = GoalExpansionSynthesizer.BuildFallbackAlternatives(outcome.Title, outcome.Description, outcome.UserStory)
            };
        }

        if (outcomes.Count == 1)
        {
            outcomes = [outcome];
        }
        else if (!ReferenceEquals(outcomes[0], outcome))
        {
            outcomes = [outcome, .. outcomes.Skip(1)];
        }

        LastExtractedOutcomes = outcomes;

        if (!loggedLiveGenerationStep)
        {
            var keyStatusDetail = provider == AiProviderType.GoogleGemini && initialSecret.IsConfigured
                ? $"{initialSecret.SourceDetail} [{initialSecret.MaskedKey}]"
                : !string.IsNullOrWhiteSpace(apiKey)
                    ? $"API key [{GeminiSecretProvider.MaskKey(apiKey)}]"
                    : "offline";
            TerminalUx.WriteStepDone(
                colorWriter,
                "Generated",
                outcomes.Count > 1
                    ? $"{outcomes.Count} prioritized {promptType} stories ({runtimeInfo.EnabledAiModel} · {keyStatusDetail})"
                    : $"deterministic {promptType} draft ({runtimeInfo.EnabledAiModel} · {keyStatusDetail})",
                processSw.Elapsed);
        }

        if (provider == AiProviderType.ManualPrompt)
        {
            colorWriter.WriteMuted(outcome.GuidanceMessage);
        }

        LogEvents.ProviderGuidance(_logger, outcome.GuidanceMessage);
        LogEvents.OutcomeValidationTelemetry(_logger, DescriptionFormatter.FormatWordBudgetBadge(outcome.Description));

        activeStage = "FormatSave";
        var formatStartedUtc = _timeProvider.GetUtcNow();
        activeStageStartedUtc = formatStartedUtc;
        activeStageStopwatch.Restart();
        var formatSw = System.Diagnostics.Stopwatch.StartNew();

        var ticketMetadata = BuildTicketMetadata(
            provider,
            modelName ?? runtimeInfo.EnabledAiModel,
            auditPromptSource,
            auditPromptHashSource);

        var formattedTickets = new List<JiraBacklogTicket>(outcomes.Count * (isCombinedType ? 2 : 1));
        foreach (var extracted in outcomes)
        {
            if (isCombinedType)
            {
                formattedTickets.Add(_formatter.Format(extracted, BacklogType.Type01, options.Verbosity, ticketMetadata));
                formattedTickets.Add(_formatter.Format(extracted, BacklogType.Type02, options.Verbosity, ticketMetadata));
            }
            else
            {
                formattedTickets.Add(_formatter.Format(extracted, backlogType, options.Verbosity, ticketMetadata));
            }
        }

        IReadOnlyList<JiraBacklogTicket> tickets = formattedTickets;

        IReadOnlyList<string> markdownDocuments;
        if (options.DryRun || string.IsNullOrWhiteSpace(options.OutputDirectory))
        {
            markdownDocuments = tickets.Select(t => t.FormattedMarkdown).ToArray();
        }
        else
        {
            cancellationToken.ThrowIfCancellationRequested();
            var jsonFileOut = options.JsonFileOut ?? false;
            var canonicalLatestPointer = options.CanonicalLatestPointer ?? false;
            var saveTimestamp = _timeProvider.GetLocalNow();
            var savedPaths = new List<string>(tickets.Count);
            foreach (var ticketToSave in tickets)
            {
                var savedSlugPath = SaveTicketArtifacts(
                    ticketToSave,
                    options.OutputDirectory,
                    jsonFileOut,
                    colorWriter,
                    saveTimestamp,
                    canonicalLatestPointer,
                    writtenArtifactPaths);
                LogEvents.TicketArtifactsSaved(_logger, savedSlugPath, jsonFileOut);
                savedPaths.Add(savedSlugPath);
            }

            // Read generated Markdown back from disk so the CLI table previews exact saved Markdown
            markdownDocuments = savedPaths.Select(File.ReadAllText).ToArray();
        }

        var supplementalUserStory = ResolveSupplementalUserStory(outcome, backlogType, isCombinedType);
        var supplementalDescription = ResolveSupplementalDescription(outcome, backlogType, isCombinedType);
        var effectiveShowAlternatives = simplifiedInteractivePreview
            ? options.Verbosity == OutcomeVerbosity.Detailed
            : options.Verbosity switch
            {
                OutcomeVerbosity.Minimalistic => false,
                OutcomeVerbosity.Detailed => true,
                _ => options.ShowAlternatives
            };

        MarkdownOutcomeRenderer.WriteOutcomeTable(
            colorWriter,
            markdownDocuments,
            supplementalUserStory,
            supplementalDescription,
            includeAlternatives: effectiveShowAlternatives,
            provider: provider,
            simplified: simplifiedInteractivePreview);

        if (options.DryRun && !simplifiedInteractivePreview)
        {
            output.WriteLine();
            colorWriter.WriteSuccess(
                tickets.Count == 1
                    ? $"[Preview / Dry Run] Validated '{tickets[0].Title}' ({tickets[0].BacklogType} -> {tickets[0].JiraStage}). No files written."
                    : $"[Preview / Dry Run] Validated {tickets.Count} Jira item(s) (first: '{tickets[0].Title}'). No files written.");
        }

        formatSw.Stop();
        activeStageStopwatch.Stop();
        stageMetrics.Add(new StageLatencyMetric(
            Stage: "FormatSave",
            StartedAtUtc: formatStartedUtc,
            EndedAtUtc: _timeProvider.GetUtcNow(),
            DurationMs: formatSw.ElapsedMilliseconds,
            Status: "ok"));

        LastOutcome = outcome;
        LastGeneratedTickets = tickets;
        LastMarkdownDocuments = markdownDocuments;
        LastSupplementalUserStory = supplementalUserStory;
        LastSupplementalDescription = supplementalDescription;

        executionStopwatch.Stop();
        LogEvents.WorkflowCompleted(_logger, tickets.Count, tickets[0].Title, options.DryRun, executionStopwatch.ElapsedMilliseconds);
        if (!simplifiedInteractivePreview)
        {
            TerminalUx.WriteStepDone(
                colorWriter,
                options.DryRun ? "Previewed" : "Completed",
                $"{tickets.Count} Jira item(s) ('{tickets[0].Title}')",
                executionStopwatch.Elapsed);
            MarkdownOutcomeRenderer.WriteQuickCopyHint(
                colorWriter,
                markdownDocuments,
                includeAlternatives: effectiveShowAlternatives);
        }

        var usedLiveProvider = usedLiveExpansion || usedLiveGeneration;
        var offlineFallback = !usedLiveProvider;
        var outcomeStatus = !usedLiveProvider &&
                            options.GeminiLive == true &&
                            provider != AiProviderType.ManualPrompt
            ? "fallback"
            : "succeeded";

        RecordAndMaybeEmitTelemetry(
            options,
            runId,
            provider,
            auditResolvedModel,
            auditPromptSource,
            TicketMetadata.ComputePromptHash(auditPromptHashSource),
            auditPromptCharLength,
            auditInputCharLength,
            usedLiveProvider,
            offlineFallback,
            executionStopwatch.ElapsedMilliseconds,
            stageMetrics,
            aggregatedUsage,
            writtenArtifactPaths,
            CliExitCodes.Success,
            outcomeStatus,
            errorSummary: null,
            colorWriter,
            emitAuditAndMetrics,
            simplifiedInteractivePreview);

        return tickets;
        }
        catch (OperationCanceledException oce) when (cancellationToken.IsCancellationRequested || oce.InnerException is not TimeoutException)
        {
            executionStopwatch.Stop();
            activeStageStopwatch.Stop();
            if (!stageMetrics.Any(s => string.Equals(s.Stage, activeStage, StringComparison.OrdinalIgnoreCase)))
            {
                stageMetrics.Add(new StageLatencyMetric(
                    Stage: activeStage,
                    StartedAtUtc: activeStageStartedUtc,
                    EndedAtUtc: _timeProvider.GetUtcNow(),
                    DurationMs: activeStageStopwatch.ElapsedMilliseconds,
                    Status: "cancelled"));
            }

            if (emitAuditAndMetrics && !string.IsNullOrWhiteSpace(options.AuditOutputPath))
            {
                var usedLiveProvider = usedLiveExpansion || usedLiveGeneration;
                RecordAndMaybeEmitTelemetry(
                    options,
                    runId,
                    provider,
                    auditResolvedModel,
                    auditPromptSource,
                    TicketMetadata.ComputePromptHash(auditPromptHashSource),
                    auditPromptCharLength,
                    auditInputCharLength,
                    usedLiveProvider,
                    offlineFallback: !usedLiveProvider,
                    executionStopwatch.ElapsedMilliseconds,
                    stageMetrics,
                    aggregatedUsage,
                    writtenArtifactPaths,
                    CliExitCodes.Interrupted,
                    outcome: "cancelled",
                    errorSummary: "Operation cancelled by user.",
                    colorWriter,
                    emitAuditAndMetrics: true,
                    simplifiedInteractivePreview);
            }

            throw;
        }
        catch (Exception ex)
        {
            executionStopwatch.Stop();
            activeStageStopwatch.Stop();
            if (!stageMetrics.Any(s => string.Equals(s.Stage, activeStage, StringComparison.OrdinalIgnoreCase)))
            {
                stageMetrics.Add(new StageLatencyMetric(
                    Stage: activeStage,
                    StartedAtUtc: activeStageStartedUtc,
                    EndedAtUtc: _timeProvider.GetUtcNow(),
                    DurationMs: activeStageStopwatch.ElapsedMilliseconds,
                    Status: "failed"));
            }

            if (emitAuditAndMetrics && !string.IsNullOrWhiteSpace(options.AuditOutputPath))
            {
                var usedLiveProvider = usedLiveExpansion || usedLiveGeneration;
                RecordAndMaybeEmitTelemetry(
                    options,
                    runId,
                    provider,
                    auditResolvedModel,
                    auditPromptSource,
                    TicketMetadata.ComputePromptHash(auditPromptHashSource),
                    auditPromptCharLength,
                    auditInputCharLength,
                    usedLiveProvider,
                    offlineFallback: !usedLiveProvider,
                    executionStopwatch.ElapsedMilliseconds,
                    stageMetrics,
                    aggregatedUsage,
                    writtenArtifactPaths,
                    CliExitCodes.ResolveExitCode(ex),
                    outcome: "failed",
                    errorSummary: ex.Message,
                    colorWriter,
                    emitAuditAndMetrics: true,
                    simplifiedInteractivePreview);
            }

            throw;
        }
    }

    private static void WriteIngestionNotices(ConsoleColorWriter colorWriter, IngestionReport? report)
    {
        if (report is null)
        {
            return;
        }

        if (report.RemovedControlSequences > 0)
        {
            colorWriter.WriteMuted($"  [i] Sanitized {report.RemovedControlSequences} terminal escape / control sequence(s) from input.");
        }

        if (report.WasTruncated)
        {
            colorWriter.WriteWarning(
                $"  [!] Input size ({report.OriginalBytes:N0} bytes) exceeded {RawDataCollector.MaxInputBytesEnvVar} ({report.MaxInputBytes:N0} bytes); truncated to {report.RetainedBytes:N0} bytes. Increase {RawDataCollector.MaxInputBytesEnvVar} or split the file if needed.");
        }
    }

    private void ApplyPreEgressGuard(
        ConsoleColorWriter colorWriter,
        AiProviderType provider,
        string rawData,
        IngestionReport? report,
        bool willEgress,
        WorkflowOptions options)
    {
        var decision = EgressSecretScanner.Evaluate(
            rawData,
            inputTruncated: report?.WasTruncated == true,
            willEgress: willEgress,
            strictEgress: options.StrictEgress,
            allowSensitive: options.AllowSensitive);

        if (decision.Action == EgressAction.None)
        {
            return;
        }

        var providerCode = RuntimeEnvironmentService.FormatProviderCode(provider);
        LogEvents.PreEgressScanEvaluated(
            _logger,
            providerCode,
            decision.Findings.Count,
            decision.DescribeKinds(),
            decision.InputTruncated,
            decision.Action.ToString().ToLowerInvariant());

        var concernParts = new List<string>();
        if (decision.Findings.Count > 0)
        {
            var distinctLines = string.Join(", ", decision.Findings.Select(static f => f.LineNumber).Distinct().OrderBy(static n => n));
            concernParts.Add($"{decision.Findings.Count} potential secret(s) [{decision.DescribeKinds()}] (line(s) {distinctLines})");
        }

        if (decision.InputTruncated)
        {
            var budgetDetail = report is not null
                ? $"{RawDataCollector.MaxInputBytesEnvVar} exceeded ({report.OriginalBytes:N0} > {report.MaxInputBytes:N0} bytes)"
                : $"{RawDataCollector.MaxInputBytesEnvVar} exceeded";
            concernParts.Add(budgetDetail);
        }

        var concernSummary = string.Join("; ", concernParts);

        switch (decision.Action)
        {
            case EgressAction.Block:
                throw new EgressBlockedException(
                    $"Pre-egress guard blocked sending input to live provider '{providerCode}' (--strict-egress): {concernSummary}.",
                    decision);

            case EgressAction.Warn:
                colorWriter.WriteWarning(
                    $"  [!] Pre-egress warning ({providerCode}): {concernSummary}. Pass '--strict-egress' to fail closed or '--allow-sensitive' to acknowledge.");
                break;

            case EgressAction.Override:
                colorWriter.WriteMuted(
                    $"  [i] Pre-egress check overridden via --allow-sensitive ({concernSummary}).");
                break;
        }
    }

    private static string BuildSingleLinePreview(string text, int maxLength = 200)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var singleLine = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return singleLine.Length <= maxLength
            ? singleLine
            : singleLine[..maxLength] + "...";
    }

    public static string? ResolveSupplementalUserStory(
        ProcessedOutcome outcome,
        BacklogType backlogType,
        bool isCombinedType)
    {
        _ = outcome;
        _ = backlogType;
        _ = isCombinedType;
        return null;
    }

    public static string? ResolveSupplementalDescription(
        ProcessedOutcome outcome,
        BacklogType backlogType,
        bool isCombinedType)
    {
        _ = outcome;
        _ = backlogType;
        _ = isCombinedType;
        return null;
    }

    private static string BuildWebSearchTopic(string? goalTitle, string? goalContext, string rawData)
    {
        var baseLine = !string.IsNullOrWhiteSpace(goalTitle)
            ? goalTitle.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? goalTitle
            : rawData.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? rawData;

        if (baseLine.StartsWith("Goal:", StringComparison.OrdinalIgnoreCase))
        {
            baseLine = baseLine["Goal:".Length..].Trim();
        }
        else if (baseLine.StartsWith("Title:", StringComparison.OrdinalIgnoreCase))
        {
            baseLine = baseLine["Title:".Length..].Trim();
        }

        if (!string.IsNullOrWhiteSpace(goalContext))
        {
            return $"{baseLine}\nFocus / Scope: {goalContext.Trim()}";
        }

        return baseLine;
    }

    private static string FormatWebGroundingFindings(GeminiWebGroundingResult grounding)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(grounding.Summary.Trim());
        if (grounding.Sources.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Verified Web Sources:");
            foreach (var source in grounding.Sources.Take(5))
            {
                sb.AppendLine($"- {source.Title}: {source.Uri}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    private JiraBacklogTicket ExecuteDirectoryBatch(
        IReadOnlyList<string> files,
        WorkflowOptions baseOptions,
        TextReader input,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        LastRunAuditManifest = null;
        var batchRunId = Guid.NewGuid().ToString("N");
        var fallbackTarget = string.IsNullOrWhiteSpace(baseOptions.FallbackProviderInput)
            ? null
            : BatchCircuitBreaker.ParseFallbackTarget(baseOptions.FallbackProviderInput);
        var primaryProvider = string.IsNullOrWhiteSpace(baseOptions.ProviderInput)
            ? AiProviderType.GoogleGemini
            : _orchestrator.ResolveProvider(baseOptions.ProviderInput);
        var primaryProviderCode = RuntimeEnvironmentService.FormatProviderCode(primaryProvider);
        var threshold = BatchCircuitBreaker.ResolveThreshold(
            _providerOrchestrator.EnvironmentReader,
            baseOptions.CircuitBreakerThresholdOverride);
        var circuitBreaker = new BatchCircuitBreaker(threshold);

        var currentOptions = baseOptions;
        JiraBacklogTicket? lastTicket = null;
        var fallbackRoutedCount = 0;
        var colorWriter = new ConsoleColorWriter(output, theme: ConsoleColorWriter.ResolveTheme(baseOptions.CliTheme));
        var batchManifests = new List<RunAuditManifest>(files.Count);
        var batchStopwatch = System.Diagnostics.Stopwatch.StartNew();

        using var batchScope = _logger.BeginScope(new Dictionary<string, object?>
        {
            ["runId"] = batchRunId,
            ["provider"] = primaryProviderCode,
            ["source"] = "batch",
            ["dryRun"] = baseOptions.DryRun
        });

        try
        {
            try
            {
                foreach (var filePath in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var fileOptions = currentOptions with { InputFilePath = filePath };
                    if (fallbackTarget is not null && circuitBreaker.IsOpen)
                    {
                        fallbackRoutedCount++;
                        var fallbackOptions = BuildBatchFallbackOptions(fileOptions, fallbackTarget, baseOptions);
                        colorWriter.WriteWarning(
                            $"  [circuit-breaker] Skipped '{primaryProviderCode}' after {circuitBreaker.ConsecutiveFailures} consecutive failure(s); routing '{Path.GetFileName(filePath)}' -> {fallbackTarget.DisplayName}.");
                        lastTicket = ExecuteCore(
                            fallbackOptions,
                            input,
                            output,
                            out _,
                            cancellationToken: cancellationToken,
                            resetBatchSummary: false,
                            emitAuditAndMetrics: false,
                            runIdOverride: batchRunId)[0];
                        if (LastRunAuditManifest is not null)
                        {
                            batchManifests.Add(LastRunAuditManifest);
                        }

                        currentOptions = currentOptions with
                        {
                            RefreshPrompts = false,
                            BacklogTypeInput = currentOptions.BacklogTypeInput ?? (lastTicket.BacklogType == BacklogType.Type02 ? "Type02" : "Type01")
                        };
                        continue;
                    }

                    try
                    {
                        lastTicket = ExecuteCore(
                            fileOptions,
                            input,
                            output,
                            out _,
                            cancellationToken: cancellationToken,
                            resetBatchSummary: false,
                            emitAuditAndMetrics: false,
                            runIdOverride: batchRunId)[0];
                        if (LastRunAuditManifest is not null)
                        {
                            batchManifests.Add(LastRunAuditManifest);
                        }

                        circuitBreaker.RecordSuccess();
                        currentOptions = currentOptions with
                        {
                            RefreshPrompts = false,
                            ApiKey = LastResolvedApiKey ?? currentOptions.ApiKey,
                            ModelName = LastSelectedModel ?? currentOptions.ModelName,
                            BacklogTypeInput = currentOptions.BacklogTypeInput ?? (lastTicket.BacklogType == BacklogType.Type02 ? "Type02" : "Type01")
                        };
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex) when (fallbackTarget is not null && BatchCircuitBreaker.IsEligibleFailure(ex))
                    {
                        var redactedMessage = _secretRedactor is not null
                            ? _secretRedactor.Redact(SecretRedactor.RedactPatterns(ex.Message))
                            : SecretRedactor.RedactPatterns(ex.Message);
                        var trippedNow = circuitBreaker.RecordFailure(ex, redactedMessage);

                        if (trippedNow)
                        {
                            LogEvents.BatchCircuitBreakerTripped(
                                _logger,
                                primaryProviderCode,
                                circuitBreaker.ConsecutiveFailures,
                                fallbackTarget.DisplayName,
                                redactedMessage);
                            colorWriter.WriteWarning(
                                $"  [circuit-breaker] Tripped for '{primaryProviderCode}' after {circuitBreaker.ConsecutiveFailures} consecutive failure(s) ({redactedMessage}); failing over remaining files to {fallbackTarget.DisplayName}.");
                        }
                        else
                        {
                            colorWriter.WriteWarning(
                                $"  [!] '{Path.GetFileName(filePath)}' failed via '{primaryProviderCode}' ({redactedMessage}); falling back to {fallbackTarget.DisplayName} ({circuitBreaker.ConsecutiveFailures}/{circuitBreaker.Threshold}).");
                        }

                        fallbackRoutedCount++;
                        var fallbackOptions = BuildBatchFallbackOptions(fileOptions, fallbackTarget, baseOptions);
                        lastTicket = ExecuteCore(
                            fallbackOptions,
                            input,
                            output,
                            out _,
                            cancellationToken: cancellationToken,
                            resetBatchSummary: false,
                            emitAuditAndMetrics: false,
                            runIdOverride: batchRunId)[0];
                        if (LastRunAuditManifest is not null)
                        {
                            batchManifests.Add(LastRunAuditManifest);
                        }

                        currentOptions = currentOptions with
                        {
                            BacklogTypeInput = currentOptions.BacklogTypeInput ?? (lastTicket.BacklogType == BacklogType.Type02 ? "Type02" : "Type01")
                        };
                    }
                }
            }
            finally
            {
                if (fallbackTarget is not null)
                {
                    LastBatchCircuitBreakerSummary = new BatchCircuitBreakerSummary(
                        PrimaryProvider: primaryProviderCode,
                        FallbackTarget: fallbackTarget.DisplayName,
                        ConsecutiveFailureThreshold: circuitBreaker.Threshold,
                        FailureCount: circuitBreaker.TotalFailures,
                        FallbackRoutedCount: fallbackRoutedCount,
                        TotalFiles: files.Count,
                        CircuitTripped: circuitBreaker.IsOpen,
                        LastFailureReason: circuitBreaker.LastFailureReason);
                }
            }

            batchStopwatch.Stop();
            if (fallbackTarget is not null && (fallbackRoutedCount > 0 || circuitBreaker.IsOpen))
            {
                LogEvents.BatchCircuitBreakerSummary(
                    _logger,
                    primaryProviderCode,
                    fallbackTarget.DisplayName,
                    fallbackRoutedCount,
                    files.Count,
                    circuitBreaker.IsOpen);
                colorWriter.WriteMuted(
                    $"  [circuit-breaker] Summary: {fallbackRoutedCount}/{files.Count} file(s) routed to '{fallbackTarget.DisplayName}' (primary='{primaryProviderCode}', tripped={circuitBreaker.IsOpen}).");
            }

            TerminalUx.WriteStepDone(colorWriter, "Processed", $"{files.Count} file(s)", batchStopwatch.Elapsed);

            var aggregatedBatchUsage = batchManifests.Aggregate<RunAuditManifest, TokenUsageMetrics?>(
                null,
                static (acc, m) => TokenUsageMetrics.Combine(acc, m.TokenUsage));
            var aggregatedStages = AggregateStageMetrics(batchManifests);
            var aggregatedArtifacts = batchManifests
                .SelectMany(m => m.GeneratedArtifacts)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var anyLive = batchManifests.Any(m => m.UsedLiveProvider);
            var resolvedBatchModel = batchManifests.LastOrDefault(m => !string.IsNullOrWhiteSpace(m.Model))?.Model
                ?? LastSelectedModel
                ?? baseOptions.ModelName
                ?? _runtimeEnvService.Inspect(primaryProvider, baseOptions.ModelName).EnabledAiModel;
            var fallbackPromptSource = SanitizePromptSource(baseOptions.PromptFilePath);
            var resolvedPromptSource = batchManifests.LastOrDefault()?.PromptSource ?? fallbackPromptSource;
            var resolvedPromptHash = batchManifests.LastOrDefault()?.PromptHash
                ?? TicketMetadata.ComputePromptHash(fallbackPromptSource);
            var batchOutcome = fallbackRoutedCount > 0 ? "fallback" : "succeeded";

            RecordAndMaybeEmitTelemetry(
                baseOptions,
                batchRunId,
                primaryProvider,
                resolvedBatchModel,
                resolvedPromptSource,
                resolvedPromptHash,
                batchManifests.Sum(m => m.PromptCharLength),
                batchManifests.Sum(m => m.InputCharLength),
                usedLiveProvider: anyLive,
                offlineFallback: !anyLive || fallbackRoutedCount > 0,
                batchStopwatch.ElapsedMilliseconds,
                aggregatedStages,
                aggregatedBatchUsage,
                aggregatedArtifacts,
                CliExitCodes.Success,
                batchOutcome,
                errorSummary: null,
                colorWriter,
                emitAuditAndMetrics: true,
                simplifiedInteractivePreview: false);

            return lastTicket!;
        }
        catch (OperationCanceledException oce) when (cancellationToken.IsCancellationRequested || oce.InnerException is not TimeoutException)
        {
            batchStopwatch.Stop();
            if (!string.IsNullOrWhiteSpace(baseOptions.AuditOutputPath))
            {
                EmitBatchTerminationTelemetry(
                    baseOptions,
                    batchRunId,
                    primaryProvider,
                    batchManifests,
                    batchStopwatch.ElapsedMilliseconds,
                    CliExitCodes.Interrupted,
                    outcome: "cancelled",
                    errorSummary: "Operation cancelled by user.",
                    colorWriter);
            }

            throw;
        }
        catch (Exception ex)
        {
            batchStopwatch.Stop();
            if (!string.IsNullOrWhiteSpace(baseOptions.AuditOutputPath))
            {
                EmitBatchTerminationTelemetry(
                    baseOptions,
                    batchRunId,
                    primaryProvider,
                    batchManifests,
                    batchStopwatch.ElapsedMilliseconds,
                    CliExitCodes.ResolveExitCode(ex),
                    outcome: "failed",
                    errorSummary: ex.Message,
                    colorWriter);
            }

            throw;
        }
    }

    private void EmitBatchTerminationTelemetry(
        WorkflowOptions baseOptions,
        string batchRunId,
        AiProviderType primaryProvider,
        IReadOnlyList<RunAuditManifest> partialManifests,
        long elapsedMs,
        int exitCode,
        string outcome,
        string? errorSummary,
        ConsoleColorWriter colorWriter)
    {
        var fallbackPromptSource = SanitizePromptSource(baseOptions.PromptFilePath);
        var resolvedPromptSource = partialManifests.LastOrDefault()?.PromptSource ?? fallbackPromptSource;
        var resolvedPromptHash = partialManifests.LastOrDefault()?.PromptHash
            ?? TicketMetadata.ComputePromptHash(fallbackPromptSource);
        var aggregatedUsage = partialManifests.Aggregate<RunAuditManifest, TokenUsageMetrics?>(
            null,
            static (acc, m) => TokenUsageMetrics.Combine(acc, m.TokenUsage));
        var aggregatedArtifacts = partialManifests
            .SelectMany(m => m.GeneratedArtifacts)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var anyLive = partialManifests.Any(m => m.UsedLiveProvider);
        var resolvedModel = partialManifests.LastOrDefault(m => !string.IsNullOrWhiteSpace(m.Model))?.Model
            ?? LastSelectedModel
            ?? baseOptions.ModelName
            ?? _runtimeEnvService.Inspect(primaryProvider, baseOptions.ModelName).EnabledAiModel;

        RecordAndMaybeEmitTelemetry(
            baseOptions,
            batchRunId,
            primaryProvider,
            resolvedModel,
            resolvedPromptSource,
            resolvedPromptHash,
            partialManifests.Sum(m => m.PromptCharLength),
            partialManifests.Sum(m => m.InputCharLength),
            usedLiveProvider: anyLive,
            offlineFallback: !anyLive,
            elapsedMs,
            AggregateStageMetrics(partialManifests),
            aggregatedUsage,
            aggregatedArtifacts,
            exitCode,
            outcome,
            errorSummary,
            colorWriter,
            emitAuditAndMetrics: true,
            simplifiedInteractivePreview: false);
    }

    private static WorkflowOptions BuildBatchFallbackOptions(
        WorkflowOptions fileOptions,
        FallbackProviderTarget fallbackTarget,
        WorkflowOptions baseOptions)
    {
        if (fallbackTarget.IsOffline)
        {
            return fileOptions with
            {
                GeminiLive = false,
                ApiKey = null,
                FallbackProviderInput = null
            };
        }

        var targetProvider = fallbackTarget.Provider ?? AiProviderType.ManualPrompt;
        return fileOptions with
        {
            ProviderInput = RuntimeEnvironmentService.FormatProviderCode(targetProvider),
            GeminiLive = targetProvider == AiProviderType.ManualPrompt ? false : (baseOptions.GeminiLive ?? true),
            ApiKey = null,
            ModelName = null,
            FallbackProviderInput = null
        };
    }

    public static string SelectGeminiModel(
        IReadOnlyList<GeminiModel> availableModels,
        string? requestedModel,
        TextReader input,
        TextWriter output,
        bool nonInteractive)
    {
        if (availableModels.Count == 0)
        {
            throw new InvalidOperationException("The Gemini API key has no models that support generateContent.");
        }

        var defaultModelId = ResolveDefaultModelId(availableModels);
        var selectedModel = requestedModel;
        if (string.IsNullOrWhiteSpace(selectedModel) && !nonInteractive)
        {
            output.WriteLine();
            output.WriteLine("Gemini models available to this API key:");
            for (var index = 0; index < availableModels.Count; index++)
            {
                var model = availableModels[index];
                output.WriteLine($"  [{index + 1}] {model.DisplayName} ({model.ModelId})");
            }

            output.Write($"Select a model [default: {defaultModelId}]: ");
            var selection = input.ReadLine()?.Trim();
            if (int.TryParse(selection, out var modelIndex) && modelIndex >= 1 && modelIndex <= availableModels.Count)
            {
                selectedModel = availableModels[modelIndex - 1].ModelId;
            }
            else if (!string.IsNullOrWhiteSpace(selection))
            {
                selectedModel = selection;
            }
        }

        selectedModel = string.IsNullOrWhiteSpace(selectedModel)
            ? defaultModelId
            : selectedModel.Trim();
        if (selectedModel.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
        {
            selectedModel = selectedModel["models/".Length..];
        }

        var match = availableModels.FirstOrDefault(model =>
            string.Equals(model.ModelId, selectedModel, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            var recommendations = string.Join(
                ", ",
                ModelCatalogService.GetRecommendations(AiProviderType.GoogleGemini)
                    .Where(r => r.IsRecommended)
                    .Select(r => r.ModelId));
            throw new InvalidOperationException(
                $"Gemini model '{selectedModel}' is not available for generateContent with this API key. " +
                $"Models may be retired, embedding/media-only, or restricted to another tier/region. " +
                $"Recommended: {recommendations}. Official docs: {ModelCatalogService.GeminiModelsDocsUrl} (or run --list-models).");
        }

        return match.ModelId;
    }

    private static string ResolveDefaultModelId(IReadOnlyList<GeminiModel> availableModels)
    {
        var envModel = Environment.GetEnvironmentVariable(RuntimeEnvironmentService.GeminiModelEnvVar)?.Trim();
        if (!string.IsNullOrWhiteSpace(envModel))
        {
            var normalizedEnv = envModel.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                ? envModel["models/".Length..]
                : envModel;
            var envMatch = availableModels.FirstOrDefault(m =>
                string.Equals(m.ModelId, normalizedEnv, StringComparison.OrdinalIgnoreCase));
            if (envMatch is not null)
            {
                return envMatch.ModelId;
            }
        }

        string[] preferredModels =
        [
            RuntimeEnvironmentService.DefaultGeminiModel,
            "gemini-2.5-flash",
            "gemini-2.0-flash",
            "gemini-1.5-flash"
        ];

        foreach (var candidate in preferredModels)
        {
            var match = availableModels.FirstOrDefault(m =>
                string.Equals(m.ModelId, candidate, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match.ModelId;
            }
        }

        var flashModel = availableModels.FirstOrDefault(m =>
            m.ModelId.Contains("flash", StringComparison.OrdinalIgnoreCase));
        return (flashModel ?? availableModels[0]).ModelId;
    }

    public JiraBacklogTicket ExecuteQuickGoal(
        string goalOrTitle,
        string? backlogTypeInput,
        WorkflowOptions baseOptions,
        TextReader input,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseOptions);

        var goalOptions = baseOptions with
        {
            GoalTitle = goalOrTitle,
            BacklogTypeInput = backlogTypeInput
        };

        return Execute(goalOptions, input, output, cancellationToken);
    }

    private static string SaveTicketArtifacts(
        JiraBacklogTicket ticket,
        string outputDirectory,
        bool jsonFileOut,
        ConsoleColorWriter colorWriter,
        DateTimeOffset? timestamp = null,
        bool canonicalLatestPointer = false,
        List<string>? recordedArtifacts = null)
    {
        Directory.CreateDirectory(outputDirectory);

        var (mdPath, jsonPath) = WorkspacePathService.ResolveUniqueArtifactPaths(
            outputDirectory,
            ticket.Title,
            timestamp ?? TimeProvider.System.GetLocalNow(),
            ticket.BacklogType,
            checkJsonCollision: jsonFileOut);
        File.WriteAllText(mdPath, ticket.FormattedMarkdown);
        recordedArtifacts?.Add(mdPath);

        colorWriter.WriteLine();
        colorWriter.WriteSuccess($"Saved Jira Markdown to: {mdPath}");

        string? serializedJson = null;
        if (jsonFileOut)
        {
            serializedJson = JsonSerializer.Serialize(ticket, TicketJsonOptions);
            File.WriteAllText(jsonPath, serializedJson);
            recordedArtifacts?.Add(jsonPath);
            colorWriter.WriteSuccess($"Saved Jira JSON to    : {jsonPath}");
        }

        if (canonicalLatestPointer)
        {
            var canonicalMdPath = Path.Combine(outputDirectory, WorkspacePathService.CanonicalMarkdownFileName);
            File.WriteAllText(canonicalMdPath, ticket.FormattedMarkdown);
            recordedArtifacts?.Add(canonicalMdPath);
            colorWriter.WriteMuted($"  Updated canonical pointer: {canonicalMdPath}");

            if (serializedJson is not null)
            {
                var canonicalJsonPath = Path.Combine(outputDirectory, WorkspacePathService.CanonicalJsonFileName);
                File.WriteAllText(canonicalJsonPath, serializedJson);
                recordedArtifacts?.Add(canonicalJsonPath);
                colorWriter.WriteMuted($"  Updated canonical pointer: {canonicalJsonPath}");
            }
        }

        return mdPath;
    }

    private RunAuditManifest RecordAndMaybeEmitTelemetry(
        WorkflowOptions options,
        string runId,
        AiProviderType provider,
        string? resolvedModel,
        string promptSource,
        string promptHash,
        int promptCharLength,
        int inputCharLength,
        bool usedLiveProvider,
        bool offlineFallback,
        long totalDurationMs,
        IReadOnlyList<StageLatencyMetric> stages,
        TokenUsageMetrics? tokenUsage,
        IReadOnlyList<string> generatedArtifacts,
        int exitCode,
        string outcome,
        string? errorSummary,
        ConsoleColorWriter colorWriter,
        bool emitAuditAndMetrics,
        bool simplifiedInteractivePreview)
    {
        var buildVersion = _runtimeEnvService.Inspect(provider, resolvedModel).BuildVersion;
        var providerCode = RuntimeEnvironmentService.FormatProviderCode(provider);
        var normalizedTokenUsage = tokenUsage is { HasAnyCount: true } ? tokenUsage : null;
        var estimatedCostUsd = TelemetryCostEstimator.EstimateUsd(resolvedModel, normalizedTokenUsage, out var costBasis);

        var manifest = new RunAuditManifest(
            SchemaVersion: RunAuditManifest.CurrentSchemaVersion,
            RunId: runId,
            TimestampUtc: _timeProvider.GetUtcNow(),
            BuildVersion: buildVersion,
            Provider: providerCode,
            Model: resolvedModel,
            PromptSource: string.IsNullOrWhiteSpace(promptSource) ? PromptTemplateService.DefaultPromptFilePath : promptSource,
            PromptHash: promptHash,
            PromptCharLength: Math.Max(0, promptCharLength),
            InputCharLength: Math.Max(0, inputCharLength),
            UsedLiveProvider: usedLiveProvider,
            OfflineFallback: offlineFallback,
            LatencySamplingPolicy: RunAuditManifest.DefaultLatencySamplingPolicy,
            Stages: stages,
            TokenUsage: normalizedTokenUsage,
            EstimatedCostUsd: estimatedCostUsd,
            CostEstimateBasis: costBasis,
            GeneratedArtifacts: generatedArtifacts,
            ExitCode: exitCode,
            Outcome: outcome,
            ErrorSummary: errorSummary);

        LastRunAuditManifest = manifest;

        if (!emitAuditAndMetrics)
        {
            return manifest;
        }

        var telemetryModel = string.IsNullOrWhiteSpace(resolvedModel) ? "default" : resolvedModel;
        LogEvents.RunTelemetrySummary(
            _logger,
            runId,
            providerCode,
            telemetryModel,
            Math.Max(0, totalDurationMs),
            normalizedTokenUsage?.InputTokens,
            normalizedTokenUsage?.OutputTokens,
            normalizedTokenUsage?.TotalTokens,
            outcome);

        string? writtenAuditPath = null;
        if (!string.IsNullOrWhiteSpace(options.AuditOutputPath))
        {
            writtenAuditPath = RunAuditManifestWriter.WriteRedacted(options.AuditOutputPath, manifest, _secretRedactor);
            LogEvents.RunAuditManifestWritten(_logger, runId, writtenAuditPath);
        }

        if (exitCode == 0 && !simplifiedInteractivePreview && (options.ShowMetrics || options.Verbose))
        {
            WriteTelemetrySummaryToConsole(colorWriter, manifest, totalDurationMs, writtenAuditPath);
        }

        return manifest;
    }

    private static void WriteTelemetrySummaryToConsole(
        ConsoleColorWriter colorWriter,
        RunAuditManifest manifest,
        long totalDurationMs,
        string? writtenAuditPath)
    {
        colorWriter.WriteLine();
        colorWriter.WriteMuted(
            $"  [metrics] runId={manifest.RunId} provider={manifest.Provider} model={manifest.Model ?? "default"} total={Math.Max(0, totalDurationMs)}ms outcome={manifest.Outcome}");

        if (manifest.Stages.Count > 0)
        {
            var stageSummary = string.Join(
                " | ",
                manifest.Stages.Select(s => $"{s.Stage}={s.DurationMs}ms({s.Status})"));
            colorWriter.WriteMuted($"  [metrics] stages: {stageSummary}");
        }

        if (manifest.TokenUsage is { HasAnyCount: true } usage)
        {
            static string FormatCount(int? value) => value?.ToString() ?? "n/a";
            var tokenParts = new List<string>
            {
                $"input={FormatCount(usage.InputTokens)}",
                $"output={FormatCount(usage.OutputTokens)}",
                $"total={FormatCount(usage.TotalTokens)}"
            };

            if (usage.CacheReadTokens is int cacheRead)
            {
                tokenParts.Add($"cacheRead={cacheRead}");
            }

            if (usage.ReasoningTokens is int reasoning)
            {
                tokenParts.Add($"reasoning={reasoning}");
            }

            var costText = manifest.EstimatedCostUsd is decimal usd
                ? $" | estCost=${usd:F6} ({manifest.CostEstimateBasis})"
                : string.Empty;
            colorWriter.WriteMuted($"  [metrics] tokens: {string.Join(" ", tokenParts)}{costText}");
        }
        else
        {
            colorWriter.WriteMuted("  [metrics] tokens: n/a (not reported by provider or offline mode)");
        }

        if (!string.IsNullOrWhiteSpace(writtenAuditPath))
        {
            colorWriter.WriteMuted($"  [metrics] audit: {writtenAuditPath}");
        }
    }

    private static IReadOnlyList<StageLatencyMetric> AggregateStageMetrics(IReadOnlyList<RunAuditManifest> manifests)
    {
        if (manifests.Count == 0)
        {
            return [];
        }

        var orderedStageNames = new[] { "Collect", "Ground", "Expand", "Generate", "FormatSave" };
        var grouped = manifests
            .SelectMany(m => m.Stages)
            .GroupBy(s => s.Stage, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var result = new List<StageLatencyMetric>(grouped.Count);
        foreach (var stageName in orderedStageNames)
        {
            if (grouped.TryGetValue(stageName, out var entries))
            {
                result.Add(MergeStageGroup(stageName, entries));
                grouped.Remove(stageName);
            }
        }

        foreach (var extra in grouped)
        {
            result.Add(MergeStageGroup(extra.Key, extra.Value));
        }

        return result;
    }

    private static StageLatencyMetric MergeStageGroup(string stageName, IReadOnlyList<StageLatencyMetric> entries)
    {
        var minStart = entries.Min(e => e.StartedAtUtc);
        var maxEnd = entries.Max(e => e.EndedAtUtc);
        var totalMs = entries.Sum(e => e.DurationMs);
        var status = entries.Any(e => string.Equals(e.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
            ? "cancelled"
            : entries.Any(e => string.Equals(e.Status, "failed", StringComparison.OrdinalIgnoreCase))
                ? "failed"
                : entries.Any(e => string.Equals(e.Status, "fallback", StringComparison.OrdinalIgnoreCase))
                    ? "fallback"
                    : entries.Any(e => string.Equals(e.Status, "ok", StringComparison.OrdinalIgnoreCase))
                        ? "ok"
                        : "skipped";

        return new StageLatencyMetric(stageName, minStart, maxEnd, totalMs, status);
    }

    private TicketMetadata BuildTicketMetadata(
        AiProviderType provider,
        string? resolvedModel,
        string? promptPath,
        string? promptTemplateOverride = null)
    {
        var fallbackPath = string.IsNullOrWhiteSpace(promptPath)
            ? PromptTemplateService.DefaultPromptFilePath
            : promptPath;
        var promptHashSource = !string.IsNullOrWhiteSpace(promptTemplateOverride)
            ? promptTemplateOverride
            : _promptService.TryLoadTemplate(fallbackPath, out var rawTemplate, out _)
                ? rawTemplate
                : fallbackPath;
        var promptHash = TicketMetadata.ComputePromptHash(promptHashSource);
        var sanitizedPromptSource = SanitizePromptSource(promptPath);
        if (_secretRedactor is not null)
        {
            sanitizedPromptSource = _secretRedactor.Redact(sanitizedPromptSource);
        }

        sanitizedPromptSource = SecretRedactor.RedactPatterns(sanitizedPromptSource);

        var safeModel = resolvedModel?.Trim();
        if (!string.IsNullOrWhiteSpace(safeModel))
        {
            if (_secretRedactor is not null)
            {
                safeModel = _secretRedactor.Redact(safeModel);
            }

            safeModel = SecretRedactor.RedactPatterns(safeModel);
        }
        else
        {
            safeModel = null;
        }

        return new TicketMetadata(
            SchemaVersion: TicketMetadata.CurrentSchemaVersion,
            GeneratedAtUtc: _timeProvider.GetUtcNow(),
            Provider: RuntimeEnvironmentService.FormatProviderCode(provider),
            Model: safeModel,
            PromptSource: sanitizedPromptSource,
            PromptHash: promptHash);
    }

    internal static string SanitizePromptSource(string? promptPath)
    {
        if (string.IsNullOrWhiteSpace(promptPath))
        {
            return PromptTemplateService.DefaultPromptFilePath;
        }

        var trimmed = promptPath.Trim();
        if (trimmed.StartsWith("remote:", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        var slashNormalized = trimmed.Replace('\\', '/');
        var promptsMarker = "/prompts/";
        var markerIndex = slashNormalized.LastIndexOf(promptsMarker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex >= 0)
        {
            return $"prompts/{slashNormalized[(markerIndex + promptsMarker.Length)..]}";
        }

        if (slashNormalized.StartsWith("prompts/", StringComparison.OrdinalIgnoreCase))
        {
            return $"prompts/{slashNormalized["prompts/".Length..]}";
        }

        return Path.GetFileName(slashNormalized);
    }
}
