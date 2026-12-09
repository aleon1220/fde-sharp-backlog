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

    public WorkspaceDiagnosticService(
        WorkspacePathService? workspaceService = null,
        RuntimeEnvironmentService? runtimeEnvService = null,
        GeminiSecretProvider? secretProvider = null,
        CliSettingsService? settingsService = null,
        AiModelOrchestrator? modelOrchestrator = null,
        AiProviderOrchestrator? providerOrchestrator = null,
        Func<string, string?>? environmentReader = null,
        PromptTemplateService? promptService = null)
    {
        _workspaceService = workspaceService ?? new WorkspacePathService();
        _runtimeEnvService = runtimeEnvService ?? new RuntimeEnvironmentService();
        _secretProvider = secretProvider ?? new GeminiSecretProvider();
        _settingsService = settingsService ?? new CliSettingsService();
        _modelOrchestrator = modelOrchestrator ?? new AiModelOrchestrator();
        _providerOrchestrator = providerOrchestrator ?? new AiProviderOrchestrator();
        _environmentReader = environmentReader ?? Environment.GetEnvironmentVariable;
        _promptService = promptService ?? new PromptTemplateService();
    }

    public int RenderStatusTable(
        WorkflowOptions options,
        TextWriter output,
        CliSettings? settingsOverride = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);

        var baseWorkspace = _workspaceService.Resolve(options.WorkspaceRoot);
        var settings = settingsOverride ?? _settingsService.Load(baseWorkspace);
        var workspace = _workspaceService.ApplySettings(baseWorkspace, settings);
        var resolvedTheme = ConsoleColorWriter.ResolveTheme(options.CliTheme, settings.Theme);
        var color = new ConsoleColorWriter(output, theme: resolvedTheme);

        var activeProvider = ResolveEffectiveProvider(options, settings);
        var effectiveModel = options.ModelName ?? settings.ModelName;
        var effectiveLive = options.GeminiLive ?? settings.GeminiLive ?? true;
        var effectiveJson = options.JsonFileOut ?? settings.JsonFileOut;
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

        var openAiSummary = !openAiDiag.IsValidBaseUrl
            ? openAiDiag.ValidationError!
            : openAiDiag.HasApiKey
                ? $"{openAiDiag.ApiKeySourceDetail} [{openAiDiag.MaskedApiKey}] @ {openAiDiag.BaseUrl} ({openAiDiag.WireApiCode})"
                : openAiDiag.IsCustomBaseUrl
                    ? $"Needs OPENAI_API_KEY @ {openAiDiag.BaseUrl} ({openAiDiag.WireApiCode})"
                    : $"Not set ({openAiDiag.BaseUrl} | {openAiDiag.WireApiCode})";

        var xaiSummary = !xaiDiag.IsValidBaseUrl
            ? xaiDiag.ValidationError!
            : xaiDiag.HasApiKey
                ? $"{xaiDiag.ApiKeySourceDetail} [{xaiDiag.MaskedApiKey}] @ {xaiDiag.BaseUrl} ({xaiDiag.WireApiCode})"
                : $"Not set ({xaiDiag.BaseUrl} | {ApiKeyManagementService.XaiApiKeysUrl})";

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
            ("AI", "Gemini API Key", secret.IsConfigured ? $"{secret.SourceDetail} [{secret.MaskedKey}]" : $"Not set ({secret.KeyPortalUrl})", secret.IsConfigured ? ConsoleColor.Green : ConsoleColor.Yellow),
            ("AI", "OpenAI Gateway", openAiSummary, !openAiDiag.IsValidBaseUrl ? ConsoleColor.Red : openAiDiag.HasApiKey ? ConsoleColor.Green : ConsoleColor.Yellow),
            ("AI", "xAI Grok API", xaiSummary, !xaiDiag.IsValidBaseUrl ? ConsoleColor.Red : xaiDiag.HasApiKey ? ConsoleColor.Green : ConsoleColor.Yellow),
            ("AI", "Copilot SDK", copilotDiag.Summary, copilotDiag.RuntimeAvailable ? ConsoleColor.Green : ConsoleColor.Yellow)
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
            var marker = entry.IsReady ? "[✓]" : "[!]";
            var lineColor = entry.IsReady ? ConsoleColor.Green : ConsoleColor.Yellow;
            var activeTag = entry.Provider == activeProvider ? " (active)" : string.Empty;
            var badge = ProviderBadgeService.FormatCliBadge(entry.Provider, includeDisplayName: false, preferUnicode: preferUnicodeBadges);
            color.WriteColored($"  {marker} ", lineColor);
            color.WriteColored($"{badge} ", ProviderBadgeService.GetBadge(entry.Provider).BrandColor);
            color.WriteColored($"{entry.DisplayName}{activeTag}".PadRight(32), ConsoleColor.White);
            color.WriteColored($"[{entry.Mode}] ".PadRight(16), ConsoleColor.Cyan);
            color.WriteLineColored(entry.Detail, ConsoleColor.DarkGray);
        }

        return 0;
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
