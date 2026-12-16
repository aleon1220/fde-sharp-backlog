using System.Diagnostics;
using SmartBacklogAssistant.Domain;

namespace SmartBacklogAssistant.Services;

/// <summary>
/// Provides Astral <c>uv</c>-inspired terminal ergonomics: elapsed timers, non-intrusive
/// Braille progress spinners on interactive TTYs, crisp Unicode diagnostic tables,
/// and actionable error diagnostics.
/// </summary>
public static class TerminalUx
{
    private static readonly string[] SpinnerFrames = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];

    public static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed.TotalMilliseconds < 1000)
        {
            return $"{Math.Max(1, (int)Math.Round(elapsed.TotalMilliseconds))}ms";
        }

        return $"{elapsed.TotalSeconds:0.00}s";
    }

    public static void WriteStepDone(
        ConsoleColorWriter color,
        string actionVerb,
        string detail,
        TimeSpan elapsed)
    {
        ArgumentNullException.ThrowIfNull(color);
        color.WriteColored("  ✓ ", ConsoleColor.Green);
        color.WriteColored(actionVerb, ConsoleColor.White);
        color.WriteColored($" {detail}", ConsoleColor.Gray);
        color.WriteColored($" in {FormatElapsed(elapsed)}", ConsoleColor.DarkGray);
        color.WriteLine();
    }

    public static void EnsureCursorVisible(TextWriter? output = null)
    {
        if (Console.IsOutputRedirected)
        {
            return;
        }

        if (output is not null && !ReferenceEquals(output, Console.Out))
        {
            return;
        }

        try
        {
            Console.CursorVisible = true;
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or System.Security.SecurityException)
        {
        }

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                Console.Out.Write("\x1b[?25h");
                Console.Out.Flush();
            }
            catch (IOException)
            {
            }
        }
    }

    public static T RunWithSpinner<T>(
        string message,
        Func<T> work,
        ConsoleColorWriter color,
        bool allowSpinner = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(color);
        cancellationToken.ThrowIfCancellationRequested();

        var useLiveSpinner = allowSpinner &&
                             ReferenceEquals(color.InnerWriter, Console.Out) &&
                             !Console.IsOutputRedirected;

        var stopwatch = Stopwatch.StartNew();

        if (!useLiveSpinner)
        {
            color.WriteMuted($"  ⋯ {message}");
            var directResult = work();
            stopwatch.Stop();
            return directResult;
        }

        try
        {
            Console.CursorVisible = false;
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or System.Security.SecurityException)
        {
        }

        var task = Task.Run(work);
        var frameIndex = 0;
        var lastLength = 0;
        DateTimeOffset? cancelledAt = null;

        try
        {
            while (!task.IsCompleted)
            {
                var displayLabel = cancellationToken.IsCancellationRequested
                    ? "Cancelling..."
                    : message;
                var frame = SpinnerFrames[frameIndex % SpinnerFrames.Length];
                var line = $"  {frame} {displayLabel} ({FormatElapsed(stopwatch.Elapsed)})";
                lastLength = Math.Max(lastLength, line.Length);
                color.Write($"\r{line.PadRight(lastLength)}");
                frameIndex++;

                if (cancellationToken.CanBeCanceled)
                {
                    if (cancellationToken.WaitHandle.WaitOne(85))
                    {
                        cancelledAt ??= DateTimeOffset.UtcNow;
                        if (DateTimeOffset.UtcNow - cancelledAt.Value > TimeSpan.FromSeconds(5))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                        }

                        Thread.Sleep(50);
                    }
                }
                else
                {
                    Thread.Sleep(85);
                }
            }

            return task.GetAwaiter().GetResult();
        }
        finally
        {
            if (lastLength > 0)
            {
                color.Write($"\r{new string(' ', lastLength)}\r");
            }

            EnsureCursorVisible(color.InnerWriter);
            stopwatch.Stop();
        }
    }

    public static void WriteDiagnosticTable(
        ConsoleColorWriter color,
        string title,
        IReadOnlyList<(string Section, string Setting, string Value, ConsoleColor ValueColor)> rows)
    {
        ArgumentNullException.ThrowIfNull(color);
        ArgumentNullException.ThrowIfNull(rows);
        using var _ = color.BeginBatch();

        const int col1Width = 14;
        const int col2Width = 20;
        var col3Width = Math.Max(34, rows.Select(r => r.Value.Length).DefaultIfEmpty(34).Max());
        col3Width = Math.Min(col3Width, 82);

        var topBorder = $"┌{new string('─', col1Width + 2)}┬{new string('─', col2Width + 2)}┬{new string('─', col3Width + 2)}┐";
        var midBorder = $"├{new string('─', col1Width + 2)}┼{new string('─', col2Width + 2)}┼{new string('─', col3Width + 2)}┤";
        var botBorder = $"└{new string('─', col1Width + 2)}┴{new string('─', col2Width + 2)}┴{new string('─', col3Width + 2)}┘";
        var ruleWidth = topBorder.Length;

        color.WriteHorizontalRule(ruleWidth);
        color.WriteHeader(title);
        color.WriteLineColored(topBorder, color.GetSubHeaderColor());

        color.WriteColored("│ ", color.GetSubHeaderColor());
        color.WriteColored("Area".PadRight(col1Width), ConsoleColor.White);
        color.WriteColored(" │ ", color.GetSubHeaderColor());
        color.WriteColored("Setting".PadRight(col2Width), ConsoleColor.White);
        color.WriteColored(" │ ", color.GetSubHeaderColor());
        color.WriteColored("Status / Value".PadRight(col3Width), ConsoleColor.White);
        color.WriteLineColored(" │", color.GetSubHeaderColor());
        color.WriteLineColored(midBorder, color.GetSubHeaderColor());

        foreach (var (section, setting, value, valueColor) in rows)
        {
            var truncatedValue = TruncateMiddle(value, col3Width);

            color.WriteColored("│ ", color.GetSubHeaderColor());
            color.WriteColored(TruncatePad(section, col1Width), ConsoleColor.DarkGray);
            color.WriteColored(" │ ", color.GetSubHeaderColor());
            color.WriteColored(TruncatePad(setting, col2Width), ConsoleColor.White);
            color.WriteColored(" │ ", color.GetSubHeaderColor());
            color.WriteColored(truncatedValue.PadRight(col3Width), valueColor);
            color.WriteLineColored(" │", color.GetSubHeaderColor());
        }

        color.WriteLineColored(botBorder, color.GetSubHeaderColor());
        color.WriteHorizontalRule(ruleWidth);
    }

    private static string TruncateMiddle(string text, int maxWidth)
    {
        if (text.Length <= maxWidth)
        {
            return text;
        }

        if (maxWidth <= 6)
        {
            return text[..(maxWidth - 1)] + "…";
        }

        var tailLength = Math.Min(text.Length / 2, (maxWidth - 1) * 2 / 3);
        var headLength = maxWidth - 1 - tailLength;
        return $"{text[..headLength]}…{text[^tailLength..]}";
    }

    public static void WriteActionableError(
        ConsoleColorWriter errorWriter,
        Exception ex,
        SecretRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(errorWriter);
        ArgumentNullException.ThrowIfNull(ex);

        var root = ex is AggregateException agg && agg.InnerException is not null
            ? agg.InnerException
            : ex;

        var safeMessage = redactor is not null
            ? redactor.Redact(root.Message)
            : SecretRedactor.RedactPatterns(root.Message);

        errorWriter.WriteColored("error: ", ConsoleColor.Red);
        errorWriter.WriteLine(safeMessage);

        var hint = ResolveActionableHint(root);
        if (!string.IsNullOrWhiteSpace(hint))
        {
            var safeHint = redactor is not null
                ? redactor.Redact(hint)
                : SecretRedactor.RedactPatterns(hint);
            errorWriter.WriteColored("hint : ", ConsoleColor.Yellow);
            errorWriter.WriteLine(safeHint);
        }
    }

    public static string? ResolveActionableHint(Exception ex)
    {
        if (ex is MissingCredentialsException missingCredEx && !string.IsNullOrWhiteSpace(missingCredEx.ActionableHint))
        {
            return missingCredEx.ActionableHint;
        }

        if (ex is ApiKeyValidationException keyEx && !string.IsNullOrWhiteSpace(keyEx.ActionableHint))
        {
            return keyEx.ActionableHint;
        }

        if (ex is EgressBlockedException egressEx)
        {
            return egressEx.ActionableHint;
        }

        var msg = ex.Message;

        if (msg.Contains("log level", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("--log-level", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains(CliLogLevelResolver.LogLevelEnvVar, StringComparison.OrdinalIgnoreCase))
        {
            return $"Use '--log-level <{CliLogLevelResolver.ValidLevelsDisplay}>' or set {CliLogLevelResolver.LogLevelEnvVar} (default: Warning; --verbose = Debug, --quiet = None).";
        }

        if (msg.Contains("log format", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("--log-format", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains(CliLogLevelResolver.LogFormatEnvVar, StringComparison.OrdinalIgnoreCase))
        {
            return $"Use '--log-format <{CliLogLevelResolver.ValidFormatsDisplay}>' or set {CliLogLevelResolver.LogFormatEnvVar} (logs always write to stderr).";
        }

        if (msg.Contains("Interactive selection", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("--select", StringComparison.OrdinalIgnoreCase))
        {
            return "Pass an explicit target with '--copy <clean|title|desc|story|ac|raw|md>' when running with '--non-interactive' or in a headless pipeline.";
        }

        if (ex is FileNotFoundException)
        {
            return "Run 'backlog status' to inspect ./in paths, or pass an explicit file with '-i <path>'.";
        }

        if (ex is TimeoutException || (ex is OperationCanceledException && ex.InnerException is TimeoutException))
        {
            return $"Provider request timed out. Increase timeout via '--timeout <seconds>' or {AiHttpClientFactory.ProviderTimeoutEnvVar} (default: {AiHttpClientFactory.DefaultProviderTimeoutSeconds}s), check network connectivity, or rerun with '--offline'.";
        }

        if (ex is OperationCanceledException)
        {
            return "Operation was cancelled. Rerun the command when ready.";
        }

        if (ex is HttpRequestException)
        {
            return "Check network/proxy connectivity or rerun with '--offline' for deterministic local drafting.";
        }

        if (msg.Contains("wire API", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("--wire-api", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains(OpenAiGatewayClient.WireApiEnvVar, StringComparison.OrdinalIgnoreCase))
        {
            return $"Use '--wire-api <{OpenAiGatewayClient.ValidWireApisDisplay}>' or set {OpenAiGatewayClient.WireApiEnvVar} (default: chat).";
        }

        if (msg.Contains("Gateway URL", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("--gateway-url", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains(OpenAiGatewayClient.BaseUrlEnvVar, StringComparison.OrdinalIgnoreCase))
        {
            return $"Pass a valid http:// or https:// base URL via '--gateway-url <url>' or {OpenAiGatewayClient.BaseUrlEnvVar} (e.g. https://api.openai.com/v1).";
        }

        if (msg.Contains("backlog keys", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("--scope", StringComparison.OrdinalIgnoreCase))
        {
            return "Run 'backlog keys --help' or 'backlog keys status' to inspect provider API keys (providers: gemini, openai, grok, azure, claude, copilot-sdk).";
        }

        if (AiHttpResiliencePolicy.IsPermanentQuotaOrBillingError(msg) ||
            (msg.Contains("billing", StringComparison.OrdinalIgnoreCase) &&
             (msg.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
              msg.Contains("limit", StringComparison.OrdinalIgnoreCase) ||
              msg.Contains("credit", StringComparison.OrdinalIgnoreCase))) ||
            (msg.Contains("exceeded", StringComparison.OrdinalIgnoreCase) &&
             msg.Contains("quota", StringComparison.OrdinalIgnoreCase)))
        {
            return $"Provider quota or billing limit is exhausted ({ResolveProviderPortalUrl(msg)}). Check your plan/billing balance, switch models or providers ('-m' / '--provider'), or rerun with '--offline'.";
        }

        if (msg.Contains("429", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("rate_limit_exceeded", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("Too Many Requests", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("overloaded_error", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("HTTP 529", StringComparison.OrdinalIgnoreCase))
        {
            return "Provider rate limit or temporary overload reached (automatic retries exhausted). Wait briefly (honor Retry-After), switch models with '-m <model>', or rerun with '--offline'.";
        }

        if (msg.Contains("Incorrect API key", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("API key", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("invalid_api_key", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("authentication_error", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("permission_error", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("401", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("403", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("COPILOT_GITHUB_TOKEN", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("GITHUB_TOKEN", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("invalid token", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("expired token", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("missing token", StringComparison.OrdinalIgnoreCase))
        {
            if (msg.Contains("Anthropic", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("Claude", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
            {
                return $"Verify ANTHROPIC_API_KEY at {ApiKeyManagementService.AnthropicApiKeysUrl} via 'backlog keys verify claude', update via 'backlog keys set claude', or rerun with '--offline'.";
            }

            if (msg.Contains("Azure", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("AZURE_OPENAI", StringComparison.OrdinalIgnoreCase))
            {
                return $"Verify {OpenAiGatewayClient.AzureApiKeyEnvVar} (+ {OpenAiGatewayClient.AzureEndpointEnvVar}) via 'backlog keys verify azure' / 'backlog keys set azure', or rerun with '--offline'.";
            }

            if (msg.Contains("GitHub", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("Copilot", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("COPILOT_GITHUB_TOKEN", StringComparison.OrdinalIgnoreCase))
            {
                return $"Verify COPILOT_GITHUB_TOKEN / GITHUB_TOKEN at {ApiKeyManagementService.GitHubTokensUrl} via 'backlog keys verify copilot-sdk' / 'backlog keys set copilot-sdk', or run 'copilot login'.";
            }

            if (msg.Contains("xAI", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("Grok", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("x.ai", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains(OpenAiGatewayClient.XaiApiKeyEnvVar, StringComparison.OrdinalIgnoreCase) ||
                msg.Contains(OpenAiGatewayClient.GrokApiKeyEnvVar, StringComparison.OrdinalIgnoreCase))
            {
                return $"Verify {OpenAiGatewayClient.XaiApiKeyEnvVar} (must start with 'xai-' from {ApiKeyManagementService.XaiApiKeysUrl}; remove quotes/Bearer). Test via 'backlog keys verify grok', update via 'backlog keys set grok', or rerun with '--offline'.";
            }

            if (msg.Contains("OpenAI", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("gateway", StringComparison.OrdinalIgnoreCase))
            {
                return $"Verify {OpenAiGatewayClient.ApiKeyEnvVar} (+ optional {OpenAiGatewayClient.BaseUrlEnvVar}) via 'backlog keys verify openai' / 'backlog keys set openai', pass '--api-key <key>', or rerun with '--offline'.";
            }

            return $"Verify GEMINI_API_KEY at {GeminiSecretProvider.GeminiApiKeysUrl} via 'backlog keys verify gemini' / 'backlog keys set gemini', pass '--api-key <key>', or use '--offline' / '--provider copilot-sdk'.";
        }

        if (msg.Contains("Copilot", StringComparison.OrdinalIgnoreCase) &&
            (msg.Contains("unavailable", StringComparison.OrdinalIgnoreCase) ||
             msg.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
             msg.Contains("login", StringComparison.OrdinalIgnoreCase)))
        {
            return "Run 'copilot login', set COPILOT_GITHUB_TOKEN / GITHUB_TOKEN + COPILOT_CLI_PATH / COPILOT_CLI_URL, build with '-p:CopilotSkipCliDownload=false', or pass '--offline'.";
        }

        if (msg.Contains("model", StringComparison.OrdinalIgnoreCase) &&
            (msg.Contains("not supported", StringComparison.OrdinalIgnoreCase) ||
             msg.Contains("not available", StringComparison.OrdinalIgnoreCase) ||
             msg.Contains("unsupported", StringComparison.OrdinalIgnoreCase) ||
             msg.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
             msg.Contains("deprecated", StringComparison.OrdinalIgnoreCase) ||
             msg.Contains("retired", StringComparison.OrdinalIgnoreCase) ||
             msg.Contains("does not exist", StringComparison.OrdinalIgnoreCase)))
        {
            var docs = msg.Contains("Copilot", StringComparison.OrdinalIgnoreCase)
                ? ModelCatalogService.CopilotSupportedModelsDocsUrl
                : msg.Contains("Azure", StringComparison.OrdinalIgnoreCase)
                    ? ModelCatalogService.AzureOpenAiModelsDocsUrl
                    : msg.Contains("xAI", StringComparison.OrdinalIgnoreCase) || msg.Contains("Grok", StringComparison.OrdinalIgnoreCase)
                        ? ModelCatalogService.XaiModelsDocsUrl
                        : msg.Contains("OpenAI", StringComparison.OrdinalIgnoreCase)
                            ? ModelCatalogService.OpenAiModelsDocsUrl
                            : msg.Contains("Claude", StringComparison.OrdinalIgnoreCase) || msg.Contains("Anthropic", StringComparison.OrdinalIgnoreCase)
                                ? ModelCatalogService.AnthropicModelsDocsUrl
                                : ModelCatalogService.GeminiModelsDocsUrl;

            return $"Selected model may be retired, embedding/media-only, or restricted by your plan/region/policy. Official docs: {docs} — or run 'backlog models' / Workspace & Settings -> [1] AI Providers Management.";
        }

        return null;
    }

    private static string ResolveProviderPortalUrl(string msg)
    {
        if (msg.Contains("Anthropic", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("Claude", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
        {
            return ApiKeyManagementService.AnthropicApiKeysUrl;
        }

        if (msg.Contains("Azure", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("AZURE_OPENAI", StringComparison.OrdinalIgnoreCase))
        {
            return ApiKeyManagementService.AzureAiPortalUrl;
        }

        if (msg.Contains("GitHub", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("Copilot", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("COPILOT_GITHUB_TOKEN", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("GITHUB_TOKEN", StringComparison.OrdinalIgnoreCase))
        {
            return ApiKeyManagementService.GitHubTokensUrl;
        }

        if (msg.Contains("xAI", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("Grok", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("x.ai", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains(OpenAiGatewayClient.XaiApiKeyEnvVar, StringComparison.OrdinalIgnoreCase) ||
            msg.Contains(OpenAiGatewayClient.GrokApiKeyEnvVar, StringComparison.OrdinalIgnoreCase))
        {
            return ApiKeyManagementService.XaiApiKeysUrl;
        }

        if (msg.Contains("OpenAI", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("gateway", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains(OpenAiGatewayClient.ApiKeyEnvVar, StringComparison.OrdinalIgnoreCase))
        {
            return ApiKeyManagementService.OpenAiApiKeysUrl;
        }

        return GeminiSecretProvider.GeminiApiKeysUrl;
    }

    private static string TruncatePad(string text, int width)
    {
        if (text.Length > width)
        {
            return text[..(width - 1)] + "…";
        }

        return text.PadRight(width);
    }
}
