using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;

namespace SmartBacklogAssistant.Tests.Integration;

public sealed class CliSubcommandTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _promptFile;

    public CliSubcommandTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"sba-cli-subcmds-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);

        _promptFile = Path.Combine(_tempRoot, "prompt.md");
        File.WriteAllText(_promptFile, "# Test Prompt\nAnalyze the following notes:\n{{RAW_DATA}}");
    }

    [Theory]
    [InlineData(new[] { "--help" }, "SUBCOMMANDS (Astral uv style):")]
    [InlineData(new[] { "process", "--help" }, "Process Discovery Files")]
    [InlineData(new[] { "draft", "--help" }, "Draft Backlog Item from Goal or Title")]
    [InlineData(new[] { "config", "--help" }, "View or Persist Workspace Configuration")]
    [InlineData(new[] { "preview", "--help" }, "Preview Saved Markdown Outcome")]
    [InlineData(new[] { "status", "--help" }, "Workspace & AI Diagnostics")]
    public void Execute_HelpCommands_RenderScannableSubcommandDocumentation(string[] args, string expectedHeading)
    {
        var (exitCode, stdout, stderr) = RunCli(args);

        Assert.Equal(0, exitCode);
        Assert.Contains(expectedHeading, stdout);
        Assert.Empty(stderr);
    }

    [Fact]
    public void Execute_ConfigSubcommand_PersistsJsonInOutThemeAndProviderOverrides()
    {
        var customIn = Path.Combine(_tempRoot, "custom-in");
        var customOut = Path.Combine(_tempRoot, "custom-out");
        var (exitCode, text, stderr) = RunCli([
            "-w", _tempRoot, "config", "--json", "on", "--in", customIn, "--out", customOut,
            "--theme", "uv", "--provider", "copilot-sdk", "--live", "off", "--verbosity", "minimalistic"
        ]);

        Assert.Equal(0, exitCode);
        Assert.True(Directory.Exists(customIn));
        Assert.True(Directory.Exists(customOut));

        var saved = new CliSettingsService().Load(new WorkspacePathService(_ => null).Resolve(_tempRoot));
        Assert.True(saved.JsonFileOut);
        Assert.Equal(customIn, saved.CustomInputDirectory);
        Assert.Equal(customOut, saved.CustomOutputDirectory);
        Assert.Equal(CliThemeStyle.Uv, saved.Theme);
        Assert.Equal(AiProviderType.GitHubCopilot, saved.PreferredProvider);
        Assert.False(saved.GeminiLive);
        Assert.Equal(OutcomeVerbosity.Minimalistic, saved.DefaultVerbosity);

        Assert.Contains("✓ Saved", text);
        Assert.Contains("Smart Backlog Assistant — Configuration", text);
        Assert.Empty(stderr);
    }

    [Fact]
    public void Execute_ConfigShowAndReset_DisplaysAndResetsSettings()
    {
        Assert.Equal(0, RunCli(["-w", _tempRoot, "config", "--json", "on", "--theme", "kubectl"]).ExitCode);
        var (showExit, showText, _) = RunCli(["-w", _tempRoot, "config", "--show"]);
        Assert.Equal(0, showExit);
        Assert.Contains("ON (.md + .json)", showText);
        Assert.Contains("Settings JSON (", showText);
        Assert.Contains("\"jsonFileOut\": true", showText);
        Assert.Contains("\"theme\": \"kubectl\"", showText);

        Assert.Equal(0, RunCli(["-w", _tempRoot, "config", "--reset"]).ExitCode);

        var reloaded = new CliSettingsService().Load(new WorkspacePathService(_ => null).Resolve(_tempRoot));
        Assert.False(reloaded.JsonFileOut);
        Assert.Equal(CliThemeStyle.Agy, reloaded.Theme);
        Assert.Null(reloaded.CustomInputDirectory);
    }

    [Fact]
    public void Execute_StatusSubcommand_RendersDiagnosticTableAndProviderMatrix()
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        Directory.CreateDirectory(dirs.OutputDirectory);
        File.WriteAllText(Path.Combine(dirs.InputDirectory, "note-a.txt"), "Title: Note A");
        File.WriteAllText(Path.Combine(dirs.InputDirectory, "note-b.md"), "Title: Note B");

        var (exitCode, text, stderr) = RunCli(["-w", _tempRoot, "status"]);

        Assert.Equal(0, exitCode);
        foreach (var token in new[]
        {
            "Smart Backlog Assistant — Workspace & AI Status", "(2 queued)",
            "AI Provider Matrix:", "Google Gemini REST", "GitHub Copilot SDK", "Windows Root", "WSL2 Root"
        })
        {
            Assert.Contains(token, text);
        }
        Assert.Empty(stderr);
    }

    [Fact]
    public void Execute_ProcessAllAndSingleFile_SupportsCustomConfiguredDirsDryRunAndJsonToggle()
    {
        var customIn = Path.Combine(_tempRoot, "configured-in");
        var customOut = Path.Combine(_tempRoot, "configured-out");
        Directory.CreateDirectory(customIn);
        File.WriteAllText(Path.Combine(customIn, "alpha.txt"), """
            Discovery Note - Alpha Feature
            Context: Automate customer onboarding checks.
            Requirement: As an operator, I want automated onboarding checks so that setup time drops.
            Precondition: Onboarding starts.
            Action: Check runs.
            Expected Outcome: Validation report is emitted.
            """);
        File.WriteAllText(Path.Combine(customIn, "beta.txt"), """
            Discovery Note - Beta Telemetry
            Context: Emit OpenTelemetry spans.
            Requirement: As an SRE, I want trace spans so that latency bottlenecks are visible.
            Precondition: Request enters API.
            Action: Span completes.
            Expected Outcome: Trace appears in collector.
            """);

        Assert.Equal(0, RunCli(["-w", _tempRoot, "config", "--in", customIn, "--out", customOut]).ExitCode);

        var (dryExit, dryText, dryErr) = RunCli(["-w", _tempRoot, "process", "all", "--dry-run", "--offline", "-p", _promptFile]);
        Assert.Equal(0, dryExit);
        Assert.Empty(Directory.GetFiles(customOut));
        Assert.Contains("✓ Resolved 2 queued input files", dryText);
        Assert.Contains("Alpha Feature", dryText);
        Assert.Contains("Beta Telemetry", dryText);
        Assert.Contains("✓ Processed 2 file(s)", dryText);
        Assert.Empty(dryErr);

        var (singleExit, _, singleErr) = RunCli(["-w", _tempRoot, "process", "beta.txt", "--json", "--offline", "-p", _promptFile]);
        Assert.Equal(0, singleExit);
        var singleMdFiles = Directory.GetFiles(customOut, "*.md");
        var singleJsonFiles = Directory.GetFiles(customOut, "*.json");
        Assert.Single(singleMdFiles);
        Assert.Single(singleJsonFiles);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-beta-telemetry-goal\.md$", Path.GetFileName(singleMdFiles[0]));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-beta-telemetry-goal\.json$", Path.GetFileName(singleJsonFiles[0]));
        Assert.Empty(Directory.GetFiles(customOut, "*-alpha-feature*"));
        Assert.Empty(singleErr);
    }

    [Fact]
    public void Execute_DraftSubcommandWithPreviewAndBothTypes_PrintsPreviewWithoutBlockingStdinOrWritingFiles()
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempRoot);
        var (exitCode, text, stderr) = RunCli(["-w", _tempRoot, "draft", "Distributed Cache Invalidation", "--type", "both", "--preview", "--offline", "-p", _promptFile]);

        Assert.Equal(0, exitCode);
        Assert.Empty(Directory.GetFiles(dirs.OutputDirectory));
        Assert.Contains("complete (Type01) + schedule (Type02)", text);
        Assert.DoesNotContain("# [Jira -", text);
        Assert.Contains("[Preview / Dry Run]", text);
        Assert.Empty(stderr);
    }

    [Theory]
    [InlineData("--minimalistic")]
    [InlineData("--detailed")]
    public void Execute_DraftOfflineWithStructuredDetails_UsesUserActionsAtEveryVerbosity(string verbosityFlag)
    {
        var details = string.Join(' ', Enumerable.Range(1, 30).Select(i => $"detail{i}")) +
                      "\n- Enforce PKCE S256\n- Rotate refresh tokens";
        var (exitCode, text, stderr) = RunCli(["-w", _tempRoot, "draft", "Harden login flow", "-t", "01", "-d", details, "--preview", "--offline", verbosityFlag, "-p", _promptFile]);

        Assert.Equal(0, exitCode);
        Assert.Contains("Enforce PKCE S256", text);
        Assert.DoesNotContain("Isolate root cause", text);
        Assert.Empty(stderr);
    }

    [Fact]
    public void Execute_WithMissingInputOrMissingDraftGoal_EmitsActionableErrorAndHint()
    {
        using var outMissingFile = new StringWriter();
        using var errMissingFile = new StringWriter();
        var missingFileExit = Program.Execute(
            ["-w", _tempRoot, "process", "does-not-exist.txt"],
            new StringReader(string.Empty),
            outMissingFile,
            errMissingFile);

        Assert.Equal(1, missingFileExit);
        Assert.Contains("error:", errMissingFile.ToString());
        Assert.Contains("hint :", errMissingFile.ToString());
        Assert.Contains("backlog status", errMissingFile.ToString());

        using var outMissingGoal = new StringWriter();
        using var errMissingGoal = new StringWriter();
        var missingGoalExit = Program.Execute(
            ["-w", _tempRoot, "draft"],
            new StringReader(string.Empty),
            outMissingGoal,
            errMissingGoal);

        Assert.Equal(CliExitCodes.ValidationFailure, missingGoalExit);
        Assert.Contains("error: Missing goal or title for 'draft'", errMissingGoal.ToString());
    }

    [Fact]
    public void Execute_DraftType02WithDetailsAndInlineModifiers_PopulatesStructuredDescriptionAndWritesItem()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var dirs = workspaceService.Resolve(_tempRoot);
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = Program.Execute(
            [
                "-w", _tempRoot,
                "draft",
                "Check Geocaching 2026 hiding movie theme",
                "-t", "02",
                "-d", "Verify official HQ rules, launch dates, and promotional requirements",
                "--offline",
                "-p", _promptFile
            ],
            new StringReader(string.Empty),
            output,
            error);

        Assert.Equal(0, exitCode);
        Assert.Empty(error.ToString());

        var mdFiles = Directory.GetFiles(dirs.OutputDirectory, "*.md");
        Assert.Single(mdFiles);
        var expectedFile = mdFiles[0];
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-check-geocaching-2026-hiding-movie-goal\.md$", Path.GetFileName(expectedFile));
        var markdown = File.ReadAllText(expectedFile);
        Assert.Contains("# [Jira - schedule (Type02)] Check Geocaching 2026 hiding movie theme", markdown);
        Assert.Contains("Verify official HQ rules, launch dates, and promotional requirements", markdown);
        Assert.DoesNotContain("Not specified in discovery notes", markdown);

        using var inlineOutput = new StringWriter();
        using var inlineError = new StringWriter();
        var (inlineExit, inlineText, inlineErr) = RunCli([
            "-w", _tempRoot, "draft", "Verify Geocaching 2026 Promo | Confirm souvenir criteria --search",
            "-t", "02", "--preview", "--offline", "-p", _promptFile
        ]);

        Assert.Equal(0, inlineExit);
        Assert.Empty(inlineErr);
        Assert.Contains("Confirm souvenir criteria", inlineText);
        Assert.Contains("[Preview / Dry Run]", inlineText);
    }

    [Fact]
    public void Execute_BareDraftType02WithoutDetails_SynthesizesUserStoryDescriptionAndThreeAlternatives()
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempRoot);
        var (exitCode, consoleText, errorText) = RunCli([
            "-w", _tempRoot, "draft", "check Geocaching 2026 hiding movie theme", "-t", "02", "--preview", "--offline"
        ]);

        Assert.Equal(0, exitCode);
        Assert.Empty(errorText);
        Assert.Empty(Directory.GetFiles(dirs.OutputDirectory));
        Assert.Contains("Smart Backlog Assistant — Markdown Outcome", consoleText);
        Assert.Contains("Objective:", consoleText);
        Assert.DoesNotContain("**Objective:**", consoleText);
        Assert.DoesNotContain("# [Jira -", consoleText);
        Assert.DoesNotContain("User Story", consoleText);
        Assert.DoesNotContain("Acceptance", consoleText);
        Assert.DoesNotContain("│ Alternatives", consoleText);
        Assert.Contains("--alternatives", consoleText);
        Assert.DoesNotContain("Not specified in discovery notes", consoleText);

        var (altExit, altOutput, _) = RunCli([
            "-w", _tempRoot, "draft", "check Geocaching 2026 hiding movie theme", "-t", "02", "--alternatives", "--preview", "--offline"
        ]);
        Assert.Equal(0, altExit);
        Assert.Contains("Alternatives", altOutput);
        Assert.Contains("[Action & Delivery]", altOutput);

        var tableLines = consoleText
            .Replace("\r\n", "\n")
            .Split('\n')
            .SkipWhile(line => !line.StartsWith('┌'))
            .TakeWhile(line => !line.Contains("[Preview / Dry Run]", StringComparison.Ordinal))
            .Where(line => line.StartsWith('┌') || line.StartsWith('├') || line.StartsWith('│') || line.StartsWith('└'))
            .ToArray();

        Assert.True(tableLines.Length >= 8);
        Assert.StartsWith("┌", tableLines[0]);
        Assert.EndsWith("┐", tableLines[0]);
        Assert.StartsWith("└", tableLines[^1]);
        Assert.EndsWith("┘", tableLines[^1]);
        var expectedWidth = tableLines[0].Length;
        Assert.All(tableLines, line => Assert.Equal(expectedWidth, line.Length));
        Assert.All(tableLines[1..^1], line => Assert.True(
            (line.StartsWith("│ ", StringComparison.Ordinal) && line.EndsWith(" │", StringComparison.Ordinal)) ||
            (line.StartsWith("├", StringComparison.Ordinal) && line.EndsWith("┤", StringComparison.Ordinal))));
    }

    [Fact]
    public void Execute_PreviewSubcommand_ReadsSavedMarkdownAndCopiesRawAndMarkdownFormats()
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempRoot);
        Directory.CreateDirectory(dirs.OutputDirectory);
        File.WriteAllText(Path.Combine(dirs.OutputDirectory, "type02-verify-theme.md"), """
            # [Jira - schedule (Type02)] Verify Theme Rules

            ## Description
            **Objective:** Confirm official rules and dates.
            **Suggested Actions:**
            * Check announcement blog
            * Verify timeline dates
            """);

        var clipboard = new TestClipboardService();
        var (rawExit, outRaw, errRaw) = RunCli(["-w", _tempRoot, "preview", "type02-verify-theme", "--copy", "raw"], clipboard: clipboard);
        Assert.Equal(0, rawExit);
        Assert.Empty(errRaw);
        Assert.Contains("Reading Markdown:", outRaw);
        Assert.Contains("Smart Backlog Assistant — Markdown Outcome", outRaw);
        Assert.Contains("✓ Copied Raw Text outcome to clipboard", outRaw);
        Assert.Single(clipboard.CopiedTexts);
        Assert.Contains("┌", clipboard.CopiedTexts[0]);
        Assert.Contains("\n", clipboard.CopiedTexts[0]);
        Assert.Contains("1. Check announcement blog", clipboard.CopiedTexts[0]);

        var (mdExit, _, errMd) = RunCli(["-w", _tempRoot, "preview", "--copy", "md"], clipboard: clipboard);
        Assert.Equal(0, mdExit);
        Assert.Empty(errMd);
        Assert.Equal(2, clipboard.CopiedTexts.Count);
        Assert.StartsWith("# [Jira - schedule (Type02)] Verify Theme Rules", clipboard.CopiedTexts[1]);
        Assert.Contains("* Verify timeline dates", clipboard.CopiedTexts[1]);
        Assert.DoesNotContain("┌", clipboard.CopiedTexts[1]);
    }

    [Fact]
    public void Execute_PreviewCopyCleanAndTitle_CopiesCleanTextAndFieldsWithoutBorders()
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempRoot);
        Directory.CreateDirectory(dirs.OutputDirectory);
        File.WriteAllText(Path.Combine(dirs.OutputDirectory, "type02-verify-theme.md"), """
            # [Jira - schedule (Type02)] Verify Theme Rules

            ## Description
            **Objective:** Confirm official rules and dates.
            * Check announcement blog
            """);

        var clipboard = new TestClipboardService();
        var (cleanExit, outClean, errClean) = RunCli(["-w", _tempRoot, "preview", "type02-verify-theme", "--copy", "clean"], clipboard: clipboard);
        Assert.Equal(0, cleanExit);
        Assert.Empty(errClean);
        Assert.Contains("✓ Copied Clean Plain Text outcome to clipboard", outClean);

        var (titleExit, outTitle, errTitle) = RunCli(["-w", _tempRoot, "preview", "type02-verify-theme", "--copy", "title"], clipboard: clipboard);
        Assert.Equal(0, titleExit);
        Assert.Empty(errTitle);
        Assert.Contains("✓ Copied Title to clipboard", outTitle);

        Assert.Equal(2, clipboard.CopiedTexts.Count);
        Assert.DoesNotContain("┌", clipboard.CopiedTexts[0]);
        Assert.DoesNotContain("**", clipboard.CopiedTexts[0]);
        Assert.Contains("Objective: Confirm official rules and dates.", clipboard.CopiedTexts[0]);
        Assert.Equal("Verify Theme Rules", clipboard.CopiedTexts[1]);
    }

    [Fact]
    public void Execute_PreviewSelect_RoutesPromptsToStderrAndEmitsCleanValueToStdout()
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempRoot);
        Directory.CreateDirectory(dirs.OutputDirectory);
        File.WriteAllText(Path.Combine(dirs.OutputDirectory, "alpha-story.md"), "# [Jira - complete (Type01)] Alpha Story\n\n## User Story\nAs a user, I want alpha.");
        File.WriteAllText(Path.Combine(dirs.OutputDirectory, "beta-schedule.md"), "# [Jira - schedule (Type02)] Verify Beta Theme\n\n## Description\n**Objective:** Confirm beta scope.");

        var clipboard = new TestClipboardService();
        var (exitCode, stdout, stderr) = RunCli(["-w", _tempRoot, "preview", "--select"], stdin: "beta\ntitle\n", clipboard: clipboard);

        Assert.Equal(0, exitCode);
        Assert.Equal("Verify Beta Theme", stdout.Trim());
        Assert.Equal("Verify Beta Theme", Assert.Single(clipboard.CopiedTexts));
        Assert.Contains("Select a saved Markdown file:", stderr);
        Assert.Contains("Select output format or Jira field to copy:", stderr);
        Assert.Contains("✓ Copied Title to clipboard", stderr);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Execute_PreviewSelectInNonInteractiveOrEmptyStream_ExitsGracefullyWithActionableHint(bool nonInteractiveFlag)
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempRoot);
        Directory.CreateDirectory(dirs.OutputDirectory);
        File.WriteAllText(Path.Combine(dirs.OutputDirectory, "type02-sample.md"), "# [Jira - schedule (Type02)] Sample");

        var args = nonInteractiveFlag
            ? new[] { "-w", _tempRoot, "preview", "--select", "--non-interactive" }
            : new[] { "-w", _tempRoot, "preview", "--select" };

        var (exitCode, stdout, stderr) = RunCli(args);

        Assert.Equal(1, exitCode);
        Assert.Empty(stdout);
        Assert.Contains("error:", stderr);
        Assert.Contains("hint :", stderr);
        Assert.Contains("--copy", stderr);
    }

    [Fact]
    public void Execute_ConfigWithUnsupportedModel_FailsWithReasonOfficialDocsAndRecommendations()
    {
        var (exitCode, _, errText) = RunCli(["-w", _tempRoot, "config", "--provider", "gemini", "--model", "text-embedding-004"]);

        Assert.Equal(CliExitCodes.ValidationFailure, exitCode);
        Assert.Contains("error:", errText);
        Assert.Contains("unsupported modality", errText);
        Assert.Contains(ModelCatalogService.GeminiModelsDocsUrl, errText);
        Assert.Contains("gemini-2.5-flash", errText);
        Assert.Contains("hint :", errText);
    }

    [Fact]
    public void Execute_LogLevelCliFlagEnvVarAndConfig_ControlsStderrVerbosityAndMasksSecrets()
    {
        const string secretKey = "AIzaSyCliSubcmdSecret9012";

        var (debugExit, debugStdout, debugStderr) = RunCli(
            ["-w", _tempRoot, "draft", "Enable Structured Logging", "-t", "01", "--preview", "--offline", "--api-key", secretKey, "--log-level", "debug", "-p", _promptFile],
            envReader: _ => null);

        Assert.Equal(0, debugExit);
        Assert.Contains("Smart Backlog Assistant — Markdown Outcome", debugStdout);
        Assert.DoesNotContain(" DBG]", debugStdout);
        Assert.DoesNotContain(" INF]", debugStdout);
        Assert.DoesNotContain(secretKey, debugStdout);
        Assert.Contains(" DBG]", debugStderr);
        Assert.Contains(" INF]", debugStderr);
        Assert.DoesNotContain(" TRC]", debugStderr);
        Assert.Contains("****9012", debugStderr);
        Assert.DoesNotContain(secretKey, debugStderr);

        var (warnExit, _, warnStderr) = RunCli(
            ["-w", _tempRoot, "draft", "Enable Structured Logging", "-t", "01", "--preview", "--offline", "--log-level", "warning", "-p", _promptFile],
            envReader: _ => null);
        Assert.Equal(0, warnExit);
        Assert.Empty(warnStderr);

        var env = new Dictionary<string, string?>
        {
            [CliLogLevelResolver.LogLevelEnvVar] = "trace",
            [CliLogLevelResolver.LogFormatEnvVar] = "json",
            [GeminiSecretProvider.PrimaryEnvVar] = secretKey
        };
        var (envExit, _, envStderr) = RunCli(
            ["-w", _tempRoot, "draft", "Enable Structured Logging", "-t", "01", "--preview", "--offline", "-p", _promptFile],
            envReader: key => env.TryGetValue(key, out var val) ? val : null);

        Assert.Equal(0, envExit);
        var ndjsonLines = envStderr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(ndjsonLines);
        Assert.Contains(ndjsonLines, l => l.Contains("\"level\":\"Trace\""));
        Assert.All(ndjsonLines, line =>
        {
            Assert.DoesNotContain(secretKey, line);
            using var doc = System.Text.Json.JsonDocument.Parse(line);
            Assert.True(doc.RootElement.TryGetProperty("timestamp", out _));
            Assert.True(doc.RootElement.TryGetProperty("level", out _));
            Assert.True(doc.RootElement.TryGetProperty("category", out _));
            Assert.True(doc.RootElement.TryGetProperty("message", out _));
        });
    }

    [Fact]
    public void Execute_PreviewSelectWithDebugAndTraceJsonLogging_KeepsStdoutStrictlyCleanForPipelines()
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempRoot);
        Directory.CreateDirectory(dirs.OutputDirectory);
        File.WriteAllText(
            Path.Combine(dirs.OutputDirectory, "type02-logging-pipeline.md"),
            "# [Jira - schedule (Type02)] Clean Pipeline Title\n\n## Description\n**Objective:** Verify clean stdout piping.");

        var clipboard = new TestClipboardService();
        var (exitCode, stdoutText, stderrText) = RunCli(
            ["-w", _tempRoot, "preview", "--select", "--log-level", "trace", "--log-format", "json"],
            stdin: "title\n",
            clipboard: clipboard,
            envReader: _ => null);

        Assert.Equal(0, exitCode);
        Assert.Equal("Clean Pipeline Title", stdoutText.Trim());
        Assert.Equal("Clean Pipeline Title", Assert.Single(clipboard.CopiedTexts));
        Assert.Contains("\"level\":\"Debug\"", stderrText);
        Assert.Contains("Previewing saved Markdown", stderrText);
        Assert.Contains("Select output format or Jira field to copy:", stderrText);
    }

    [Fact]
    public void Execute_ConfigAndStatus_PersistDisplayAndResetLogLevelAndFormat()
    {
        var (cfgExit, cfgOut, _) = RunCli(["-w", _tempRoot, "config", "--log-level", "information", "--log-format", "json"], envReader: _ => null);
        Assert.Equal(0, cfgExit);

        var workspaceService = new WorkspacePathService(_ => null);
        var settingsService = new CliSettingsService();
        var persisted = settingsService.Load(workspaceService.Resolve(_tempRoot));
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Information, persisted.LogLevel);
        Assert.Equal(LogOutputFormat.Json, persisted.LogFormat);
        Assert.Contains("Information", cfgOut);
        Assert.Contains("json (stderr)", cfgOut);

        var (statusExit, statusText, _) = RunCli(["-w", _tempRoot, "status"], envReader: _ => null);
        Assert.Equal(0, statusExit);
        Assert.Contains("Information (settings.json)", statusText);
        Assert.Contains("json -> stderr (settings.json)", statusText);

        Assert.Equal(0, RunCli(["-w", _tempRoot, "config", "--log-level", "default", "--log-format", "default"], envReader: _ => null).ExitCode);

        var afterReset = settingsService.Load(workspaceService.Resolve(_tempRoot));
        Assert.Null(afterReset.LogLevel);
        Assert.Null(afterReset.LogFormat);
    }

    [Fact]
    public void Execute_WithInvalidLogLevelOrQuietSuppression_BehavesDeterministically()
    {
        var (invalidExit, _, invalidErr) = RunCli(["-w", _tempRoot, "status", "--log-level", "super-noisy"], envReader: _ => null);
        Assert.Equal(CliExitCodes.ValidationFailure, invalidExit);
        Assert.Contains("error: Invalid log level 'super-noisy'", invalidErr);
        Assert.Contains("hint :", invalidErr);
        Assert.Contains("SBA_LOG_LEVEL", invalidErr);

        var (quietExit, _, quietErr) = RunCli(["-w", _tempRoot, "draft", "--quiet"], envReader: _ => null);
        Assert.Equal(CliExitCodes.ValidationFailure, quietExit);
        Assert.Contains("error: Missing goal or title for 'draft'", quietErr);
        Assert.DoesNotContain(" ERR]", quietErr);
    }

    [Fact]
    public void Execute_ConfigAndStatus_WithOpenAiGateway_PersistsGatewaySettingsAndRendersProviderMatrix()
    {
        var env = new Dictionary<string, string?> { [OpenAiGatewayClient.ApiKeyEnvVar] = "sk-live-status-4242" };
        string? ReadEnv(string key) => env.TryGetValue(key, out var val) ? val : null;

        var (cfgExit, _, cfgErr) = RunCli(
            ["-w", _tempRoot, "config", "--provider", "openai", "--gateway-url", "https://gateway.internal/v1/", "--wire-api", "responses", "-m", "gpt-4.1-mini"],
            envReader: ReadEnv);
        Assert.Equal(0, cfgExit);
        Assert.Empty(cfgErr);

        var persisted = new CliSettingsService().Load(new WorkspacePathService(_ => null).Resolve(_tempRoot));
        Assert.Equal(AiProviderType.OpenAiGateway, persisted.PreferredProvider);
        Assert.Equal("https://gateway.internal/v1", persisted.OpenAiBaseUrl);
        Assert.Equal("responses", persisted.OpenAiWireApi);
        Assert.Equal("gpt-4.1-mini", persisted.ModelName);

        var (statusExit, statusText, _) = RunCli(["-w", _tempRoot, "status"], envReader: ReadEnv);
        Assert.Equal(0, statusExit);
        Assert.Contains("OpenAI Gateway", statusText);
        Assert.Contains("https://gateway.internal/v1 (responses)", statusText);
        Assert.Contains("****4242", statusText);
        Assert.DoesNotContain("sk-live-status-4242", statusText);
    }

    [Fact]
    public void Execute_ModelsDraftAndProcess_WithOpenAiGateway_ExecutesLiveHttpAndOfflineFallback()
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        Directory.CreateDirectory(dirs.OutputDirectory);
        File.WriteAllText(Path.Combine(dirs.InputDirectory, "notes.txt"), "User story notes for OpenAI Gateway offline fallback.");

        var calls = 0;
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            calls++;
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal))
            {
                return JsonResponse("""{"object":"list","data":[{"id":"gpt-4o","owned_by":"openai"},{"id":"gpt-4.1-mini","owned_by":"openai"}]}""");
            }

            if (request.RequestUri!.AbsolutePath.EndsWith("/responses", StringComparison.Ordinal))
            {
                return JsonResponse("""
                    {
                      "output_text": "{\"title\":\"Gateway Schedule Check\",\"description\":\"**Objective:** Validate responses gateway integration.\\n* Verify auth header\\n* Confirm JSON parsing\"}"
                    }
                    """);
            }

            return JsonResponse("""
                {
                  "choices": [
                    {
                      "message": {
                        "content": "{\"title\":\"Ship OAuth Gateway\",\"description\":\"**Objective:** Deliver OpenAI Gateway support.\\n* Send bearer auth\\n* Parse structured JSON\",\"userStory\":\"As a senior FDE, I want OpenAI Gateway integration so teams can use enterprise endpoints.\",\"scenarios\":[{\"given\":\"OPENAI_API_KEY is set\",\"when\":\"draft executes\",\"then\":\"Type01 backlog item is generated\"}]}"
                      }
                    }
                  ]
                }
                """);
        });

        var stubClient = new OpenAiGatewayClient(new HttpClient(handler));
        const string secretKey = "sk-live-subcmd-9988";
        var env = new Dictionary<string, string?> { [OpenAiGatewayClient.ApiKeyEnvVar] = secretKey };
        string? ReadEnv(string key) => env.TryGetValue(key, out var val) ? val : null;

        var (modelsExit, modelsOut, _) = RunCli(["-w", _tempRoot, "models", "--provider", "openai", "--gateway-url", "https://gateway.internal/v1"], envReader: ReadEnv, openAi: stubClient);
        Assert.Equal(0, modelsExit);
        Assert.Contains("gpt-4o", modelsOut);
        Assert.Contains("gpt-4.1-mini", modelsOut);

        var (draft1Exit, draft1Out, draft1Err) = RunCli(["-w", _tempRoot, "-p", _promptFile, "draft", "Ship OAuth Gateway", "--provider", "openai", "-t", "01", "--json", "--log-level", "debug"], envReader: ReadEnv, openAi: stubClient);
        Assert.Equal(0, draft1Exit);
        Assert.Contains("Ship OAuth Gateway", draft1Out);
        var gatewayJsonFiles = Directory.GetFiles(dirs.OutputDirectory, "*.json");
        Assert.Single(gatewayJsonFiles);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-.*-goal\.json$", Path.GetFileName(gatewayJsonFiles[0]));
        Assert.Contains("OpenAI", draft1Err);
        Assert.DoesNotContain(secretKey, draft1Err);
        Assert.DoesNotContain(secretKey, draft1Out);

        var (draft2Exit, draft2Out, _) = RunCli(["-w", _tempRoot, "-p", _promptFile, "draft", "Gateway Schedule Check", "--provider", "openai", "--gateway-url", "https://gateway.internal/v1", "--wire-api", "responses", "-t", "02", "--preview"], envReader: ReadEnv, openAi: stubClient);
        Assert.Equal(0, draft2Exit);
        Assert.Contains("Gateway Schedule Check", draft2Out);

        var callsBeforeOffline = calls;
        var (procExit, procOut, _) = RunCli(["-w", _tempRoot, "-p", _promptFile, "process", "notes.txt", "--provider", "openai", "--offline", "--preview"], envReader: _ => null, openAi: stubClient);
        Assert.Equal(0, procExit);
        Assert.Equal(callsBeforeOffline, calls);
        Assert.Contains("User story notes for OpenAI Gateway offline fallback", procOut);
    }

    private static HttpResponseMessage JsonResponse(string json) => TestHttp.Json(json);

    private (int ExitCode, string StdOut, string StdErr) RunCli(
        string[] args,
        string stdin = "",
        IClipboardService? clipboard = null,
        Func<string, string?>? envReader = null,
        OpenAiGatewayClient? openAi = null,
        GeminiApiClient? gemini = null,
        ICopilotSdkGateway? copilot = null,
        Action<string, string?, EnvironmentVariableTarget>? envWriter = null,
        Func<string, EnvironmentVariableTarget, string?>? scopedReader = null,
        HttpClient? verifyHttp = null,
        DotNetUserSecretsReader? userSecretsReader = null,
        CancellationToken cancellationToken = default,
        TimeSpan? providerTimeoutOverride = null,
        int? circuitBreakerThresholdOverride = null)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = Program.Execute(
            args,
            new StringReader(stdin),
            stdout,
            stderr,
            clipboardService: clipboard,
            environmentReader: envReader,
            openAiGatewayClient: openAi,
            geminiApiClient: gemini,
            copilotGateway: copilot,
            environmentWriter: envWriter,
            scopedEnvironmentReader: scopedReader,
            verificationHttpClient: verifyHttp,
            userSecretsReader: userSecretsReader,
            cancellationToken: cancellationToken,
            providerTimeoutOverride: providerTimeoutOverride,
            circuitBreakerThresholdOverride: circuitBreakerThresholdOverride);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void Execute_KeysHelp_DisplaysUsageAllProvidersScopesAndSecurityNotice()
    {
        var (exitCode, stdout, _) = RunCli(["keys", "--help"]);

        Assert.Equal(0, exitCode);
        foreach (var token in new[] { "backlog keys", "gemini", "openai", "azure", "claude", "copilot-sdk", "--scope", "--verify", "settings.json" })
        {
            Assert.Contains(token, stdout);
        }
    }

    [Fact]
    public void Execute_KeysLifecycle_ValidatesRejectsMismatchesVerifiesRedactsAndReflectsImmediatelyInStatusModelsAndDraft()
    {
        var workspaceService = new WorkspacePathService();
        var dirs = workspaceService.Resolve(_tempRoot);
        Directory.CreateDirectory(dirs.WorkspaceRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        Directory.CreateDirectory(dirs.OutputDirectory);
        var processEnv = new Dictionary<string, string?>(StringComparer.Ordinal);
        var userEnv = new Dictionary<string, string?>(StringComparer.Ordinal);

        string? ReadScoped(string name, EnvironmentVariableTarget target)
        {
            var dict = target == EnvironmentVariableTarget.User ? userEnv : processEnv;
            return dict.TryGetValue(name, out var val) ? val : null;
        }

        void WriteScoped(string name, string? value, EnvironmentVariableTarget target)
        {
            var dict = target == EnvironmentVariableTarget.User ? userEnv : processEnv;
            if (value is null)
            {
                dict.Remove(name);
            }
            else
            {
                dict[name] = value;
            }
        }

        const string openAiSecret = "sk-proj-CliKeysOpenAiSecret8877";
        const string rejectedClaudeSecret = "sk-ant-CliKeysRejectedClaude9900";
        const string geminiSecret = "AIzaSyCliKeysInteractiveGemini4433";

        var openAiHandler = new StubHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
            {
                return JsonResponse("""
                    {
                      "data": [
                        { "id": "gpt-4.1-mini", "owned_by": "openai" },
                        { "id": "gpt-4o", "owned_by": "openai" }
                      ]
                    }
                    """);
            }

            return JsonResponse("""
                {
                  "id": "resp_keys_test",
                  "choices": [
                    {
                      "message": {
                        "content": "{\"title\":\"Verify API Keys Live\",\"description\":\"* Immediate provider readiness after keys set.\",\"userStory\":\"As a user I manage API keys\",\"scenarios\":[{\"given\":\"Given a valid key\",\"when\":\"When set via keys CLI\",\"then\":\"Then live generation works immediately\"}]}"
                      }
                    }
                  ]
                }
                """);
        });
        using var openAiHttp = new HttpClient(openAiHandler);
        var openAiClient = new OpenAiGatewayClient(openAiHttp);

        var verificationHandler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized)
        {
            Content = new StringContent(
                $$"""{ "error": { "message": "invalid x-api-key {{rejectedClaudeSecret}}" } }""",
                System.Text.Encoding.UTF8,
                "application/json")
        });
        using var verifyHttp = new HttpClient(verificationHandler);

        // 1. Cross-provider mismatch rejected before saving
        var (mismatchExit, mismatchOut, mismatchErr) = RunCli(
            ["-w", _tempRoot, "keys", "set", "openai", "--api-key", geminiSecret],
            openAi: openAiClient,
            envWriter: WriteScoped,
            scopedReader: ReadScoped,
            verifyHttp: verifyHttp);
        Assert.NotEqual(0, mismatchExit);
        var mismatchCombined = mismatchOut + mismatchErr;
        Assert.Contains("Mismatched provider key", mismatchCombined);
        Assert.Contains("gemini", mismatchCombined);
        Assert.DoesNotContain(geminiSecret, mismatchCombined);
        Assert.False(processEnv.ContainsKey(OpenAiGatewayClient.ApiKeyEnvVar));

        // 2. Placeholder key rejected before saving
        var (placeholderExit, _, _) = RunCli(
            ["-w", _tempRoot, "keys", "set", "claude", "--api-key", "YOUR_API_KEY"],
            envWriter: WriteScoped,
            scopedReader: ReadScoped);
        Assert.NotEqual(0, placeholderExit);
        Assert.False(processEnv.ContainsKey("ANTHROPIC_API_KEY"));

        // 3. Live verify 401 failure echoes redacted error only (never exposes raw secret)
        var (failVerifyExit, failVerifyOut, failVerifyErr) = RunCli(
            ["-w", _tempRoot, "keys", "set", "claude", "--api-key", rejectedClaudeSecret, "--verify", "--log-level", "info"],
            envWriter: WriteScoped,
            scopedReader: ReadScoped,
            verifyHttp: verifyHttp);
        Assert.NotEqual(0, failVerifyExit);
        Assert.DoesNotContain(rejectedClaudeSecret, failVerifyOut);
        Assert.DoesNotContain(rejectedClaudeSecret, failVerifyErr);
        Assert.Contains("****9900", failVerifyOut + failVerifyErr);
        Assert.False(processEnv.ContainsKey("ANTHROPIC_API_KEY"));

        // 4. Live verify + --scope user for OpenAI sets both Process + User env
        var (setOpenAiExit, setOpenAiOut, setOpenAiErr) = RunCli(
            ["-w", _tempRoot, "keys", "set", "openai", "--api-key", openAiSecret, "--scope", "user", "--verify", "--log-level", "info"],
            openAi: openAiClient,
            envWriter: WriteScoped,
            scopedReader: ReadScoped);
        Assert.Equal(0, setOpenAiExit);
        Assert.Contains("****8877", setOpenAiOut);
        Assert.DoesNotContain(openAiSecret, setOpenAiOut);
        Assert.DoesNotContain(openAiSecret, setOpenAiErr);
        Assert.Equal(openAiSecret, processEnv[OpenAiGatewayClient.ApiKeyEnvVar]);
        Assert.Equal(openAiSecret, userEnv[OpenAiGatewayClient.ApiKeyEnvVar]);

        // 5. Immediate status --json, models, and draft reflect configured OpenAI key
        var (statusExit, statusJson, _) = RunCli(
            ["-w", _tempRoot, "keys", "status", "--json"],
            openAi: openAiClient,
            envWriter: WriteScoped,
            scopedReader: ReadScoped);
        Assert.Equal(0, statusExit);
        Assert.Contains("****8877", statusJson);
        Assert.DoesNotContain(openAiSecret, statusJson);
        using (var doc = System.Text.Json.JsonDocument.Parse(statusJson))
        {
            var openAiItem = doc.RootElement.EnumerateArray().First(e => e.GetProperty("provider").GetString() == "openai");
            Assert.True(openAiItem.GetProperty("isConfigured").GetBoolean());
        }

        var (modelsExit, modelsOut, _) = RunCli(
            ["-w", _tempRoot, "models", "--provider", "openai"],
            openAi: openAiClient,
            envWriter: WriteScoped,
            scopedReader: ReadScoped);
        Assert.Equal(0, modelsExit);
        Assert.Contains("gpt-4.1-mini", modelsOut);

        var (draftExit, draftOut, _) = RunCli(
            ["-w", _tempRoot, "-p", _promptFile, "draft", "Test Key Lifecycle", "--provider", "openai", "--preview"],
            openAi: openAiClient,
            envWriter: WriteScoped,
            scopedReader: ReadScoped);
        Assert.Equal(0, draftExit);
        Assert.Contains("Verify API Keys Live", draftOut);
        Assert.DoesNotContain(openAiSecret, draftOut);

        // 6. Clear --scope all removes from both Process + User env
        var (clearExit, clearOut, _) = RunCli(
            ["-w", _tempRoot, "keys", "clear", "openai", "--scope", "all"],
            openAi: openAiClient,
            envWriter: WriteScoped,
            scopedReader: ReadScoped);
        Assert.Equal(0, clearExit);
        Assert.Contains("****8877", clearOut);
        Assert.False(processEnv.ContainsKey(OpenAiGatewayClient.ApiKeyEnvVar));
        Assert.False(userEnv.ContainsKey(OpenAiGatewayClient.ApiKeyEnvVar));

        // Verify settings.json never persisted any API secret
        var settingsPath = Path.Combine(dirs.WorkspaceRoot, ".smart-backlog", "settings.json");
        if (File.Exists(settingsPath))
        {
            var rawSettings = File.ReadAllText(settingsPath);
            Assert.DoesNotContain(openAiSecret, rawSettings);
            Assert.DoesNotContain("apiKey", rawSettings, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Execute_LinuxUserMemoryKeysLifecycle_PersistsAcrossSubprocessesAndEnforcesSecurity()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var xdgRuntimeDir = Path.Combine(_tempRoot, "xdg-runtime");
        var fakeHome = Path.Combine(_tempRoot, "fake-home");
        Directory.CreateDirectory(xdgRuntimeDir);
        Directory.CreateDirectory(fakeHome);
        File.SetUnixFileMode(xdgRuntimeDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var appDll = typeof(Program).Assembly.Location;
        Assert.True(File.Exists(appDll), $"Expected built assembly at '{appDll}'.");

        const string geminiSecret = "AIzaSySubprocessLinuxMemTestKey567890";

        (int ExitCode, string StdOut, string StdErr) RunSubprocess(params string[] cliArgs)
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "dotnet",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(appDll);
            foreach (var arg in cliArgs)
            {
                psi.ArgumentList.Add(arg);
            }

            psi.Environment.Remove(GeminiSecretProvider.PrimaryEnvVar);
            psi.Environment.Remove(GeminiSecretProvider.GoogleEnvVar);
            psi.Environment.Remove(GeminiSecretProvider.FallbackEnvVar);
            psi.Environment.Remove(LinuxUserMemoryKeyStore.StoreModeEnvVar);
            psi.Environment["XDG_RUNTIME_DIR"] = xdgRuntimeDir;
            psi.Environment["HOME"] = fakeHome;
            psi.Environment["SBA_WORKSPACE_ROOT"] = _tempRoot;

            using var process = System.Diagnostics.Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start CLI subprocess.");
            var stdOutTask = process.StandardOutput.ReadToEndAsync();
            var stdErrTask = process.StandardError.ReadToEndAsync();
            Assert.True(process.WaitForExit(30_000), "CLI subprocess timed out.");
            return (process.ExitCode, stdOutTask.GetAwaiter().GetResult(), stdErrTask.GetAwaiter().GetResult());
        }

        // 1. Subprocess 1 writes --scope user -> stored in encrypted tmpfs under XDG_RUNTIME_DIR
        var setRun = RunSubprocess("-w", _tempRoot, "keys", "set", "gemini", "--api-key", geminiSecret, "--scope", "user");
        Assert.Equal(0, setRun.ExitCode);
        Assert.Contains("Active Session + Linux User Memory", setRun.StdOut);
        Assert.DoesNotContain(geminiSecret, setRun.StdOut);
        Assert.DoesNotContain(geminiSecret, setRun.StdErr);

        var expectedEncFile = Path.Combine(xdgRuntimeDir, "smart-backlog-assistant", LinuxUserMemoryKeyStore.EncryptedStoreFileName);
        Assert.True(File.Exists(expectedEncFile));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(expectedEncFile));
        Assert.DoesNotContain(geminiSecret, System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(expectedEncFile)));

        // 2. Clean Subprocess 2 (no env var) reads key from Linux User Memory across keys status
        var statusAfterSet = RunSubprocess("-w", _tempRoot, "keys", "status");
        Assert.Equal(0, statusAfterSet.ExitCode);
        Assert.Contains("****7890", statusAfterSet.StdOut);
        Assert.Contains("Linux User Memory", statusAfterSet.StdOut);
        Assert.DoesNotContain(geminiSecret, statusAfterSet.StdOut);

        // 3. Verify --scope session clear leaves Linux User Memory store intact, and Subprocess 3 --scope all deletes it cleanly
        var sessionClear = RunCli(["-w", _tempRoot, "keys", "clear", "gemini", "--scope", "session"]);
        Assert.Equal(0, sessionClear.ExitCode);
        Assert.True(File.Exists(expectedEncFile));

        var clearAll = RunSubprocess("-w", _tempRoot, "keys", "clear", "gemini", "--scope", "all");
        Assert.Equal(0, clearAll.ExitCode);
        Assert.False(File.Exists(expectedEncFile));

        // 4. Confirm key is no longer present in encrypted Linux store or settings.json
        var memStore = new LinuxUserMemoryKeyStore(envReader: key => key == "XDG_RUNTIME_DIR" ? xdgRuntimeDir : null);
        Assert.False(memStore.TryRead(GeminiSecretProvider.PrimaryEnvVar, out _));
        var settingsPath = Path.Combine(_tempRoot, "smart-backlog-assistant", ".smart-backlog", "settings.json");
        if (File.Exists(settingsPath))
        {
            Assert.DoesNotContain(geminiSecret, File.ReadAllText(settingsPath));
        }
    }

    [Fact]
    public void Execute_ProcessWithAnsiEscapesAndSecrets_StrictEgressBlocksBeforeApiCallAndAllowOrOfflineProceeds()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var dirs = workspaceService.Resolve(_tempRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        Directory.CreateDirectory(dirs.OutputDirectory);

        var privateKeyLine = "-----BEGIN RSA " + "PRIVATE KEY-----";
        var embeddedOpenAiSecret = "sk-proj-" + "InjectedNoteSecretKey1234567890";
        var notesFile = Path.Combine(dirs.InputDirectory, "hostile-notes.txt");
        File.WriteAllText(
            notesFile,
            "\u001B[31mTitle: Rotate gateway keys\u001B[0m\n" +
            $"Context: Found {privateKeyLine} and {embeddedOpenAiSecret} in transcript\n");

        var liveCalls = 0;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            liveCalls++;
            return JsonResponse("""
                {
                  "choices": [
                    {
                      "message": {
                        "content": "{\"title\":\"Rotate gateway keys\",\"description\":\"**Objective:** Rotate exposed credentials immediately.\\n* Revoke leaked key\\n* Audit discovery ingestion\",\"userStory\":\"As a security engineer, I want secret scanning before egress so leaked keys are caught.\",\"scenarios\":[{\"given\":\"input contains a secret\",\"when\":\"process runs\",\"then\":\"pre-egress guard catches it\"}]}"
                      }
                    }
                  ]
                }
                """);
        });
        var stubClient = new OpenAiGatewayClient(new HttpClient(handler));
        var env = new Dictionary<string, string?>
        {
            [OpenAiGatewayClient.ApiKeyEnvVar] = "sk-live-egress-test-9999"
        };
        string? ReadEnv(string key) => env.TryGetValue(key, out var val) ? val : null;

        // 1. --strict-egress with live provider halts BEFORE any HTTP call and prints actionable hint without leaking raw secret.
        var (strictExit, strictOut, errText) = RunCli(
            ["-w", _tempRoot, "-p", _promptFile, "process", "hostile-notes.txt", "--provider", "openai", "--strict-egress", "--non-interactive"],
            envReader: ReadEnv,
            openAi: stubClient);
        Assert.Equal(1, strictExit);
        Assert.Equal(0, liveCalls);
        Assert.Contains("error:", errText);
        Assert.Contains("--strict-egress", errText);
        Assert.Contains("hint :", errText);
        Assert.Contains("--offline", errText);
        Assert.Contains("--allow-sensitive", errText);
        Assert.DoesNotContain(embeddedOpenAiSecret, errText);
        Assert.DoesNotContain(embeddedOpenAiSecret, strictOut);

        // 2. --offline bypasses strict-egress blocking, makes zero HTTP calls, and strips ANSI escape codes cleanly.
        var (offlineExit, outText, _) = RunCli(
            ["-w", _tempRoot, "-p", _promptFile, "process", "hostile-notes.txt", "--provider", "openai", "--strict-egress", "--offline", "--non-interactive"],
            envReader: ReadEnv,
            openAi: stubClient);
        Assert.Equal(0, offlineExit);
        Assert.Equal(0, liveCalls);
        Assert.Contains("Sanitized", outText);
        Assert.DoesNotContain("\u001B[31m", outText);

        // 3. --allow-sensitive permits live call and records override acknowledgment.
        var (allowExit, allowOut, _) = RunCli(
            ["-w", _tempRoot, "-p", _promptFile, "process", "hostile-notes.txt", "--provider", "openai", "--strict-egress", "--allow-sensitive", "--non-interactive"],
            envReader: ReadEnv,
            openAi: stubClient);
        Assert.Equal(0, allowExit);
        Assert.Equal(1, liveCalls);
        Assert.Contains("Pre-egress check overridden via --allow-sensitive", allowOut);
    }

    [Fact]
    public void Execute_ProcessWithOversizedInput_RespectsSbaMaxInputBytesAndStrictEgress()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var dirs = workspaceService.Resolve(_tempRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        Directory.CreateDirectory(dirs.OutputDirectory);

        var bigContent = "Title: Large Discovery Log\n" + new string('A', 6000);
        File.WriteAllText(Path.Combine(dirs.InputDirectory, "oversized.txt"), bigContent);

        var liveCalls = 0;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            liveCalls++;
            return JsonResponse("""{"choices":[{"message":{"content":"{}"}}]}""");
        });
        var stubClient = new OpenAiGatewayClient(new HttpClient(handler));
        var env = new Dictionary<string, string?>
        {
            [RawDataCollector.MaxInputBytesEnvVar] = "2048",
            [OpenAiGatewayClient.ApiKeyEnvVar] = "sk-live-size-test-1234"
        };
        string? ReadEnv(string key) => env.TryGetValue(key, out var val) ? val : null;

        // 1. Offline mode succeeds with truncation notice when exceeding SBA_MAX_INPUT_BYTES.
        var (offlineSizeExit, offlineSizeOut, _) = RunCli(
            ["-w", _tempRoot, "-p", _promptFile, "process", "oversized.txt", "--offline", "--non-interactive"],
            envReader: ReadEnv,
            openAi: stubClient);
        Assert.Equal(0, offlineSizeExit);
        Assert.Equal(0, liveCalls);
        Assert.Contains("SBA_MAX_INPUT_BYTES", offlineSizeOut);
        Assert.Contains("truncated to", offlineSizeOut);

        // 2. Live provider with --strict-egress halts when input was truncated by SBA_MAX_INPUT_BYTES.
        var (strictSizeExit, _, strictSizeErr) = RunCli(
            ["-w", _tempRoot, "-p", _promptFile, "process", "oversized.txt", "--provider", "openai", "--strict-egress", "--non-interactive"],
            envReader: ReadEnv,
            openAi: stubClient);
        Assert.Equal(1, strictSizeExit);
        Assert.Equal(0, liveCalls);
        Assert.Contains("SBA_MAX_INPUT_BYTES exceeded", strictSizeErr);
    }

    [Fact]
    public void Execute_PreviewJsonAndCopyFields_BrowsesJsonArtifactsAndCopiesRawOrStructuredFields()
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempRoot);
        var clipboard = new TestClipboardService();

        Assert.Equal(0, RunCli(
            ["-w", _tempRoot, "-p", _promptFile, "draft", "Audit Zero Trust Token Store", "-t", "01", "--json", "--latest-pointer", "--offline"],
            clipboard: clipboard).ExitCode);

        Assert.True(File.Exists(Path.Combine(dirs.OutputDirectory, WorkspacePathService.CanonicalMarkdownFileName)));
        Assert.True(File.Exists(Path.Combine(dirs.OutputDirectory, WorkspacePathService.CanonicalJsonFileName)));
        var slugJsonPath = Assert.Single(
            Directory.GetFiles(dirs.OutputDirectory, "*.json"),
            p => !WorkspacePathService.IsCanonicalPointerFile(p));

        var (jsonExit, jsonOut, jsonErr) = RunCli(["-w", _tempRoot, "preview", "--json", "latest", "--copy", "json"], clipboard: clipboard);
        Assert.Equal(0, jsonExit);
        Assert.Empty(jsonErr);
        Assert.Contains("=== Saved JSON Outcome — ", jsonOut);
        Assert.Contains("  \"Title\": \"Audit Zero Trust Token Store\"", jsonOut);
        Assert.Contains("Audit Zero Trust Token Store", clipboard.CopiedTexts[0]);

        Assert.Equal(0, RunCli(["-w", _tempRoot, "preview", Path.GetFileName(slugJsonPath), "--copy", "title"], clipboard: clipboard).ExitCode);
        Assert.Equal("Audit Zero Trust Token Store", clipboard.CopiedTexts[1]);

        Assert.Equal(0, RunCli(["-w", _tempRoot, "preview", "latest", "--copy", "json"], clipboard: clipboard).ExitCode);
        Assert.Contains("\"Title\"", clipboard.CopiedTexts[2]);

        var (selectExit, selectOut, selectErr) = RunCli(
            ["-w", _tempRoot, "preview", "--select"],
            stdin: $"{Path.GetFileName(slugJsonPath)}\njson\n",
            clipboard: clipboard);
        Assert.Equal(0, selectExit);
        Assert.Contains("paired [.md + .json]", selectErr);
        Assert.Contains("\"Audit Zero Trust Token Store\"", selectOut);
    }

    [Fact]
    public void Execute_SequentialDraftsWithSameGoalAndConfigLatestPointer_PreserveUniqueSlugsAndUpdatePointer()
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempRoot);

        var (cfgExit, cfgOut, _) = RunCli(["-w", _tempRoot, "config", "--latest-pointer", "on", "--json", "on"]);
        Assert.Equal(0, cfgExit);
        Assert.Contains("Latest Pointer", cfgOut);

        for (var i = 1; i <= 2; i++)
        {
            Assert.Equal(0, RunCli(["-w", _tempRoot, "-p", _promptFile, "draft", "Enable MFA Recovery Codes", "-t", "02", "-d", $"Iteration {i} details", "--offline"]).ExitCode);
        }

        var slugMds = Directory.GetFiles(dirs.OutputDirectory, "*.md").Where(p => !WorkspacePathService.IsCanonicalPointerFile(p)).ToArray();
        var slugJsons = Directory.GetFiles(dirs.OutputDirectory, "*.json").Where(p => !WorkspacePathService.IsCanonicalPointerFile(p)).ToArray();

        Assert.Equal(2, slugMds.Length);
        Assert.Equal(2, slugJsons.Length);
        Assert.NotEqual(slugMds[0], slugMds[1]);
        Assert.Contains("Iteration 2 details", File.ReadAllText(Path.Combine(dirs.OutputDirectory, WorkspacePathService.CanonicalMarkdownFileName)));
        Assert.Contains("Iteration 2 details", File.ReadAllText(Path.Combine(dirs.OutputDirectory, WorkspacePathService.CanonicalJsonFileName)));
    }

    [Fact]
    public void Execute_StatusWithMismatchedKey_StaysOfflineAndFlagsFormatWarning()
    {
        var httpCalls = 0;
        using var handler = new StubHttpMessageHandler(_ =>
        {
            httpCalls++;
            return TestHttp.Json("{}");
        });
        using var verifyHttp = new HttpClient(handler);
        var offlineGemini = new GeminiApiClient(verifyHttp);

        const string mismatchedKey = "sk-ant-api03-wrongprovider9999";
        var (exitCode, stdout, stderr) = RunCli(
            ["status"],
            envReader: key => key == "GEMINI_API_KEY" ? mismatchedKey : null,
            gemini: offlineGemini,
            verifyHttp: verifyHttp);

        Assert.Equal(0, exitCode);
        Assert.Equal(0, httpCalls);
        Assert.Contains("Key Format Warnings (Offline):", stdout);
        Assert.Contains("[!] gemini", stdout);
        Assert.Contains("****9999", stdout);
        Assert.DoesNotContain("Live Provider Verification (--verify):", stdout);
        Assert.DoesNotContain(mismatchedKey, stdout);
        Assert.DoesNotContain(mismatchedKey, stderr);
    }

    [Fact]
    public void Execute_StatusWithCustomGatewayProxyToken_ProducesZeroFalsePositiveWarnings()
    {
        const string proxyToken = "voc-1234567890abcdef";
        var (exitCode, stdout, stderr) = RunCli(
            ["status"],
            envReader: key => key switch
            {
                "OPENAI_BASE_URL" => "https://openai.vocareum.com/v1",
                "OPENAI_API_KEY" => proxyToken,
                _ => null
            });

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("Key Format Warnings (Offline):", stdout);
        Assert.Contains("****cdef", stdout);
        Assert.DoesNotContain(proxyToken, stdout);
        Assert.DoesNotContain(proxyToken, stderr);
    }

    [Fact]
    public void Execute_StatusAndDoctorVerify_RunsLiveProbesAndHandlesSuccessFailureAndRedaction()
    {
        const string validGeminiKey = "AIzaSyStatusVerifyTest1234";
        using var okHandler = new StubHttpMessageHandler(_ =>
            TestHttp.Json("{\"models\":[{\"name\":\"models/gemini-2.5-flash\",\"supportedGenerationMethods\":[\"generateContent\"]}]}"));
        using var okHttp = new HttpClient(okHandler);
        var okGemini = new GeminiApiClient(okHttp);

        var (okCode, okStdout, okStderr) = RunCli(
            ["status", "--verify"],
            envReader: key => key == "GEMINI_API_KEY" ? validGeminiKey : null,
            gemini: okGemini,
            verifyHttp: okHttp);

        Assert.Equal(0, okCode);
        Assert.Contains("Live Provider Verification (--verify):", okStdout);
        Assert.Contains("[✓] gemini", okStdout);
        Assert.DoesNotContain(validGeminiKey, okStdout);
        Assert.DoesNotContain(validGeminiKey, okStderr);

        const string failingSecret = "opaque-gateway-fail-7788";
        using var failHandler = new StubHttpMessageHandler(_ =>
            TestHttp.Json(
                $"{{\"error\":{{\"message\":\"invalid bearer {failingSecret}\"}}}}",
                System.Net.HttpStatusCode.Unauthorized));
        using var failHttp = new HttpClient(failHandler);

        var (failCode, failStdout, failStderr) = RunCli(
            ["doctor", "--verify", "--provider", "openai", "--api-key", failingSecret, "--gateway-url", "https://gateway.internal/v1"],
            envReader: _ => null,
            verifyHttp: failHttp);

        Assert.Equal(1, failCode);
        Assert.Contains("Live Provider Verification (--verify):", failStdout);
        Assert.Contains("[!] openai", failStdout);
        Assert.Contains("****7788", failStdout);
        Assert.DoesNotContain(failingSecret, failStdout);
        Assert.DoesNotContain(failingSecret, failStderr);
    }

    [Fact]
    public void Execute_StatusWithDotNetUserSecrets_DisplaysUserSecretsSourceAndMasksKey()
    {
        var secretsDir = Path.Combine(_tempRoot, "user-secrets");
        Directory.CreateDirectory(secretsDir);
        var secretsPath = Path.Combine(secretsDir, "secrets.json");
        const string userSecretKey = "sk-proj-usersecret-testkey-9876";
        File.WriteAllText(secretsPath, $$"""{"OPENAI_API_KEY":"{{userSecretKey}}"}""");

        var userSecretsReader = new DotNetUserSecretsReader(secretsPath, _ => null);
        var (exitCode, stdout, stderr) = RunCli(
            ["status"],
            envReader: _ => null,
            userSecretsReader: userSecretsReader);

        Assert.Equal(0, exitCode);
        Assert.Contains(".NET User Secrets (OPENAI_API_KEY)", stdout);
        Assert.Contains("****9876", stdout);
        Assert.DoesNotContain(userSecretKey, stdout);
        Assert.DoesNotContain(userSecretKey, stderr);
    }

    [Fact]
    public void Execute_Models_EnforcesOfflinePreflightAndPreservesProxyTokensAndKeylessCopilot()
    {
        var httpCalls = 0;
        using var handler = new StubHttpMessageHandler((request, _) =>
        {
            httpCalls++;
            Assert.Equal("https://openai.vocareum.com/v1/models", request.RequestUri?.AbsoluteUri);
            return TestHttp.Json("""{"object":"list","data":[{"id":"gpt-4.1-mini","owned_by":"openai"}]}""");
        });
        using var httpClient = new HttpClient(handler);
        var openAiClient = new OpenAiGatewayClient(httpClient);

        const string mismatchedKey = "AIzaSyMismatchedKey9999";
        var (badExit, badOut, badErr) = RunCli(
            ["-w", _tempRoot, "models", "--provider", "openai"],
            envReader: key => key == OpenAiGatewayClient.ApiKeyEnvVar ? mismatchedKey : null,
            openAi: openAiClient);

        Assert.Equal(CliExitCodes.ValidationFailure, badExit);
        Assert.Equal(0, httpCalls);
        Assert.Contains("****9999", badErr);
        Assert.Contains("Mismatched provider key", badErr);
        Assert.DoesNotContain(mismatchedKey, badOut);
        Assert.DoesNotContain(mismatchedKey, badErr);

        const string proxyToken = "voc-proxy-token-4455";
        var (proxyExit, proxyOut, proxyErr) = RunCli(
            ["-w", _tempRoot, "models", "--provider", "openai", "--gateway-url", "https://openai.vocareum.com/v1"],
            envReader: key => key == OpenAiGatewayClient.ApiKeyEnvVar ? proxyToken : null,
            openAi: openAiClient);

        Assert.Equal(0, proxyExit);
        Assert.Equal(1, httpCalls);
        Assert.Contains("gpt-4.1-mini", proxyOut);
        Assert.DoesNotContain(proxyToken, proxyOut);
        Assert.DoesNotContain(proxyToken, proxyErr);

        var (copilotExit, copilotOut, _) = RunCli(
            ["-w", _tempRoot, "models", "--provider", "copilot-sdk"],
            envReader: _ => null,
            copilot: new StubCopilotSdkGateway());

        Assert.Equal(0, copilotExit);
        Assert.Contains("gpt-5-mini", copilotOut);
    }

    [Fact]
    public void Execute_ConfigTimeout_PersistsAndResetsProviderTimeoutSecondsAndAppearsInSummary()
    {
        var (setExit, setOut, setErr) = RunCli(["-w", _tempRoot, "config", "--timeout", "45"]);
        Assert.Equal(0, setExit);
        Assert.Empty(setErr);
        Assert.Contains("45s", setOut);

        var workspaceDirs = new WorkspacePathService(_ => null).Resolve(_tempRoot);
        var settingsService = new CliSettingsService();
        var loaded = settingsService.Load(workspaceDirs);
        Assert.Equal(45, loaded.ProviderTimeoutSeconds);
        Assert.Contains("\"providerTimeoutSeconds\": 45", settingsService.FormatPrettyJson(loaded));

        var (resetExit, resetOut, resetErr) = RunCli(["-w", _tempRoot, "config", "--timeout", "default"]);
        Assert.Equal(0, resetExit);
        Assert.Empty(resetErr);
        Assert.Contains("120s (default)", resetOut);

        var reloaded = settingsService.Load(workspaceDirs);
        Assert.Null(reloaded.ProviderTimeoutSeconds);
    }

    [Fact]
    public void Execute_CancellationAndTimeouts_ReturnDeterministicExitCodesAndRedactSecrets()
    {
        var workspaceService = new WorkspacePathService(_ => null);
        var dirs = workspaceService.Resolve(_tempRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        Directory.CreateDirectory(dirs.OutputDirectory);
        var notePath = Path.Combine(dirs.InputDirectory, "cancel-note.txt");
        File.WriteAllText(notePath, "As a user I want reliable cancellation and timeout diagnostics.");

        const string geminiKey = "AIzaCancelTimeoutSecretKey9876";
        var zeroPolicy = new AiHttpResiliencePolicy(maxRetries: 0, baseDelay: TimeSpan.Zero, maxRetryDelay: TimeSpan.Zero, sleep: _ => { });

        using var cts = new CancellationTokenSource();
        using var cancelHandler = new AsyncStubHttpMessageHandler(async (_, ct) =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return TestHttp.Json("{}");
        });
        using var cancelHttp = new HttpClient(cancelHandler);
        var cancelGemini = new GeminiApiClient(cancelHttp, resiliencePolicy: zeroPolicy);

        var (cancelExit, cancelOut, cancelErr) = RunCli(
            ["-w", _tempRoot, "-p", _promptFile, "process", notePath, "--provider", "gemini", "--gemini-live", "--non-interactive"],
            envReader: key => key == "GEMINI_API_KEY" ? geminiKey : null,
            gemini: cancelGemini,
            cancellationToken: cts.Token);

        Assert.Equal(130, cancelExit);
        Assert.Contains("cancelled", cancelErr, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(geminiKey, cancelOut);
        Assert.DoesNotContain(geminiKey, cancelErr);
        Assert.Empty(Directory.GetFiles(dirs.OutputDirectory));

        using var stallHandler = new AsyncStubHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return TestHttp.Json("{}");
        });
        using var stallHttp = new HttpClient(stallHandler);
        var stallGemini = new GeminiApiClient(stallHttp, resiliencePolicy: zeroPolicy);

        var (timeoutExit, timeoutOut, timeoutErr) = RunCli(
            ["-w", _tempRoot, "-p", _promptFile, "process", notePath, "--provider", "gemini", "--gemini-live", "--non-interactive"],
            envReader: key => key == "GEMINI_API_KEY" ? geminiKey : null,
            gemini: stallGemini,
            providerTimeoutOverride: TimeSpan.FromMilliseconds(60));

        Assert.Equal(1, timeoutExit);
        Assert.Contains("timed out", timeoutErr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--timeout", timeoutErr, StringComparison.Ordinal);
        Assert.DoesNotContain(geminiKey, timeoutOut);
        Assert.DoesNotContain(geminiKey, timeoutErr);
        Assert.Empty(Directory.GetFiles(dirs.OutputDirectory));
    }

    [Fact]
    public void Execute_BatchCircuitBreaker_FailsOverToOfflineOrSecondaryAndDoesNotTripOnCancellation()
    {
        var workspaceService = new WorkspacePathService(_ => null);
        var dirs = workspaceService.Resolve(_tempRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        Directory.CreateDirectory(dirs.OutputDirectory);

        for (var i = 1; i <= 4; i++)
        {
            File.WriteAllText(
                Path.Combine(dirs.InputDirectory, $"0{i}-story.txt"),
                $"Feature {i}: Add observability and retry guardrails for workflow {i}.");
        }

        const string geminiKey = "AIzaBatchFailoverGeminiKey1111";
        const string openAiKey = "sk-proj-BatchFailoverOpenAiKey2222";
        var zeroPolicy = new AiHttpResiliencePolicy(maxRetries: 0, baseDelay: TimeSpan.Zero, maxRetryDelay: TimeSpan.Zero, sleep: _ => { });

        var geminiModelCalls = 0;
        var geminiGenerateCalls = 0;
        using var failingGeminiHandler = new AsyncStubHttpMessageHandler((request, _) =>
        {
            var uri = request.RequestUri?.AbsoluteUri ?? string.Empty;
            if (uri.Contains("generateContent", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref geminiGenerateCalls);
                return Task.FromResult(TestHttp.Json("""{"error":{"code":503,"message":"upstream overloaded"}}""", System.Net.HttpStatusCode.ServiceUnavailable));
            }

            Interlocked.Increment(ref geminiModelCalls);
            return Task.FromResult(TestHttp.Json("""{"models":[{"name":"models/gemini-2.5-flash","displayName":"Gemini 2.5 Flash","supportedGenerationMethods":["generateContent"]}]}"""));
        });
        using var geminiHttp = new HttpClient(failingGeminiHandler);
        var geminiClient = new GeminiApiClient(geminiHttp, resiliencePolicy: zeroPolicy);

        var (offlineExit, offlineOut, offlineErr) = RunCli(
            ["-w", _tempRoot, "-p", _promptFile, "process", "all", "--provider", "gemini", "--gemini-live", "--non-interactive", "--fallback-provider", "offline"],
            envReader: key => key == "GEMINI_API_KEY" ? geminiKey : null,
            gemini: geminiClient);

        Assert.Equal(0, offlineExit);
        Assert.Equal(2, geminiGenerateCalls);
        Assert.Equal(2, geminiModelCalls);
        Assert.Equal(4, Directory.GetFiles(dirs.OutputDirectory, "*.md").Length);
        Assert.Contains("[circuit-breaker]", offlineOut);
        Assert.Contains("Batch circuit breaker tripped", offlineErr);
        Assert.DoesNotContain(geminiKey, offlineOut);
        Assert.DoesNotContain(geminiKey, offlineErr);

        foreach (var existing in Directory.GetFiles(dirs.OutputDirectory))
        {
            File.Delete(existing);
        }

        geminiModelCalls = 0;
        geminiGenerateCalls = 0;
        var openAiGenerateCalls = 0;
        using var openAiHandler = new AsyncStubHttpMessageHandler((request, _) =>
        {
            Interlocked.Increment(ref openAiGenerateCalls);
            return Task.FromResult(TestHttp.Json("""{"choices":[{"message":{"content":"{\"title\":\"Recovered Via OpenAI Fallback\",\"description\":\"Secondary provider processed item cleanly.\",\"userStory\":\"As an SRE, I want provider failover so batches finish cleanly.\",\"acceptanceCriteria\":[{\"given\":\"primary returns 503 twice\",\"when\":\"circuit breaker trips\",\"then\":\"remaining files route to OpenAI\"}]}"}}]}"""));
        });
        using var openAiHttp = new HttpClient(openAiHandler);
        var openAiClient = new OpenAiGatewayClient(openAiHttp, resiliencePolicy: zeroPolicy);

        var (secondaryExit, secondaryOut, secondaryErr) = RunCli(
            ["-w", _tempRoot, "-p", _promptFile, "process", "all", "--provider", "gemini", "--gemini-live", "--non-interactive", "--fallback-provider", "openai"],
            envReader: key => key switch
            {
                "GEMINI_API_KEY" => geminiKey,
                "OPENAI_API_KEY" => openAiKey,
                _ => null
            },
            gemini: geminiClient,
            openAi: openAiClient);

        Assert.Equal(0, secondaryExit);
        Assert.Equal(2, geminiGenerateCalls);
        Assert.Equal(4, openAiGenerateCalls);
        Assert.Equal(4, Directory.GetFiles(dirs.OutputDirectory, "*.md").Length);
        Assert.Contains("openai", secondaryOut, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Recovered Via OpenAI Fallback", secondaryOut);
        Assert.DoesNotContain(geminiKey, secondaryOut);
        Assert.DoesNotContain(openAiKey, secondaryOut);
        Assert.DoesNotContain(geminiKey, secondaryErr);
        Assert.DoesNotContain(openAiKey, secondaryErr);

        foreach (var existing in Directory.GetFiles(dirs.OutputDirectory))
        {
            File.Delete(existing);
        }

        using var cts = new CancellationTokenSource();
        using var cancelHandler = new AsyncStubHttpMessageHandler(async (_, ct) =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return TestHttp.Json("{}");
        });
        using var cancelHttp = new HttpClient(cancelHandler);
        var cancellingGemini = new GeminiApiClient(cancelHttp, resiliencePolicy: zeroPolicy);

        var (cancelExit, cancelOut, cancelErr) = RunCli(
            ["-w", _tempRoot, "-p", _promptFile, "process", "all", "--provider", "gemini", "--gemini-live", "--non-interactive", "--fallback-provider", "offline"],
            envReader: key => key == "GEMINI_API_KEY" ? geminiKey : null,
            gemini: cancellingGemini,
            cancellationToken: cts.Token);

        Assert.Equal(130, cancelExit);
        Assert.DoesNotContain("Batch circuit breaker tripped", cancelErr);
        Assert.DoesNotContain("[circuit-breaker]", cancelOut);
        Assert.Empty(Directory.GetFiles(dirs.OutputDirectory));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private sealed class AsyncStubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    private sealed class StubCopilotSdkGateway : ICopilotSdkGateway
    {
        public CopilotRuntimeDiagnostics InspectDiagnostics() =>
            new(true, "stdio-path", "/usr/local/bin/copilot", false, false, "Copilot CLI Ready");

        public Task<IReadOnlyList<CopilotModelDescriptor>> ListModelsAsync(
            string? gitHubToken = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CopilotModelDescriptor>>([new CopilotModelDescriptor("gpt-5-mini", "GPT-5 mini")]);

        public Task<string> GenerateContentAsync(
            CopilotGenerationRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Generation not used in models CLI test.");
    }
}
