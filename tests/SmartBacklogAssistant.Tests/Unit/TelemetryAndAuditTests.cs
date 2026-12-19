using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;

namespace SmartBacklogAssistant.Tests.Unit;

public sealed class TelemetryAndAuditTests : IDisposable
{
    private readonly string _tempRoot;

    public TelemetryAndAuditTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"sba-telemetry-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private (int ExitCode, string StdOut, string StdErr) RunCli(
        string[] args,
        Func<string, string?>? envReader = null,
        GeminiApiClient? gemini = null,
        OpenAiGatewayClient? openAi = null,
        CancellationToken cancellationToken = default)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = Program.Execute(
            args,
            new StringReader(string.Empty),
            stdout,
            stderr,
            environmentReader: envReader ?? (_ => null),
            geminiApiClient: gemini,
            openAiGatewayClient: openAi,
            userSecretsReader: new DotNetUserSecretsReader(Path.Combine(_tempRoot, "missing-secrets.json"), _ => null),
            cancellationToken: cancellationToken);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void GeminiApiClient_GenerateContentWithUsage_ExtractsUsageMetadata_AndReturnsNullWhenOmitted()
    {
        const string withUsageJson = """
            {
              "candidates": [
                {
                  "content": {
                    "parts": [{ "text": "{\"title\":\"Hello\"}" }]
                  }
                }
              ],
              "usageMetadata": {
                "promptTokenCount": 120,
                "candidatesTokenCount": 85,
                "cachedContentTokenCount": 40,
                "thoughtsTokenCount": 15,
                "totalTokenCount": 260
              }
            }
            """;

        using var handlerWithUsage = new StubHttpMessageHandler(_ => TestHttp.Json(withUsageJson));
        using var httpWithUsage = new HttpClient(handlerWithUsage);
        var clientWithUsage = new GeminiApiClient(httpWithUsage);

        var payloadWithUsage = clientWithUsage.GenerateContentWithUsage("AIzaSyValidTestKeyForUnitTests12345", "gemini-2.5-flash", "prompt");
        Assert.Equal("{\"title\":\"Hello\"}", payloadWithUsage.Text);
        Assert.NotNull(payloadWithUsage.TokenUsage);
        Assert.Equal(120, payloadWithUsage.TokenUsage!.InputTokens);
        Assert.Equal(85, payloadWithUsage.TokenUsage.OutputTokens);
        Assert.Equal(40, payloadWithUsage.TokenUsage.CacheReadTokens);
        Assert.Equal(15, payloadWithUsage.TokenUsage.ReasoningTokens);
        Assert.Equal(260, payloadWithUsage.TokenUsage.TotalTokens);

        const string withoutUsageJson = """
            {
              "candidates": [
                {
                  "content": {
                    "parts": [{ "text": "{\"title\":\"NoUsage\"}" }]
                  }
                }
              ]
            }
            """;

        using var handlerWithoutUsage = new StubHttpMessageHandler(_ => TestHttp.Json(withoutUsageJson));
        using var httpWithoutUsage = new HttpClient(handlerWithoutUsage);
        var clientWithoutUsage = new GeminiApiClient(httpWithoutUsage);

        var payloadWithoutUsage = clientWithoutUsage.GenerateContentWithUsage("AIzaSyValidTestKeyForUnitTests12345", "gemini-2.5-flash", "prompt");
        Assert.Equal("{\"title\":\"NoUsage\"}", payloadWithoutUsage.Text);
        Assert.Null(payloadWithoutUsage.TokenUsage);
    }

    [Fact]
    public void OpenAiGatewayClient_GenerateContentWithUsage_ExtractsChatAndResponsesUsage_AndReturnsNullWhenOmitted()
    {
        const string chatUsageJson = """
            {
              "choices": [
                { "message": { "content": "{\"title\":\"Chat\"}" } }
              ],
              "usage": {
                "prompt_tokens": 200,
                "completion_tokens": 50,
                "total_tokens": 250,
                "prompt_tokens_details": { "cached_tokens": 30 },
                "completion_tokens_details": { "reasoning_tokens": 10 }
              }
            }
            """;

        using var chatHandler = new StubHttpMessageHandler(_ => TestHttp.Json(chatUsageJson));
        using var chatHttp = new HttpClient(chatHandler);
        var chatClient = new OpenAiGatewayClient(chatHttp);
        var chatConfig = OpenAiGatewayClient.ResolveConfiguration(_ => null, explicitApiKey: "sk-proj-TestChat123456", explicitBaseUrl: "https://api.openai.com/v1", explicitWireApi: "chat");

        var chatPayload = chatClient.GenerateContentWithUsage(
            new OpenAiGatewayGenerationRequest("gpt-4o", "prompt", ApiKey: "sk-proj-TestChat123456", BaseUrl: "https://api.openai.com/v1", WireApi: OpenAiWireApi.ChatCompletions),
            chatConfig);
        Assert.Equal("{\"title\":\"Chat\"}", chatPayload.Text);
        Assert.NotNull(chatPayload.TokenUsage);
        Assert.Equal(200, chatPayload.TokenUsage!.InputTokens);
        Assert.Equal(50, chatPayload.TokenUsage.OutputTokens);
        Assert.Equal(30, chatPayload.TokenUsage.CacheReadTokens);
        Assert.Equal(10, chatPayload.TokenUsage.ReasoningTokens);
        Assert.Equal(250, chatPayload.TokenUsage.TotalTokens);

        const string responsesUsageJson = """
            {
              "output_text": "{\"title\":\"Resp\"}",
              "usage": {
                "input_tokens": 320,
                "output_tokens": 80,
                "total_tokens": 400,
                "input_tokens_details": { "cached_tokens": 64 },
                "output_tokens_details": { "reasoning_tokens": 16 }
              }
            }
            """;

        using var respHandler = new StubHttpMessageHandler(_ => TestHttp.Json(responsesUsageJson));
        using var respHttp = new HttpClient(respHandler);
        var respClient = new OpenAiGatewayClient(respHttp);
        var respConfig = OpenAiGatewayClient.ResolveConfiguration(_ => null, explicitApiKey: "sk-proj-TestResp123456", explicitBaseUrl: "https://api.openai.com/v1", explicitWireApi: "responses");

        var respPayload = respClient.GenerateContentWithUsage(
            new OpenAiGatewayGenerationRequest("gpt-4.1", "prompt", ApiKey: "sk-proj-TestResp123456", BaseUrl: "https://api.openai.com/v1", WireApi: OpenAiWireApi.Responses),
            respConfig);
        Assert.Equal("{\"title\":\"Resp\"}", respPayload.Text);
        Assert.NotNull(respPayload.TokenUsage);
        Assert.Equal(320, respPayload.TokenUsage!.InputTokens);
        Assert.Equal(80, respPayload.TokenUsage.OutputTokens);
        Assert.Equal(64, respPayload.TokenUsage.CacheReadTokens);
        Assert.Equal(16, respPayload.TokenUsage.ReasoningTokens);
        Assert.Equal(400, respPayload.TokenUsage.TotalTokens);

        const string noUsageJson = """{"choices":[{"message":{"content":"{\"title\":\"NoUsage\"}"}}]}""";
        using var omittedHandler = new StubHttpMessageHandler(_ => TestHttp.Json(noUsageJson));
        using var omittedHttp = new HttpClient(omittedHandler);
        var omittedClient = new OpenAiGatewayClient(omittedHttp);

        var omittedPayload = omittedClient.GenerateContentWithUsage(
            new OpenAiGatewayGenerationRequest("gpt-4o", "prompt", ApiKey: "sk-proj-TestChat123456", BaseUrl: "https://api.openai.com/v1"),
            chatConfig);
        Assert.Null(omittedPayload.TokenUsage);
    }

    [Fact]
    public void TelemetryCostEstimator_CalculatesKnownModelCosts_AndReturnsNullWhenUnknownOrIncomplete()
    {
        var usage = new TokenUsageMetrics(InputTokens: 1_000, OutputTokens: 500, TotalTokens: 1_500);
        var cost = TelemetryCostEstimator.EstimateUsd("models/gemini-2.5-flash", usage, out var basis);
        Assert.Equal(0.001550m, cost);
        Assert.NotNull(basis);
        Assert.Contains("gemini-2.5-flash", basis);

        Assert.Null(TelemetryCostEstimator.EstimateUsd("custom-local-model", usage, out _));
        Assert.Null(TelemetryCostEstimator.EstimateUsd("gpt-4o", new TokenUsageMetrics(InputTokens: 100, OutputTokens: null), out _));
        Assert.Null(TelemetryCostEstimator.EstimateUsd("gpt-4o", null, out _));
    }

    [Fact]
    public void ProgramExecute_LiveGeminiWithMetricsAndAuditOut_EmitsCorrelatedSchemaValidManifestWithoutLeakingSecretsOrRawText()
    {
        const string fakeApiKey = "AIzaSyLiveTelemetryKey998877665544332211";
        const string secretNoteSentinel = "UniqueDiscoveryNoteBodySentinel-DoNotLeakInManifest";
        const string promptTemplateSentinel = "UniquePromptTemplateSentinel-DoNotLeakInManifest";

        var customPromptPath = Path.Combine(_tempRoot, "custom-telemetry-prompt.md");
        File.WriteAllText(customPromptPath, $"# Custom\n{promptTemplateSentinel}\n<<<BEGIN UNTRUSTED INPUT DATA>>>\n{{{{RAW_DATA}}}}\n<<<END UNTRUSTED INPUT DATA>>>");

        var notePath = Path.Combine(_tempRoot, "discovery.txt");
        File.WriteAllText(notePath, $"Goal details:\n- {secretNoteSentinel}\n- Build telemetry pipeline");

        var auditPath = Path.Combine(_tempRoot, "audit", "live-run.json");
        const string modelsJson = """
            {
              "models": [
                { "name": "models/gemini-2.5-flash", "displayName": "Gemini 2.5 Flash", "supportedGenerationMethods": ["generateContent"] }
              ]
            }
            """;
        const string generateJson = """
            {
              "candidates": [
                {
                  "content": {
                    "parts": [
                      {
                        "text": "{\"title\":\"Ship Run Audit Telemetry\",\"userStory\":\"As an SRE, I want audit manifests so runs are observable.\",\"description\":\"Track token counts and stage latencies per CLI execution safely.\",\"scenarios\":[{\"given\":\"A live run completes\",\"when\":\"--audit-out is provided\",\"then\":\"A redacted JSON audit manifest is written\"}]}"
                      }
                    ]
                  }
                }
              ],
              "usageMetadata": {
                "promptTokenCount": 410,
                "candidatesTokenCount": 95,
                "cachedContentTokenCount": 120,
                "thoughtsTokenCount": 25,
                "totalTokenCount": 650
              }
            }
            """;

        using var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri?.AbsoluteUri ?? string.Empty;
            if (url.Contains(":generateContent", StringComparison.OrdinalIgnoreCase))
            {
                return TestHttp.Json(generateJson);
            }

            return TestHttp.Json(modelsJson);
        });
        using var httpClient = new HttpClient(handler);
        var geminiClient = new GeminiApiClient(httpClient);

        var (exitCode, stdout, stderr) = RunCli(
            [
                "-w", _tempRoot,
                "process", notePath,
                "--provider", "gemini",
                "--gemini-live",
                "--model", "gemini-2.5-flash",
                "--api-key", fakeApiKey,
                "--prompt", customPromptPath,
                "--type", "01",
                "--json",
                "--metrics",
                "--audit-out", auditPath,
                "--log-level", "information",
                "--log-format", "json",
                "--non-interactive"
            ],
            gemini: geminiClient);

        Assert.Equal(CliExitCodes.Success, exitCode);
        Assert.Contains("[metrics] runId=", stdout);
        Assert.Contains("[metrics] stages:", stdout);
        Assert.Contains("Collect=", stdout);
        Assert.Contains("FormatSave=", stdout);
        Assert.Contains("input=410 output=95 total=650", stdout);
        Assert.Contains("cacheRead=120", stdout);
        Assert.Contains("reasoning=25", stdout);
        Assert.Contains("estCost=$", stdout);

        Assert.True(File.Exists(auditPath));
        var rawManifestJson = File.ReadAllText(auditPath);
        Assert.DoesNotContain(fakeApiKey, rawManifestJson);
        Assert.DoesNotContain(secretNoteSentinel, rawManifestJson);
        Assert.DoesNotContain(promptTemplateSentinel, rawManifestJson);

        using var doc = JsonDocument.Parse(rawManifestJson);
        var root = doc.RootElement;
        AssertSchemaCompliantAuditManifest(root);

        var runId = root.GetProperty("runId").GetString()!;
        Assert.True(root.GetProperty("usedLiveProvider").GetBoolean());
        Assert.False(root.GetProperty("offlineFallback").GetBoolean());
        Assert.Equal(CliExitCodes.Success, root.GetProperty("exitCode").GetInt32());
        Assert.Equal("succeeded", root.GetProperty("outcome").GetString());
        Assert.Equal(410, root.GetProperty("tokenUsage").GetProperty("inputTokens").GetInt32());
        Assert.Equal(95, root.GetProperty("tokenUsage").GetProperty("outputTokens").GetInt32());
        Assert.Equal(650, root.GetProperty("tokenUsage").GetProperty("totalTokens").GetInt32());
        Assert.True(root.GetProperty("estimatedCostUsd").GetDecimal() > 0m);
        Assert.Equal(2, root.GetProperty("generatedArtifacts").GetArrayLength());

        // Verify correlation runId appears cleanly in NDJSON stderr logs
        Assert.Contains(runId, stderr);
        Assert.DoesNotContain(fakeApiKey, stderr);
    }

    [Fact]
    public void ProgramExecute_DefaultWithoutMetricsFlag_IsQuiet_AndOfflineManifestLeavesTokensNull()
    {
        var auditPath = Path.Combine(_tempRoot, "offline-audit.json");
        var (quietExit, quietOut, _) = RunCli([
            "-w", _tempRoot,
            "draft", "Standardize Offline Run",
            "--offline",
            "--dry-run",
            "--audit-out", auditPath,
            "--non-interactive"
        ]);

        Assert.Equal(CliExitCodes.Success, quietExit);
        Assert.DoesNotContain("[metrics]", quietOut);
        Assert.True(File.Exists(auditPath));

        using var doc = JsonDocument.Parse(File.ReadAllText(auditPath));
        var root = doc.RootElement;
        AssertSchemaCompliantAuditManifest(root);
        Assert.False(root.GetProperty("usedLiveProvider").GetBoolean());
        Assert.True(root.GetProperty("offlineFallback").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("tokenUsage").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("estimatedCostUsd").ValueKind);
        Assert.Equal("succeeded", root.GetProperty("outcome").GetString());
        Assert.Equal(0, root.GetProperty("generatedArtifacts").GetArrayLength());
    }

    [Fact]
    public void ProgramExecute_FailureAndCancellationWithAuditOut_PersistRedactedAuditManifest()
    {
        // 1. Missing input runtime failure
        var missingAudit = Path.Combine(_tempRoot, "missing-error-audit.json");
        var (missingExit, _, _) = RunCli([
            "-w", _tempRoot,
            "process", "does-not-exist.txt",
            "--offline",
            "--audit-out", missingAudit,
            "--non-interactive"
        ]);
        Assert.Equal(CliExitCodes.RuntimeFailure, missingExit);
        Assert.True(File.Exists(missingAudit));
        using (var doc = JsonDocument.Parse(File.ReadAllText(missingAudit)))
        {
            AssertSchemaCompliantAuditManifest(doc.RootElement);
            Assert.Equal(CliExitCodes.RuntimeFailure, doc.RootElement.GetProperty("exitCode").GetInt32());
            Assert.Equal("failed", doc.RootElement.GetProperty("outcome").GetString());
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("errorSummary").GetString()));
        }

        // 2. Upstream API failure echoing a credential in HTTP body -> redacted in errorSummary
        const string openAiKey = "sk-proj-LeakedSecretInAudit123456";
        var upstreamAudit = Path.Combine(_tempRoot, "upstream-error-audit.json");
        using var failingHandler = new StubHttpMessageHandler(_ =>
            TestHttp.Json(JsonSerializer.Serialize(new { error = new { message = $"Invalid token {openAiKey} presented" } }), HttpStatusCode.BadRequest));
        using var failingHttp = new HttpClient(failingHandler);
        var failingOpenAi = new OpenAiGatewayClient(failingHttp);

        var (upstreamExit, _, _) = RunCli(
            [
                "-w", _tempRoot,
                "draft", "Handle Secret Redaction",
                "--provider", "openai",
                "--api-key", openAiKey,
                "--audit-out", upstreamAudit,
                "--non-interactive"
            ],
            openAi: failingOpenAi);

        Assert.Equal(CliExitCodes.RuntimeFailure, upstreamExit);
        Assert.True(File.Exists(upstreamAudit));
        var rawUpstreamJson = File.ReadAllText(upstreamAudit);
        Assert.DoesNotContain(openAiKey, rawUpstreamJson);
        using (var doc = JsonDocument.Parse(rawUpstreamJson))
        {
            AssertSchemaCompliantAuditManifest(doc.RootElement);
            Assert.Equal("failed", doc.RootElement.GetProperty("outcome").GetString());
        }

        // 3. Cooperative cancellation -> exit 130 + cancelled audit manifest
        var cancelAudit = Path.Combine(_tempRoot, "cancel-audit.json");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var (cancelExit, _, _) = RunCli(
            ["-w", _tempRoot, "draft", "Cancelled Run", "--offline", "--audit-out", cancelAudit, "--non-interactive"],
            cancellationToken: cts.Token);
        Assert.Equal(CliExitCodes.Interrupted, cancelExit);
        Assert.True(File.Exists(cancelAudit));
        using (var doc = JsonDocument.Parse(File.ReadAllText(cancelAudit)))
        {
            AssertSchemaCompliantAuditManifest(doc.RootElement);
            Assert.Equal(CliExitCodes.Interrupted, doc.RootElement.GetProperty("exitCode").GetInt32());
            Assert.Equal("cancelled", doc.RootElement.GetProperty("outcome").GetString());
        }
    }

    [Fact]
    public void ProgramExecute_DirectoryBatchWithMetricsAndAuditOut_AggregatesAllArtifactsAndStages()
    {
        var inDir = Path.Combine(_tempRoot, "smart-backlog-assistant", "in");
        Directory.CreateDirectory(inDir);
        File.WriteAllText(Path.Combine(inDir, "01-auth.txt"), "Implement PKCE OAuth2 login flow.");
        File.WriteAllText(Path.Combine(inDir, "02-cache.txt"), "Add bounded Redis cache eviction.");

        var batchAudit = Path.Combine(_tempRoot, "batch-audit.json");
        var (exitCode, stdout, _) = RunCli([
            "-w", _tempRoot,
            "process", "all",
            "--offline",
            "--json",
            "--metrics",
            "--audit-out", batchAudit,
            "--non-interactive"
        ]);

        Assert.Equal(CliExitCodes.Success, exitCode);
        Assert.Contains("[metrics] runId=", stdout);
        Assert.True(File.Exists(batchAudit));

        using var doc = JsonDocument.Parse(File.ReadAllText(batchAudit));
        var root = doc.RootElement;
        AssertSchemaCompliantAuditManifest(root);
        Assert.Equal(4, root.GetProperty("generatedArtifacts").GetArrayLength());
        Assert.True(root.GetProperty("inputCharLength").GetInt32() > 0);
        Assert.Contains(
            root.GetProperty("stages").EnumerateArray(),
            s => s.GetProperty("stage").GetString() == "Collect");
        Assert.Contains(
            root.GetProperty("stages").EnumerateArray(),
            s => s.GetProperty("stage").GetString() == "FormatSave");
    }

    private static void AssertSchemaCompliantAuditManifest(JsonElement root)
    {
        string[] requiredProperties =
        [
            "schemaVersion",
            "runId",
            "timestampUtc",
            "buildVersion",
            "provider",
            "model",
            "promptSource",
            "promptHash",
            "promptCharLength",
            "inputCharLength",
            "usedLiveProvider",
            "offlineFallback",
            "latencySamplingPolicy",
            "stages",
            "tokenUsage",
            "estimatedCostUsd",
            "costEstimateBasis",
            "generatedArtifacts",
            "exitCode",
            "outcome",
            "errorSummary"
        ];

        foreach (var prop in requiredProperties)
        {
            Assert.True(root.TryGetProperty(prop, out _), $"Missing required manifest property '{prop}'.");
        }

        Assert.Matches(@"^[0-9]+\.[0-9]+\.[0-9]+$", root.GetProperty("schemaVersion").GetString()!);
        Assert.True(root.GetProperty("runId").GetString()!.Length >= 8);
        Assert.Matches(@"^[a-f0-9]{64}$", root.GetProperty("promptHash").GetString()!);
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("promptSource").GetString()));
        Assert.Equal(RunAuditManifest.DefaultLatencySamplingPolicy, root.GetProperty("latencySamplingPolicy").GetString());
        Assert.True(root.GetProperty("stages").GetArrayLength() >= 1);
    }
}
