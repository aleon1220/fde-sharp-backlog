using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Workflow;

namespace SmartBacklogAssistant.Services;

/// <summary>
/// Renders crisp, color-coded diagnostic tables and workspace configuration views
/// shared between headless <c>backlog status</c> / <c>backlog config</c> subcommands
/// and the interactive REPL (<c>/status</c>, <c>/config</c>).
/// </summary>
public sealed class WorkspaceDiagnosticService
{
    private readonly WorkspacePathService _workspaceService;
    private readonly RuntimeEnvironmentService _runtimeEnvService;
    private readonly GeminiSecretProvider _secretProvider;
    private readonly CliSettingsService _settingsService;
    private readonly AiModelOrchestrator _modelOrchestrator;
    private readonly AiProviderOrchestrator _providerOrchestrator;
    private readonly Func<string, string?> _environmentReader;
    private readonly PromptTemplateService _promptService;
    private readonly ApiKeyManagementService _apiKeyService;

    public WorkspaceDiagnosticService(
        WorkspacePathService? workspaceService = null,
        RuntimeEnvironmentService? runtimeEnvService = null,
        GeminiSecretProvider? secretProvider = null,
        CliSettingsService? settingsService = null,
        AiModelOrchestrator? modelOrchestrator = null,
        AiProviderOrchestrator? providerOrchestrator = null,
        Func<string, string?>? environmentReader = null,
        PromptTemplateService? promptService = null,
        ApiKeyManagementService? apiKeyService = null)
    {
        _workspaceService = workspaceService ?? new WorkspacePathService();
        _runtimeEnvService = runtimeEnvService ?? new RuntimeEnvironmentService();
        _secretProvider = secretProvider ?? new GeminiSecretProvider();
        _settingsService = settingsService ?? new CliSettingsService();
        _modelOrchestrator = modelOrchestrator ?? new AiModelOrchestrator();
        _providerOrchestrator = providerOrchestrator ?? new AiProviderOrchestrator();
        _environmentReader = environmentReader ?? Environment.GetEnvironmentVariable;
        _promptService = promptService ?? new PromptTemplateService();
        if (apiKeyService is not null)
        {
            _apiKeyService = apiKeyService;
        }
        else
        {
            var fallbackStore = new SessionEnvironmentStore(
                externalReader: _environmentReader == Environment.GetEnvironmentVariable ? null : _environmentReader);
            _apiKeyService = new ApiKeyManagementService(
                environmentStore: fallbackStore,
                openAiGatewayClient: _providerOrchestrator.OpenAiGateway,
                copilotGateway: _providerOrchestrator.CopilotGateway);
        }
    }

    public int RenderStatusTable(
        WorkflowOptions options,
        TextWriter output,
        CliSettings? settingsOverride = null,
        SecretRedactor? secretRedactor = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        cancellationToken.ThrowIfCancellationRequested();

        var baseWorkspace = _workspaceService.Resolve(options.WorkspaceRoot);
        var settings = settingsOverride ?? _settingsService.Load(baseWorkspace);
        var workspace = _workspaceService.ApplySettings(baseWorkspace, settings);
        var resolvedTheme = ConsoleColorWriter.ResolveTheme(options.CliTheme, settings.Theme);
        var color = new ConsoleColorWriter(output, theme: resolvedTheme);

        var activeProvider = ResolveEffectiveProvider(options, settings);
        var effectiveModel = options.ModelName ?? settings.ModelName;
        var effectiveLive = options.GeminiLive ?? settings.GeminiLive ?? true;
        var effectiveJson = options.JsonFileOut ?? settings.JsonFileOut;
        var effectiveTimeout = AiHttpClientFactory.ResolveEffectiveTimeout(
            options.TimeoutSeconds,
            options.PersistedTimeoutSeconds ?? settings.ProviderTimeoutSeconds,
            _environmentReader,
            explicitOverride: options.TimeoutOverride);
        var logging = CliLogLevelResolver.ResolveEffectiveLogging(options, settings, _environmentReader);

        var runtimeInfo = _runtimeEnvService.Inspect(activeProvider, effectiveModel);
        var secret = _secretProvider.Resolve(activeProvider == AiProviderType.GoogleGemini ? options.ApiKey : null);
        var copilotDiag = _providerOrchestrator.CopilotGateway.InspectDiagnostics();
        var openAiDiag = _providerOrchestrator.ResolveOpenAiGatewayConfig(
            explicitApiKey: activeProvider == AiProviderType.OpenAiGateway ? options.ApiKey : null,
            explicitBaseUrl: options.OpenAiBaseUrl,
            persistedBaseUrl: settings.OpenAiBaseUrl,
            explicitWireApi: options.OpenAiWireApi,
            persistedWireApi: settings.OpenAiWireApi);
        var xaiDiag = _providerOrchestrator.ResolveXaiGrokConfig(
            explicitApiKey: activeProvider == AiProviderType.XaiGrok ? options.ApiKey : null,
            explicitBaseUrl: activeProvider == AiProviderType.XaiGrok ? options.OpenAiBaseUrl : null,
            persistedXaiBaseUrl: settings.XaiBaseUrl,
            explicitWireApi: activeProvider == AiProviderType.XaiGrok ? options.OpenAiWireApi : null,
            persistedWireApi: settings.OpenAiWireApi);

        var offlineWarnings = new List<(AiProviderType Provider, ProviderKeyMetadata Metadata, ApiKeyFormatValidationResult Validation)>();
        var warningsByProvider = new Dictionary<AiProviderType, ApiKeyFormatValidationResult>();
        foreach (var managedProvider in ApiKeyManagementService.SupportedProviders)
        {
            var persistedUrl = managedProvider == AiProviderType.XaiGrok ? settings.XaiBaseUrl : settings.OpenAiBaseUrl;
            var status = _apiKeyService.GetProviderStatus(
                managedProvider,
                options.OpenAiBaseUrl,
                settings.OpenAiBaseUrl,
                options.OpenAiWireApi,
                settings.OpenAiWireApi,
                settings.XaiBaseUrl);
            var candidateKey = managedProvider == activeProvider && !string.IsNullOrWhiteSpace(options.ApiKey)
                ? options.ApiKey.Trim()
                : status.IsConfigured && !string.IsNullOrWhiteSpace(status.ActiveEnvVar)
                    ? _apiKeyService.EnvironmentStore.Read(status.ActiveEnvVar)
                    : null;
            if (string.IsNullOrWhiteSpace(candidateKey))
            {
                continue;
            }

            var validation = _apiKeyService.ValidateKeyFormat(
                managedProvider,
                candidateKey,
                options.OpenAiBaseUrl,
                persistedUrl);
            if (!validation.IsValid)
            {
                offlineWarnings.Add((managedProvider, status.Metadata, validation));
                warningsByProvider[managedProvider] = validation;
            }
        }

        var inputFiles = _workspaceService.GetInputFiles(workspace.InputDirectory);
        var outputFiles = Directory.Exists(workspace.OutputDirectory)
            ? Directory.EnumerateFiles(workspace.OutputDirectory).Count()
            : 0;
        var diskPromptPath = _promptService.TryFindExistingPromptPath(options.PromptFilePath);
        var hasEmbeddedPrompt = diskPromptPath is null && _promptService.TryReadEmbeddedPromptTemplate(options.PromptFilePath) is not null;
        var promptReady = diskPromptPath is not null || hasEmbeddedPrompt;
        var promptStatusDisplay = diskPromptPath is not null
            ? (File.Exists(options.PromptFilePath) ? options.PromptFilePath : diskPromptPath)
            : hasEmbeddedPrompt
                ? $"{options.PromptFilePath} (bundled in binary)"
                : $"{options.PromptFilePath} (built-in fallback)";
        var isWsl = WorkspacePathService.IsWslEnvironment();

        var platformSummary = isWsl
            ? $"{runtimeInfo.OsPlatform} (WSL2) | {runtimeInfo.FrameworkDescription}"
            : $"{runtimeInfo.OsPlatform} ({runtimeInfo.ProcessArchitecture}) | {runtimeInfo.FrameworkDescription}";

        var hasGeminiWarning = warningsByProvider.ContainsKey(AiProviderType.GoogleGemini);
        var geminiSummary = secret.IsConfigured
            ? hasGeminiWarning
                ? $"{secret.SourceDetail} [{secret.MaskedKey}] [!] format warning"
                : $"{secret.SourceDetail} [{secret.MaskedKey}]"
            : $"Not set ({secret.KeyPortalUrl})";
        var geminiColor = hasGeminiWarning
            ? ConsoleColor.Red
            : secret.IsConfigured
                ? ConsoleColor.Green
                : ConsoleColor.Yellow;

        var hasOpenAiWarning = warningsByProvider.ContainsKey(AiProviderType.OpenAiGateway);
        var openAiSummary = !openAiDiag.IsValidBaseUrl
            ? openAiDiag.ValidationError!
            : openAiDiag.HasApiKey
                ? hasOpenAiWarning
                    ? $"{openAiDiag.ApiKeySourceDetail} [{openAiDiag.MaskedApiKey}] [!] format warning"
                    : $"{openAiDiag.ApiKeySourceDetail} [{openAiDiag.MaskedApiKey}] @ {openAiDiag.BaseUrl} ({openAiDiag.WireApiCode})"
                : openAiDiag.IsCustomBaseUrl
                    ? $"Needs OPENAI_API_KEY @ {openAiDiag.BaseUrl} ({openAiDiag.WireApiCode})"
                    : $"Not set ({openAiDiag.BaseUrl} | {openAiDiag.WireApiCode})";
        var openAiColor = !openAiDiag.IsValidBaseUrl || hasOpenAiWarning
            ? ConsoleColor.Red
            : openAiDiag.HasApiKey
                ? ConsoleColor.Green
                : ConsoleColor.Yellow;

        var hasXaiWarning = warningsByProvider.ContainsKey(AiProviderType.XaiGrok);
        var xaiSummary = !xaiDiag.IsValidBaseUrl
            ? xaiDiag.ValidationError!
            : xaiDiag.HasApiKey
                ? hasXaiWarning
                    ? $"{xaiDiag.ApiKeySourceDetail} [{xaiDiag.MaskedApiKey}] [!] format warning"
                    : $"{xaiDiag.ApiKeySourceDetail} [{xaiDiag.MaskedApiKey}] @ {xaiDiag.BaseUrl} ({xaiDiag.WireApiCode})"
                : $"Not set ({xaiDiag.BaseUrl} | {ApiKeyManagementService.XaiApiKeysUrl})";
        var xaiColor = !xaiDiag.IsValidBaseUrl || hasXaiWarning
            ? ConsoleColor.Red
            : xaiDiag.HasApiKey
                ? ConsoleColor.Green
                : ConsoleColor.Yellow;

        var hasCopilotWarning = warningsByProvider.ContainsKey(AiProviderType.GitHubCopilot);
        var copilotSummary = hasCopilotWarning
            ? $"{copilotDiag.Summary} [!] token format warning"
            : copilotDiag.Summary;
        var copilotColor = hasCopilotWarning
            ? ConsoleColor.Red
            : copilotDiag.RuntimeAvailable
                ? ConsoleColor.Green
                : ConsoleColor.Yellow;

        var preferUnicodeBadges = color.UseColor && ProviderBadgeService.SupportsInteractiveUnicode(_environmentReader);
        var activeProviderBadge = ProviderBadgeService.FormatCliBadge(activeProvider, preferUnicode: preferUnicodeBadges);

        var rows = new List<(string Section, string Setting, string Value, ConsoleColor ValueColor)>
        {
            ("Runtime", "OS & .NET", platformSummary, ConsoleColor.Green),
            ("Runtime", "Build Version", $"v{runtimeInfo.BuildVersion} ({runtimeInfo.BuildConfiguration})", ConsoleColor.Cyan),
            ("Runtime", "CLI Theme", ConsoleColorWriter.FormatThemeDisplay(resolvedTheme), ConsoleColor.Cyan),
            ("Logging", "Log Level", $"{CliLogLevelResolver.FormatLogLevelDisplay(logging.Level)} ({logging.LevelSource})", CliLogLevelResolver.GetLogLevelColor(logging.Level)),
            ("Logging", "Log Format", $"{CliLogLevelResolver.FormatLogFormatCode(logging.Format)} -> stderr ({logging.FormatSource})", ConsoleColor.Cyan),
            ("Paths", "Windows Root", WorkspacePathService.DefaultWindowsWorkspaceRoot, ConsoleColor.Gray),
            ("Paths", "WSL2 Root", WorkspacePathService.DefaultWslWorkspaceRoot, ConsoleColor.Gray),
            ("Paths", "Active In (./in)", $"{workspace.InputDirectory} ({inputFiles.Count} queued)", inputFiles.Count > 0 ? ConsoleColor.Green : ConsoleColor.Yellow),
            ("Paths", "Active Out (./out)", $"{workspace.OutputDirectory} ({outputFiles} file(s))", ConsoleColor.Green),
            ("Paths", "Settings File", _settingsService.GetSettingsFilePath(baseWorkspace), ConsoleColor.DarkGray),
            ("Export", "Artifact Format", effectiveJson ? "ON (.md + .json)" : "OFF (.md only)", effectiveJson ? ConsoleColor.Green : ConsoleColor.Yellow),
            ("Prompts", "Template Source", promptStatusDisplay, promptReady ? ConsoleColor.Green : ConsoleColor.Yellow),
            ("AI", "Active Provider", $"{activeProviderBadge} ({RuntimeEnvironmentService.FormatProviderCode(activeProvider)} | {(effectiveLive ? "Live" : "Offline")})", ConsoleColor.Cyan),
            ("AI", "Active Model", runtimeInfo.EnabledAiModel, ConsoleColor.Green),
            ("AI", "Provider Timeout", AiHttpClientFactory.FormatTimeout(effectiveTimeout), ConsoleColor.Cyan),
            ("AI", "Gemini API Key", geminiSummary, geminiColor),
            ("AI", "OpenAI Gateway", openAiSummary, openAiColor),
            ("AI", "xAI Grok API", xaiSummary, xaiColor),
            ("AI", "Copilot SDK", copilotSummary, copilotColor)
        };

        TerminalUx.WriteDiagnosticTable(
            color,
            "Smart Backlog Assistant — Workspace & AI Status",
            rows);

        color.WriteLine();
        color.WriteSubHeader("AI Provider Matrix:");
        var matrix = _providerOrchestrator.InspectProviderMatrix(
            secret,
            activeProvider,
            effectiveLive,
            options.ApiKey,
            options.OpenAiBaseUrl,
            settings.OpenAiBaseUrl,
            options.OpenAiWireApi,
            settings.OpenAiWireApi,
            settings.XaiBaseUrl);
        foreach (var entry in matrix)
        {
            var hasFormatWarn = warningsByProvider.ContainsKey(entry.Provider);
            var marker = hasFormatWarn ? "[!]" : entry.IsReady ? "[✓]" : "[!]";
            var lineColor = hasFormatWarn ? ConsoleColor.Red : entry.IsReady ? ConsoleColor.Green : ConsoleColor.Yellow;
            var activeTag = entry.Provider == activeProvider ? " (active)" : string.Empty;
            var badge = ProviderBadgeService.FormatCliBadge(entry.Provider, includeDisplayName: false, preferUnicode: preferUnicodeBadges);
            color.WriteColored($"  {marker} ", lineColor);
            color.WriteColored($"{badge} ", ProviderBadgeService.GetBadge(entry.Provider).BrandColor);
            color.WriteColored($"{entry.DisplayName}{activeTag}".PadRight(32), ConsoleColor.White);
            color.WriteColored($"[{entry.Mode}] ".PadRight(16), ConsoleColor.Cyan);
            color.WriteLineColored(entry.Detail, ConsoleColor.DarkGray);
        }

        if (offlineWarnings.Count > 0)
        {
            color.WriteLine();
            color.WriteSubHeader("Key Format Warnings (Offline):");
            foreach (var (_, meta, validation) in offlineWarnings)
            {
                var rawErr = validation.ErrorMessage ?? "API key format validation failed.";
                var safeErr = secretRedactor is not null ? secretRedactor.Redact(rawErr) : SecretRedactor.RedactPatterns(rawErr);
                color.WriteError($"  [!] {meta.Code,-12} {safeErr}");
                if (!string.IsNullOrWhiteSpace(validation.ActionableHint))
                {
                    var safeHint = secretRedactor is not null
                        ? secretRedactor.Redact(validation.ActionableHint)
                        : SecretRedactor.RedactPatterns(validation.ActionableHint);
                    color.WriteMuted($"      hint: {safeHint}");
                }
            }
        }

        if (!options.VerifyStatus)
        {
            return 0;
        }

        color.WriteLine();
        color.WriteSubHeader("Live Provider Verification (--verify):");

        var targets = new List<AiProviderType>();
        if (!string.IsNullOrWhiteSpace(options.ProviderInput))
        {
            if (activeProvider == AiProviderType.ManualPrompt)
            {
                color.WriteMuted("  [i] Manual Prompt mode ('manual') does not require remote authentication.");
                return 0;
            }

            targets.Add(activeProvider);
        }
        else
        {
            foreach (var managedProvider in ApiKeyManagementService.SupportedProviders)
            {
                var status = _apiKeyService.GetProviderStatus(
                    managedProvider,
                    options.OpenAiBaseUrl,
                    settings.OpenAiBaseUrl,
                    options.OpenAiWireApi,
                    settings.OpenAiWireApi,
                    settings.XaiBaseUrl);
                if (status.IsConfigured || (managedProvider == activeProvider && !string.IsNullOrWhiteSpace(options.ApiKey)))
                {
                    targets.Add(managedProvider);
                }
            }
        }

        if (targets.Count == 0)
        {
            color.WriteMuted("  [i] No configured AI provider keys to verify. Run 'backlog keys set <provider>' or pass '--provider <name> --api-key <key>'.");
            return 0;
        }

        var failures = 0;
        foreach (var targetProvider in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var meta = ApiKeyManagementService.GetMetadata(targetProvider);
            var persistedUrl = targetProvider == AiProviderType.XaiGrok ? settings.XaiBaseUrl : settings.OpenAiBaseUrl;
            var explicitKey = targetProvider == activeProvider && !string.IsNullOrWhiteSpace(options.ApiKey)
                ? options.ApiKey.Trim()
                : null;

            var liveResult = TerminalUx.RunWithSpinner(
                $"Verifying {meta.DisplayName}...",
                () => _apiKeyService.VerifyKeyLive(
                    targetProvider,
                    explicitKey,
                    options.OpenAiBaseUrl,
                    persistedUrl,
                    cancellationToken,
                    effectiveTimeout),
                color,
                cancellationToken: cancellationToken);

            if (liveResult.Succeeded)
            {
                var safeSummary = secretRedactor is not null
                    ? secretRedactor.Redact(liveResult.Summary)
                    : SecretRedactor.RedactPatterns(liveResult.Summary);
                color.WriteSuccess($"  [✓] {meta.Code,-12} {safeSummary}");
            }
            else
            {
                failures++;
                var rawErr = liveResult.ErrorMessage ?? liveResult.Summary;
                var safeErr = secretRedactor is not null
                    ? secretRedactor.Redact(rawErr)
                    : SecretRedactor.RedactPatterns(rawErr);
                color.WriteError($"  [!] {meta.Code,-12} {safeErr}");
                if (!string.IsNullOrWhiteSpace(liveResult.ActionableHint))
                {
                    var safeHint = secretRedactor is not null
                        ? secretRedactor.Redact(liveResult.ActionableHint)
                        : SecretRedactor.RedactPatterns(liveResult.ActionableHint);
                    color.WriteMuted($"      hint: {safeHint}");
                }
            }
        }

        return failures > 0 ? 1 : 0;
    }

    public void RenderConfigSummary(
        WorkspaceDirectories baseWorkspace,
        WorkspaceDirectories activeWorkspace,
        CliSettings settings,
        ConsoleColorWriter color)
    {
        var activeProvider = settings.PreferredProvider ?? AiProviderType.GoogleGemini;
        var effectiveVerbosity = settings.DefaultVerbosity ?? OutcomeVerbosity.Balanced;
        var effectiveLogLevel = settings.LogLevel ?? CliLogLevelResolver.DefaultLogLevel;
        var logLevelDisplay = settings.LogLevel is { } persistedLevel
            ? CliLogLevelResolver.FormatLogLevelDisplay(persistedLevel)
            : $"{CliLogLevelResolver.FormatLogLevelDisplay(CliLogLevelResolver.DefaultLogLevel)} (default)";
        var logFormatDisplay = settings.LogFormat is { } persistedFormat
            ? $"{CliLogLevelResolver.FormatLogFormatCode(persistedFormat)} (stderr)"
            : $"{CliLogLevelResolver.FormatLogFormatCode(CliLogLevelResolver.DefaultLogFormat)} (default, stderr)";
        var timeoutDisplay = settings.ProviderTimeoutSeconds is { } configuredTimeout
            ? $"{configuredTimeout}s"
            : $"{AiHttpClientFactory.DefaultProviderTimeoutSeconds}s (default)";

        var preferUnicodeBadges = color.UseColor && ProviderBadgeService.SupportsInteractiveUnicode(_environmentReader);
        var providerBadge = ProviderBadgeService.FormatCliBadge(activeProvider, preferUnicode: preferUnicodeBadges);
        var gatewayUrlValue = activeProvider == AiProviderType.XaiGrok
            ? settings.XaiBaseUrl ?? $"(env / default {OpenAiGatewayClient.DefaultXaiBaseUrl})"
            : settings.OpenAiBaseUrl ?? "(env / default api.openai.com/v1)";
        var hasCustomGateway = activeProvider == AiProviderType.XaiGrok
            ? !string.IsNullOrWhiteSpace(settings.XaiBaseUrl)
            : !string.IsNullOrWhiteSpace(settings.OpenAiBaseUrl);

        var rows = new List<(string Section, string Setting, string Value, ConsoleColor ValueColor)>
        {
            ("Export", "JSON Export (--json)", settings.JsonFileOut ? "ON (.md + .json)" : "OFF (.md only)", settings.JsonFileOut ? ConsoleColor.Green : ConsoleColor.Yellow),
            ("Export", "Latest Pointer", settings.CanonicalLatestPointer ? $"ON ({WorkspacePathService.CanonicalMarkdownFileName})" : "OFF (timestamped slugs only)", settings.CanonicalLatestPointer ? ConsoleColor.Green : ConsoleColor.DarkGray),
            ("Paths", "Input Dir (--in)", activeWorkspace.InputDirectory, ConsoleColor.Cyan),
            ("Paths", "Output Dir (--out)", activeWorkspace.OutputDirectory, ConsoleColor.Cyan),
            ("UI", "CLI Theme (--theme)", ConsoleColorWriter.FormatThemeDisplay(settings.Theme), ConsoleColor.Cyan),
            ("UI", "Verbosity", DescriptionFormatter.FormatVerbosityLabel(effectiveVerbosity), ConsoleColor.Cyan),
            ("Logging", "Log Level", logLevelDisplay, CliLogLevelResolver.GetLogLevelColor(effectiveLogLevel)),
            ("Logging", "Log Format", logFormatDisplay, ConsoleColor.Cyan),
            ("AI", "Provider (--provider)", $"{providerBadge} ({RuntimeEnvironmentService.FormatProviderCode(activeProvider)})", ConsoleColor.Green),
            ("AI", "Live AI (--live)", (settings.GeminiLive ?? true) ? "ON" : "OFF", (settings.GeminiLive ?? true) ? ConsoleColor.Green : ConsoleColor.Yellow),
            ("AI", "Model (--model)", settings.ModelName ?? "automatic", ConsoleColor.Gray),
            ("AI", "Timeout (--timeout)", timeoutDisplay, settings.ProviderTimeoutSeconds is not null ? ConsoleColor.Cyan : ConsoleColor.DarkGray),
            ("AI", "Gateway URL", gatewayUrlValue, !hasCustomGateway ? ConsoleColor.DarkGray : ConsoleColor.Cyan),
            ("AI", "Gateway API", settings.OpenAiWireApi ?? "chat (default)", string.IsNullOrWhiteSpace(settings.OpenAiWireApi) ? ConsoleColor.DarkGray : ConsoleColor.Cyan),
            ("Storage", "settings.json", _settingsService.GetSettingsFilePath(baseWorkspace), ConsoleColor.DarkGray)
        };

        TerminalUx.WriteDiagnosticTable(color, "Smart Backlog Assistant — Configuration", rows);
    }

    public AiProviderType ResolveEffectiveProvider(WorkflowOptions options, CliSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(options.ProviderInput))
        {
            return _modelOrchestrator.ResolveProvider(options.ProviderInput);
        }

        return settings.PreferredProvider ?? AiProviderType.GoogleGemini;
    }
}
