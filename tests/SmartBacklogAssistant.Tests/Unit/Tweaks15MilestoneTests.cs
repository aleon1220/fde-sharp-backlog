using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;
using SmartBacklogAssistant.Workflow;

namespace SmartBacklogAssistant.Tests.Unit;

public sealed class Tweaks15MilestoneTests
{
    private sealed class FixedClockProvider(DateTimeOffset fixedLocalTime) : TimeProvider
    {
        private readonly TimeZoneInfo _fixedZone = TimeZoneInfo.CreateCustomTimeZone(
            "FixedTestZone",
            fixedLocalTime.Offset,
            "FixedTestZone",
            "FixedTestZone");

        public override TimeZoneInfo LocalTimeZone => _fixedZone;

        public override DateTimeOffset GetUtcNow() => fixedLocalTime.ToUniversalTime();
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, new MediaTypeHeaderValue("application/json"))
        };

    // --- Issue #71: First-Class xAI Grok Provider ---

    [Theory]
    [InlineData("6", AiProviderType.XaiGrok)]
    [InlineData("grok", AiProviderType.XaiGrok)]
    [InlineData("xai", AiProviderType.XaiGrok)]
    [InlineData("x.ai", AiProviderType.XaiGrok)]
    [InlineData("xai-grok", AiProviderType.XaiGrok)]
    [InlineData("grok-api", AiProviderType.XaiGrok)]
    public void AiModelOrchestrator_ResolveProvider_SupportsAllGrokAliases(string token, AiProviderType expected)
    {
        var orchestrator = new AiModelOrchestrator();
        Assert.Equal(expected, orchestrator.ResolveProvider(token));
        Assert.Equal("grok", RuntimeEnvironmentService.FormatProviderCode(AiProviderType.XaiGrok));
    }

    [Fact]
    public void OpenAiGatewayClient_ResolveXaiGrokConfiguration_UsesXaiDefaultsAndIsolatesFromOpenAiEnv()
    {
        var env = new Dictionary<string, string?>
        {
            [OpenAiGatewayClient.ApiKeyEnvVar] = "sk-openai-only-9999",
            [OpenAiGatewayClient.BaseUrlEnvVar] = "https://custom-openai-only.internal/v1",
            [OpenAiGatewayClient.GrokApiKeyEnvVar] = "xai-alias-key-4455"
        };

        var aliasConfig = OpenAiGatewayClient.ResolveXaiGrokConfiguration(k => env.TryGetValue(k, out var v) ? v : null);
        Assert.Equal(OpenAiGatewayClient.DefaultXaiBaseUrl, aliasConfig.BaseUrl);
        Assert.Equal("xai-alias-key-4455", aliasConfig.ApiKey);
        Assert.Equal(OpenAiWireApi.Responses, aliasConfig.WireApi);
        Assert.Contains("GROK_API_KEY", aliasConfig.ApiKeySourceDetail);

        env[OpenAiGatewayClient.XaiApiKeyEnvVar] = "\"Bearer xai-primary-key-8899\"";
        env[OpenAiGatewayClient.XaiBaseUrlEnvVar] = "https://us.api.x.ai/v1";
        env[OpenAiGatewayClient.XaiWireApiEnvVar] = "chat";

        var primaryConfig = OpenAiGatewayClient.ResolveXaiGrokConfiguration(k => env.TryGetValue(k, out var v) ? v : null);
        Assert.Equal("https://us.api.x.ai/v1", primaryConfig.BaseUrl);
        Assert.Equal("xai-primary-key-8899", primaryConfig.ApiKey);
        Assert.Equal(OpenAiWireApi.ChatCompletions, primaryConfig.WireApi);
        Assert.Equal("xai-env-9012", OpenAiGatewayClient.NormalizeRuntimeApiKey("XAI_API_KEY='xai-env-9012'"));
    }

    [Fact]
    public void ApiKeyManagementService_GrokKeyValidationAndLiveVerification_EnforcesPrefixAndRedactsSecrets()
    {
        var env = new Dictionary<string, string?>();
        var store = new SessionEnvironmentStore(
            externalReader: k => env.TryGetValue(k, out var v) ? v : null);
        var stubHandler = new StubHttpMessageHandler(req =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsoluteUri == "https://api.x.ai/v1/models")
            {
                return JsonResponse("""{"object":"list","data":[{"id":"grok-4.7","owned_by":"xai"},{"id":"grok-4.6","owned_by":"xai"}]}""");
            }

            return JsonResponse("""{"error":{"message":"unexpected endpoint"}}""", HttpStatusCode.NotFound);
        });

        var redactor = new SecretRedactor();
        var openAiClient = new OpenAiGatewayClient(new HttpClient(stubHandler));
        var keyService = new ApiKeyManagementService(
            store,
            openAiGatewayClient: openAiClient,
            secretRedactor: redactor);

        Assert.True(ApiKeyManagementService.TryResolveKeyProvider("6", out var resolved));
        Assert.Equal(AiProviderType.XaiGrok, resolved);
        Assert.Equal("https://console.x.ai", ApiKeyManagementService.GetMetadata(AiProviderType.XaiGrok).KeyPortalUrl);

        var badPrefix = keyService.ValidateKeyFormat(AiProviderType.XaiGrok, "not-a-valid-xai-token");
        Assert.False(badPrefix.IsValid);
        Assert.Contains("xai-", badPrefix.ErrorMessage);

        var crossProvider = keyService.ValidateKeyFormat(AiProviderType.GoogleGemini, "xai-realLookingSecret1234");
        Assert.False(crossProvider.IsValid);
        Assert.True(crossProvider.IsCrossProviderMismatch);
        Assert.Equal(AiProviderType.XaiGrok, crossProvider.DetectedMismatchedProvider);

        var setResult = keyService.SetKey(
            AiProviderType.XaiGrok,
            "xai-LiveVerifiedKey8899",
            ApiKeyStorageScope.Session,
            verifyLive: true);
        Assert.True(setResult.Succeeded);
        Assert.NotNull(setResult.LiveVerification);
        Assert.True(setResult.LiveVerification!.Succeeded);
        Assert.Equal(2, setResult.LiveVerification.AccessibleModelCount);
        Assert.Contains("****8899", setResult.LiveVerification.Summary);

        var redacted = redactor.Redact("Failed header Bearer xai-LiveVerifiedKey8899 on request");
        Assert.DoesNotContain("xai-LiveVerifiedKey8899", redacted);
        Assert.Contains("****8899", redacted);
    }

    [Fact]
    public void ModelCatalogService_GrokRecommendationsAndMismatchChecks_WorkAccurately()
    {
        var recs = ModelCatalogService.GetRecommendations(AiProviderType.XaiGrok);
        Assert.Contains(recs, r => r.ModelId == "grok-4.7" && r.IsRecommended);
        Assert.Equal(ModelCatalogService.XaiModelsDocsUrl, ModelCatalogService.GetOfficialDocsUrl(AiProviderType.XaiGrok));

        var validGrok = ModelCatalogService.ValidateModelSelection(AiProviderType.XaiGrok, "grok-4.7");
        Assert.True(validGrok.IsSupported);
        Assert.False(validGrok.IsKnownWarning);

        var wrongModelOnGrok = ModelCatalogService.ValidateModelSelection(AiProviderType.XaiGrok, "gpt-4o");
        Assert.False(wrongModelOnGrok.IsSupported);

        var grokModelOnGemini = ModelCatalogService.ValidateModelSelection(AiProviderType.GoogleGemini, "grok-4.7");
        Assert.False(grokModelOnGemini.IsSupported);
    }

    [Fact]
    public void Program_GrokLiveAndOfflineSubcommands_GenerateExpectedOutcomes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"sba-grok-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var promptFile = Path.Combine(tempRoot, "prompt.md");
            File.WriteAllText(promptFile, "# Prompt\n{{RAW_DATA}}");
            var env = new Dictionary<string, string?>
            {
                [OpenAiGatewayClient.XaiApiKeyEnvVar] = "xai-test-subcmd-secret-4321"
            };

            var stubClient = new OpenAiGatewayClient(new HttpClient(new StubHttpMessageHandler(req =>
            {
                if (req.Method == HttpMethod.Get && req.RequestUri!.AbsoluteUri == "https://api.x.ai/v1/models")
                {
                    return JsonResponse("""{"object":"list","data":[{"id":"grok-4.7","owned_by":"xai"}]}""");
                }

                Assert.Equal("https://api.x.ai/v1/responses", req.RequestUri!.AbsoluteUri);
                return JsonResponse("""
                    {
                      "output": [
                        {
                          "type": "reasoning",
                          "content": [{"type": "summary_text", "text": "internal thought"}]
                        },
                        {
                          "type": "message",
                          "content": [
                            {
                              "type": "output_text",
                              "text": "{\"title\":\"Add xAI Grok Streaming Retry\",\"description\":\"**Objective:** Improve Grok resilience.\\n* Retry transient 429s\",\"userStory\":\"As a user, I want resilient Grok retries so drafts succeed cleanly.\",\"scenarios\":[{\"given\":\"Rate limit occurs\",\"when\":\"CLI invokes Grok\",\"then\":\"Transient backoff succeeds\"}]}"
                            }
                          ]
                        }
                      ]
                    }
                    """);
            })));

            using var modelsOut = new StringWriter();
            using var modelsErr = new StringWriter();
            var modelsExit = Program.Execute(
                ["-w", tempRoot, "models", "--provider", "grok"],
                new StringReader(string.Empty),
                modelsOut,
                modelsErr,
                clipboardService: null,
                environmentReader: k => env.TryGetValue(k, out var v) ? v : null,
                openAiGatewayClient: stubClient);
            Assert.Equal(0, modelsExit);
            Assert.Contains("grok-4.7", modelsOut.ToString());

            using var draftOut = new StringWriter();
            using var draftErr = new StringWriter();
            var draftExit = Program.Execute(
                ["-w", tempRoot, "-p", promptFile, "draft", "Resilient Grok Retries", "--provider", "grok", "-t", "01", "--json"],
                new StringReader(string.Empty),
                draftOut,
                draftErr,
                clipboardService: null,
                environmentReader: k => env.TryGetValue(k, out var v) ? v : null,
                openAiGatewayClient: stubClient);
            Assert.Equal(0, draftExit);
            Assert.Contains("Add xAI Grok Streaming Retry", draftOut.ToString());
            Assert.DoesNotContain("xai-test-subcmd-secret-4321", draftOut.ToString());

            var dirs = new WorkspacePathService(_ => null).Resolve(tempRoot);
            var savedMd = Directory.GetFiles(dirs.OutputDirectory, "*.md");
            var savedJson = Directory.GetFiles(dirs.OutputDirectory, "*.json");
            Assert.Single(savedMd);
            Assert.Single(savedJson);
            Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-add-xai-grok-streaming-retry-goal\.md$", Path.GetFileName(savedMd[0]));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    // --- Issue #72: Consistent Timestamped Artifact Naming ---

    [Fact]
    public void WorkspacePathService_FormatArtifactBaseName_TruncatesToConciseNameAndHandlesCollisions()
    {
        var stamp = new DateTimeOffset(2026, 12, 1, 14, 5, 0, TimeSpan.Zero);
        var baseName = WorkspacePathService.FormatArtifactBaseName(
            "Implement Comprehensive Automated End to End Telemetry Pipeline Across Services Goal",
            stamp);
        Assert.Equal("2026-12-01_1405-implement-comprehensive-automated-end-to-goal", baseName);

        var tempOut = Path.Combine(Path.GetTempPath(), $"sba-naming-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempOut);
        try
        {
            var (md1, json1) = WorkspacePathService.ResolveUniqueArtifactPaths(
                tempOut,
                "Enable Dark Mode",
                stamp,
                BacklogType.Type01,
                checkJsonCollision: true);
            Assert.Equal("2026-12-01_1405-enable-dark-mode-goal.md", Path.GetFileName(md1));
            File.WriteAllText(md1, "one");

            var (md2, _) = WorkspacePathService.ResolveUniqueArtifactPaths(
                tempOut,
                "Enable Dark Mode",
                stamp,
                BacklogType.Type02,
                checkJsonCollision: true);
            Assert.Equal("2026-12-01_1405-enable-dark-mode-type02-goal.md", Path.GetFileName(md2));
            File.WriteAllText(md2, "two");

            var (md3, _) = WorkspacePathService.ResolveUniqueArtifactPaths(
                tempOut,
                "Enable Dark Mode",
                stamp,
                BacklogType.Type01,
                checkJsonCollision: true);
            Assert.Equal("2026-12-01_1405-enable-dark-mode-type01-goal.md", Path.GetFileName(md3));
            File.WriteAllText(md3, "three");

            var (md4, _) = WorkspacePathService.ResolveUniqueArtifactPaths(
                tempOut,
                "Enable Dark Mode",
                stamp,
                BacklogType.Type01,
                checkJsonCollision: true);
            Assert.Equal("2026-12-01_1405-enable-dark-mode-2-goal.md", Path.GetFileName(md4));
        }
        finally
        {
            if (Directory.Exists(tempOut))
            {
                Directory.Delete(tempOut, recursive: true);
            }
        }
    }

    [Fact]
    public void AiUserStoryWorkItemFlow_WithFixedTimeProvider_WritesExactTimestampedGoalArtifacts()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"sba-fixed-time-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var promptFile = Path.Combine(tempRoot, "prompt.md");
            var outDir = Path.Combine(tempRoot, "out");
            File.WriteAllText(promptFile, "# Prompt\n{{RAW_DATA}}");

            var fixedClock = new FixedClockProvider(new DateTimeOffset(2026, 12, 1, 9, 42, 0, TimeSpan.FromHours(-8)));
            var workflow = new AiUserStoryWorkItemFlow(
                new RawDataCollector(),
                new PromptTemplateService(),
                new AiModelOrchestrator(),
                new JiraBacklogFormatter(),
                timeProvider: fixedClock);

            using var output = new StringWriter();
            workflow.ExecuteQuickGoal(
                "Harden OAuth Session Audit",
                "both",
                new WorkflowOptions(
                    InputFilePath: tempRoot,
                    PromptFilePath: promptFile,
                    ProviderInput: "manual",
                    OutputDirectory: outDir,
                    NonInteractive: true,
                    JsonFileOut: true),
                new StringReader(string.Empty),
                output);

            Assert.True(File.Exists(Path.Combine(outDir, "2026-12-01_0942-harden-oauth-session-audit-goal.md")));
            Assert.True(File.Exists(Path.Combine(outDir, "2026-12-01_0942-harden-oauth-session-audit-goal.json")));
            Assert.True(File.Exists(Path.Combine(outDir, "2026-12-01_0942-harden-oauth-session-audit-type02-goal.md")));
            Assert.True(File.Exists(Path.Combine(outDir, "2026-12-01_0942-harden-oauth-session-audit-type02-goal.json")));
            Assert.False(File.Exists(Path.Combine(outDir, "jira-backlog-item.md")));

            var latest = CliMenuRunner.ResolveSavedMarkdownTarget("latest", outDir);
            Assert.StartsWith(Path.Combine(outDir, "2026-12-01_0942-harden-oauth-session-audit"), latest, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    // --- Issue #73: Official Provider SVG Assets & CLI/TUI Badges ---

    [Fact]
    public void ProviderBadgeService_AllProvidersHaveValidAccessibleEmbeddedSvgsAndLicenseDoc()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        var licenseDocPath = Path.Combine(repoRoot, "assets", "badges", "LICENSES.md");
        Assert.True(File.Exists(licenseDocPath));
        var licenseDoc = File.ReadAllText(licenseDocPath);

        var badges = ProviderBadgeService.GetAllBadges();
        Assert.Equal(7, badges.Count);

        foreach (var provider in Enum.GetValues<AiProviderType>())
        {
            var svgBadge = ProviderBadgeService.TryGetOfficialSvgBadge(provider);
            Assert.NotNull(svgBadge);
            Assert.False(string.IsNullOrWhiteSpace(svgBadge!.AccessibleLabel));
            Assert.False(string.IsNullOrWhiteSpace(svgBadge.BrandOwner));
            Assert.False(string.IsNullOrWhiteSpace(svgBadge.LicenseNotice));
            Assert.Contains("role=\"img\"", svgBadge.SvgMarkup);
            Assert.Contains("aria-label=", svgBadge.SvgMarkup);
            Assert.Contains("<title>", svgBadge.SvgMarkup);
            Assert.Contains(svgBadge.SvgFileName, licenseDoc);

            var xml = XDocument.Parse(svgBadge.SvgMarkup);
            Assert.Equal("svg", xml.Root?.Name.LocalName);
        }
    }

    [Fact]
    public void ProviderBadgeService_SupportsUnicodeAndAsciiFallbackAndRendersInStatus()
    {
        Assert.Equal("\U0001D54F xAI Grok", ProviderBadgeService.FormatCliBadge(AiProviderType.XaiGrok, preferUnicode: true));
        Assert.Equal("[Grok] xAI Grok", ProviderBadgeService.FormatCliBadge(AiProviderType.XaiGrok, preferUnicode: false));
        Assert.Equal("\u2726 Google Gemini", ProviderBadgeService.FormatCliBadge(AiProviderType.GoogleGemini, preferUnicode: true));
        Assert.Equal("[Gemini] Google Gemini", ProviderBadgeService.FormatCliBadge(AiProviderType.GoogleGemini, preferUnicode: false));

        Assert.False(ProviderBadgeService.SupportsInteractiveUnicode(k => k == "NO_COLOR" ? "1" : null));
        Assert.False(ProviderBadgeService.SupportsInteractiveUnicode(k => k == "TERM" ? "dumb" : null));

        var tempRoot = Path.Combine(Path.GetTempPath(), $"sba-badges-status-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var diag = new WorkspaceDiagnosticService(environmentReader: _ => null);
            using var output = new StringWriter();
            var exit = diag.RenderStatusTable(
                new WorkflowOptions(tempRoot, PromptTemplateService.DefaultPromptFilePath, ProviderInput: "grok", WorkspaceRoot: tempRoot),
                output);
            Assert.Equal(0, exit);
            var text = output.ToString();
            Assert.Contains("[Grok] xAI Grok (grok | Live)", text);
            Assert.Contains("xAI Grok API", text);
            Assert.Contains("[Gemini]", text);
            Assert.Contains("[Copilot]", text);
            Assert.Contains("[OpenAI]", text);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    // --- Issue #74: Fix xAI Grok API Error Attribution, Hints & Key Preflight ---

    [Fact]
    public void OpenAiGatewayClient_GrokHttp400Error_AttributesXaiAndEmitsXaiActionableHint()
    {
        var stubHandler = new StubHttpMessageHandler(_ =>
            JsonResponse("""{"error":"Incorrect API key provided. You can obtain an API key from https://console.x.ai."}""", HttpStatusCode.BadRequest));
        var client = new OpenAiGatewayClient(new HttpClient(stubHandler));
        var xaiConfig = OpenAiGatewayClient.ResolveXaiGrokConfiguration(k =>
            k == OpenAiGatewayClient.XaiApiKeyEnvVar ? "xai-invalid-test-key-113b" : null);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            client.GenerateContent(
                new OpenAiGatewayGenerationRequest(
                    ModelId: "grok-4.7",
                    Prompt: "Expand goal JSON",
                    ProviderDisplayName: "xAI Grok API"),
                xaiConfig));

        Assert.StartsWith("xAI Grok API request failed with HTTP 400", ex.Message);
        Assert.DoesNotContain("OpenAI Gateway", ex.Message);

        var hint = TerminalUx.ResolveActionableHint(ex);
        Assert.NotNull(hint);
        Assert.Contains("XAI_API_KEY", hint);
        Assert.Contains("backlog keys verify grok", hint);
        Assert.DoesNotContain("OPENAI_API_KEY", hint);
    }

    [Fact]
    public void AiProviderOrchestrator_XaiPreflight_RejectsCrossProviderKeyWithoutHttpCall()
    {
        var httpCalls = 0;
        var stubClient = new OpenAiGatewayClient(new HttpClient(new StubHttpMessageHandler(_ =>
        {
            httpCalls++;
            return JsonResponse("{}");
        })));

        var orchestrator = new AiProviderOrchestrator(
            openAiGatewayClient: stubClient,
            environmentReader: k => k == OpenAiGatewayClient.XaiApiKeyEnvVar ? "sk-proj-OpenAiKey123456" : null);

        var ex = Assert.Throws<ApiKeyValidationException>(() =>
            orchestrator.GenerateDraft(new MultiProviderGenerationRequest(
                Provider: AiProviderType.XaiGrok,
                RenderedPrompt: "Draft test",
                BacklogType: BacklogType.Type01,
                LiveEnabled: true)));

        Assert.Equal(0, httpCalls);
        Assert.Contains("****3456", ex.Message);
        Assert.Contains("xai-", ex.Message);
        Assert.NotNull(ex.ActionableHint);
        Assert.Contains("https://console.x.ai", ex.ActionableHint);
    }

    // --- Issue #75: CLI agy Two-Horizontal-Line Emphasis & Prompt Framing ---

    [Fact]
    public void ConsoleColorWriter_WriteEmphasizedSectionAndRules_FrameOutputWithDualLinesAndAsciiFallback()
    {
        using var unicodeOut = new StringWriter();
        var unicodeWriter = new ConsoleColorWriter(unicodeOut, enableColor: false, theme: CliThemeStyle.Agy);
        unicodeWriter.WriteEmphasizedSection(
            "=== Agy Output Emphasis ===",
            () => unicodeWriter.WriteMuted("  Readable summary line"),
            preferUnicode: true);

        var unicodeLines = unicodeOut.ToString().Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, unicodeLines.Length);
        Assert.All(new[] { unicodeLines[0], unicodeLines[^1] }, line => Assert.All(line, ch => Assert.Equal('─', ch)));
        Assert.Equal(unicodeLines[0], unicodeLines[^1]);
        Assert.Equal("=== Agy Output Emphasis ===", unicodeLines[1]);
        Assert.Equal("  Readable summary line", unicodeLines[2]);

        using var asciiOut = new StringWriter();
        var asciiWriter = new ConsoleColorWriter(asciiOut, enableColor: false, theme: CliThemeStyle.Agy);
        asciiWriter.WriteHorizontalRule(width: 60, preferUnicode: false);
        Assert.Equal(new string('-', 60), asciiOut.ToString().Trim());
        Assert.Equal(ConsoleColor.DarkCyan, unicodeWriter.GetRuleColor());
    }

    [Fact]
    public void InteractiveSelector_SelectMenuOptionWithHighlight_FramesPromptWithDualHorizontalLines()
    {
        using var writer = new StringWriter();
        var color = new ConsoleColorWriter(writer, enableColor: false, theme: CliThemeStyle.Agy);
        var options = new List<HighlightedMenuOption>
        {
            new("1", "Option One"),
            new("0", "Exit")
        };

        var selected = InteractiveSelector.SelectMenuOptionWithHighlight(
            options,
            0,
            "backlog > ",
            new StringReader("1\n"),
            color);

        Assert.Equal("1", selected);
        var lines = writer.ToString().Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var expectedRuleChar = color.SupportsUnicodeRules() ? '─' : '-';
        var ruleLines = lines.Where(l => l.Length >= 56 && l.All(c => c == expectedRuleChar)).ToArray();
        Assert.Equal(2, ruleLines.Length);
        Assert.Contains(lines, l => l.Contains("backlog > "));
    }

    [Theory]
    [InlineData(10, 10, 80, 10, 10)]
    [InlineData(10, 79, 80, 79, 10)]
    [InlineData(10, 80, 80, 0, 11)]
    [InlineData(10, 165, 80, 5, 12)]
    public void InteractiveSelector_ComputePromptCursorCoords_HandlesSingleAndWrappedRowsAccurately(
        int promptRow,
        int absoluteOffset,
        int wrapWidth,
        int expectedCol,
        int expectedRow)
    {
        var (col, row) = InteractiveSelector.ComputePromptCursorCoords(promptRow, absoluteOffset, wrapWidth);

        Assert.Equal(expectedCol, col);
        Assert.Equal(expectedRow, row);
    }

    // --- Issue #81: Grouped Test Report Summary (scripts/test.sh & scripts/test.ps1) ---

    [Fact]
    public void TestRunner_GroupedSummaryScripts_MaintainParityAndRenderHybridDomainFailuresVerboseAndMarkdownCleanly()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        var bashScript = Path.Combine(repoRoot, "scripts", "test.sh");
        var psScript = Path.Combine(repoRoot, "scripts", "test.ps1");

        var bashContent = File.ReadAllText(bashScript);
        var psContent = File.ReadAllText(psScript);

        foreach (var marker in new[] { "hybrid", "layer", "class", "domain", "GITHUB_STEP_SUMMARY", "TopSlowest" })
        {
            if (marker == "TopSlowest")
            {
                Assert.Contains("--top-slowest", bashContent);
                Assert.Contains("-TopSlowest", psContent);
                continue;
            }

            Assert.Contains(marker, bashContent);
            Assert.Contains(marker, psContent);
        }

        Assert.Contains("--group-by", bashContent);
        Assert.Contains("-GroupBy", psContent);
        Assert.Contains("--markdown", bashContent);
        Assert.Contains("-MarkdownPath", psContent);
        Assert.Contains("--trx-file", bashContent);
        Assert.Contains("-TrxFile", psContent);
        Assert.Contains("-Filter", psContent);
        Assert.Contains("-NoBuild", psContent);

        // Issue #83: Ensure all PowerShell scripts remain 7-bit ASCII (zero UTF-8 BOM-less PS 5.1 tokenizer/mojibake hazards)
        foreach (var psFile in Directory.GetFiles(Path.Combine(repoRoot, "scripts"), "*.ps1", SearchOption.TopDirectoryOnly))
        {
            var rawBytes = File.ReadAllBytes(psFile);
            Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF, $"Unexpected UTF-8 BOM in '{psFile}'.");
            Assert.All(rawBytes, b => Assert.True(b <= 0x7F, $"Non-ASCII byte 0x{b:X2} in '{psFile}' breaks Windows PowerShell 5.1."));
        }

        // Verify streaming XmlReader, BOM-free UTF-8 export, InvariantCulture parsing, StringBuilder batching, and no slow Group-Object/XPath calls
        Assert.Contains("System.Xml.XmlReader", psContent);
        Assert.Contains("CultureInfo]::InvariantCulture", psContent);
        Assert.Contains("UTF8Encoding]::new($false)", psContent);
        Assert.Contains("System.Text.StringBuilder", psContent);
        Assert.Contains("@dotnetArgArray", psContent);
        Assert.DoesNotContain("SelectNodes", psContent);
        Assert.DoesNotContain("Group-Object", psContent);
        Assert.DoesNotContain("-Encoding UTF8", psContent);

        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), $"sba-test-report-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var failingTrx = Path.Combine(tempDir, "failing.trx");
            File.WriteAllText(
                failingTrx,
                """
                <?xml version="1.0" encoding="utf-8"?>
                <TestRun id="11111111-1111-1111-1111-111111111111" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                  <Results>
                    <UnitTestResult testId="aaaaaaaa-0000-0000-0000-000000000001" testName="SmartBacklogAssistant.Tests.Unit.OpenAiGatewayClientTests.ValidCall_Passes" duration="00:00:00.0150000" outcome="Passed" />
                    <UnitTestResult testId="aaaaaaaa-0000-0000-0000-000000000002" testName="SmartBacklogAssistant.Tests.Unit.OpenAiGatewayClientTests.InvalidUrl_Fails" duration="00:00:00.0420000" outcome="Failed">
                      <Output>
                        <ErrorInfo>
                          <Message>Expected status 200, got 400</Message>
                        </ErrorInfo>
                      </Output>
                    </UnitTestResult>
                    <UnitTestResult testId="bbbbbbbb-0000-0000-0000-000000000003" testName="SmartBacklogAssistant.Tests.Unit.ReleaseBinaryContractTests.Contract_Ok" duration="00:00:00.0100000" outcome="Passed" />
                    <UnitTestResult testId="cccccccc-0000-0000-0000-000000000004" testName="SmartBacklogAssistant.Tests.Integration.CliMenuRunnerTests.Wizard_SlowPass" duration="00:00:01.2500000" outcome="Passed" />
                    <UnitTestResult testId="cccccccc-0000-0000-0000-000000000005" testName="SmartBacklogAssistant.Tests.Integration.CliMenuRunnerTests.Skipped_Case" duration="00:00:00.0000000" outcome="NotExecuted" />
                  </Results>
                  <TestDefinitions>
                    <UnitTest id="aaaaaaaa-0000-0000-0000-000000000001"><TestMethod className="SmartBacklogAssistant.Tests.Unit.OpenAiGatewayClientTests" name="ValidCall_Passes" /></UnitTest>
                    <UnitTest id="aaaaaaaa-0000-0000-0000-000000000002"><TestMethod className="SmartBacklogAssistant.Tests.Unit.OpenAiGatewayClientTests" name="InvalidUrl_Fails" /></UnitTest>
                    <UnitTest id="bbbbbbbb-0000-0000-0000-000000000003"><TestMethod className="SmartBacklogAssistant.Tests.Unit.ReleaseBinaryContractTests" name="Contract_Ok" /></UnitTest>
                    <UnitTest id="cccccccc-0000-0000-0000-000000000004"><TestMethod className="SmartBacklogAssistant.Tests.Integration.CliMenuRunnerTests" name="Wizard_SlowPass" /></UnitTest>
                    <UnitTest id="cccccccc-0000-0000-0000-000000000005"><TestMethod className="SmartBacklogAssistant.Tests.Integration.CliMenuRunnerTests" name="Skipped_Case" /></UnitTest>
                  </TestDefinitions>
                </TestRun>
                """);

            static (int ExitCode, string StdOut, string StdErr) RunBashScript(
                string scriptPath,
                string args,
                string? stepSummaryEnv = null)
            {
                var psi = new ProcessStartInfo("bash", $"\"{scriptPath}\" {args}")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                };
                psi.Environment["NO_COLOR"] = "1";
                if (stepSummaryEnv is null)
                {
                    psi.Environment.Remove("GITHUB_STEP_SUMMARY");
                }
                else
                {
                    psi.Environment["GITHUB_STEP_SUMMARY"] = stepSummaryEnv;
                }

                using var proc = Process.Start(psi)!;
                var stdout = proc.StandardOutput.ReadToEnd();
                var stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit();
                return (proc.ExitCode, stdout, stderr);
            }

            // 1. Default hybrid summary on failing TRX (concise grouped table + failure reason + top-2 slowest)
            var hybridRun = RunBashScript(bashScript, $"--trx-file \"{failingTrx}\" --top-slowest 2 --no-step-summary");
            Assert.Equal(1, hybridRun.ExitCode);
            Assert.Contains("Test Report — Grouped Summary (Layer -> Class)", hybridRun.StdOut);
            Assert.Contains("[Unit] (1 suites)", hybridRun.StdOut);
            Assert.Contains("Subtotal (Unit)", hybridRun.StdOut);
            Assert.Contains("[Contract] (1 suites)", hybridRun.StdOut);
            Assert.Contains("[Integration] (1 suites)", hybridRun.StdOut);
            Assert.Contains("Failed Tests (1):", hybridRun.StdOut);
            Assert.Contains("Reason: Expected status 200, got 400", hybridRun.StdOut);
            Assert.Contains("Slowest Tests (Top 2):", hybridRun.StdOut);
            Assert.Contains("Summary: Passed: 3, Failed: 1, Skipped: 1, Total: 5 | Suites: 3", hybridRun.StdOut);
            Assert.DoesNotContain("ValidCall Passes", hybridRun.StdOut);

            // 2. Domain + --verbose + --markdown export
            var mdPath = Path.Combine(tempDir, "report.md");
            var domainRun = RunBashScript(bashScript, $"--trx-file \"{failingTrx}\" --group-by domain --verbose --markdown \"{mdPath}\" --no-step-summary");
            Assert.Equal(1, domainRun.ExitCode);
            Assert.Contains("Test Report — Grouped Summary (Functional Domain)", domainRun.StdOut);
            Assert.Contains("Test Results (Grouped Per-Test Breakdown)", domainRun.StdOut);
            Assert.Contains("ValidCall Passes", domainRun.StdOut);
            Assert.True(File.Exists(mdPath));
            var mdContent = File.ReadAllText(mdPath);
            Assert.Contains("| AI Providers & Models | FAIL | 1 | 1 | 0 | 2 |", mdContent);
            Assert.Contains("### Failed Tests (1)", mdContent);
            Assert.Contains("<details>", mdContent);

            // 3. All-passing TRX + auto-writing GITHUB_STEP_SUMMARY
            var passingTrx = Path.Combine(tempDir, "passing.trx");
            File.WriteAllText(
                passingTrx,
                """
                <?xml version="1.0" encoding="utf-8"?>
                <TestRun id="22222222-2222-2222-2222-222222222222" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                  <Results>
                    <UnitTestResult testId="dddddddd-0000-0000-0000-000000000001" testName="SmartBacklogAssistant.Tests.Unit.RawDataCollectorTests.Ok_Case" duration="00:00:00.0050000" outcome="Passed" />
                  </Results>
                  <TestDefinitions>
                    <UnitTest id="dddddddd-0000-0000-0000-000000000001"><TestMethod className="SmartBacklogAssistant.Tests.Unit.RawDataCollectorTests" name="Ok_Case" /></UnitTest>
                  </TestDefinitions>
                </TestRun>
                """);
            var stepSummaryPath = Path.Combine(tempDir, "step-summary.md");
            var passRun = RunBashScript(bashScript, $"--trx-file \"{passingTrx}\" --group-by layer", stepSummaryPath);
            Assert.Equal(0, passRun.ExitCode);
            Assert.Contains("Summary: Passed: 1, Failed: 0, Skipped: 0, Total: 1 | Suites: 1", passRun.StdOut);
            Assert.True(File.Exists(stepSummaryPath));
            Assert.Contains("**Outcome:** PASSED", File.ReadAllText(stepSummaryPath));

            // 4. Invalid --group-by exits non-zero cleanly
            var badArgRun = RunBashScript(bashScript, "--group-by unknown --no-step-summary");
            Assert.Equal(2, badArgRun.ExitCode);
            Assert.Contains("Invalid --group-by", badArgRun.StdErr);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
