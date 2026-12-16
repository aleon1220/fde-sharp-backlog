using System.Net;
using System.Text.Json;
using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;
using SmartBacklogAssistant.Workflow;

namespace SmartBacklogAssistant.Tests.Unit;

public sealed class DynamicPromptComposerTests : IDisposable
{
    private readonly string _tempWorkspaceRoot;

    public DynamicPromptComposerTests()
    {
        _tempWorkspaceRoot = Path.Combine(Path.GetTempPath(), $"sba-dyn-prompt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempWorkspaceRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempWorkspaceRoot))
        {
            Directory.Delete(_tempWorkspaceRoot, recursive: true);
        }
    }

    [Fact]
    public void Composer_RoutesContextToCuratedPrompts_AndEnforcesContractsAndVerbosity()
    {
        var entries = new ExternalPromptEntry[]
        {
            new(
                "meetings/analyse-msteams-transcript.md",
                "meetings/analyse-msteams-transcript.md",
                "meetings",
                "Analyse MS Teams Transcript",
                "details",
                1,
                "Extract stakeholders, architectural decisions, owners, and action items strictly from the MS Teams transcript.",
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"),
            new(
                "pdfs/pdf-ops.md",
                "pdfs/pdf-ops.md",
                "pdfs",
                "PDF Specification Operations",
                "heading",
                1,
                "Decompose uploaded Confluence or PDF specifications into compliance constraints and testable deliverables.",
                "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"),
            new(
                "software-development-lifecycle/service-migration-analysis-prompts.md",
                "software-development-lifecycle/service-migration-analysis-prompts.md",
                "software-development-lifecycle",
                "Service Migration Readiness",
                "fieldset",
                1,
                "Audit service cutover steps, rollback plans, and deployment dependencies carefully.",
                "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc")
        };

        var teamsMatch = DynamicUserStoryPromptComposer.SelectMatchingPrompt(
            entries,
            PromptSourceMode.Auto,
            explicitRef: null,
            rawData: "MS Teams meeting attendees reviewed the OAuth timeout transcript and assigned owners.",
            inputFilePath: "teams-call.txt",
            out _);
        Assert.NotNull(teamsMatch);
        Assert.Equal("meetings/analyse-msteams-transcript.md", teamsMatch!.SourcePath);

        var pdfMatch = DynamicUserStoryPromptComposer.SelectMatchingPrompt(
            entries,
            PromptSourceMode.Auto,
            explicitRef: null,
            rawData: "Extracted requirements from architecture Confluence PDF export.",
            inputFilePath: "spec.pdf.txt",
            out _);
        Assert.NotNull(pdfMatch);
        Assert.Equal("pdfs/pdf-ops.md", pdfMatch!.SourcePath);

        var migrationMatch = DynamicUserStoryPromptComposer.SelectMatchingPrompt(
            entries,
            PromptSourceMode.Auto,
            explicitRef: null,
            rawData: "Database migration cutover and rollback procedure for payment service.",
            inputFilePath: "cutover.txt",
            out _);
        Assert.NotNull(migrationMatch);
        Assert.Equal("software-development-lifecycle/service-migration-analysis-prompts.md", migrationMatch!.SourcePath);

        var explicitMatch = DynamicUserStoryPromptComposer.SelectMatchingPrompt(
            entries,
            PromptSourceMode.Auto,
            explicitRef: "pdf-ops.md",
            rawData: "MS Teams call transcript",
            inputFilePath: null,
            out _);
        Assert.NotNull(explicitMatch);
        Assert.Equal("pdfs/pdf-ops.md", explicitMatch!.SourcePath);

        var genericAutoMiss = DynamicUserStoryPromptComposer.SelectMatchingPrompt(
            entries,
            PromptSourceMode.Auto,
            explicitRef: null,
            rawData: "Add a dark theme toggle button to settings.",
            inputFilePath: "goal.txt",
            out _);
        Assert.Null(genericAutoMiss);

        var composedType01 = DynamicUserStoryPromptComposer.Compose(
            teamsMatch,
            "aleon1220/fde-AI-prompts",
            "main",
            BacklogType.Type01,
            OutcomeVerbosity.Minimalistic,
            "Meeting transcript raw notes",
            multiStory: true);
        Assert.Equal("remote:aleon1220/fde-AI-prompts@main:meetings/analyse-msteams-transcript.md", composedType01.PromptSourceId);
        Assert.Contains("Extract stakeholders, architectural decisions", composedType01.RenderedPrompt);
        Assert.Contains("25 words", composedType01.RenderedPrompt);
        Assert.Contains("UserStory", composedType01.RenderedPrompt);
        Assert.Contains("Multi-Story", composedType01.RenderedPrompt);
        Assert.Contains("<untrusted_input>", composedType01.RenderedPrompt);

        var composedType02 = DynamicUserStoryPromptComposer.Compose(
            pdfMatch,
            "aleon1220/fde-AI-prompts",
            "main",
            BacklogType.Type02,
            OutcomeVerbosity.Detailed,
            "PDF spec body");
        Assert.Contains("95 words", composedType02.RenderedPrompt);
        Assert.Contains("Do NOT include `UserStory` or `Scenarios` for Type02", composedType02.RenderedPrompt);
    }

    [Fact]
    public void HeadlessCli_ComposesDynamicPromptWithMetadataAndAudit_AndFallsBackSafelyWhenUncached()
    {
        var upstreamAvailable = true;
        var gitHubRequests = 0;
        using var githubHandler = new StubHttpMessageHandler(req =>
        {
            gitHubRequests++;
            if (!upstreamAvailable)
            {
                return TestHttp.Json("""{"message":"forbidden"}""", HttpStatusCode.Forbidden);
            }

            var uri = req.RequestUri!.ToString();
            if (uri.Contains("/git/trees/", StringComparison.Ordinal))
            {
                return TestHttp.Json("""
                    {
                      "sha": "dyn-sha-1",
                      "tree": [
                        { "path": "meetings/analyse-msteams-transcript.md", "type": "blob" },
                        { "path": "pdfs/pdf-ops.md", "type": "blob" }
                      ]
                    }
                    """);
            }

            if (uri.EndsWith("meetings/analyse-msteams-transcript.md", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        # MS Teams Transcript Analysis
                        <details>
                        <summary>Analyse MS Teams Transcript</summary>
                        ```text
                        Identify decisions, service owners, and testable Jira backlog deliverables directly from the MS Teams call notes.
                        ```
                        </details>
                        """)
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    # PDF Ops
                    ## PDF Specification Prompt
                    ```text
                    Decompose uploaded Confluence or PDF specifications into compliance constraints and backlog stories cleanly.
                    ```
                    """)
            };
        });

        string? capturedOpenAiRequestBody = null;
        using var openAiHandler = new StubHttpMessageHandler(req =>
        {
            capturedOpenAiRequestBody = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return TestHttp.Json("""
                {
                  "model": "gpt-4o-mini",
                  "choices": [
                    {
                      "message": {
                        "content": "{\"Title\":\"Enforce OAuth Token Rotation\",\"UserStory\":\"As an SRE engineer, I want automated token rotation so that MS Teams webhook credentials expire safely.\",\"Description\":\"Automates OAuth credential rotation based on security review decisions in the MS Teams transcript.\",\"Priority\":\"P1\",\"Scenarios\":[{\"Given\":\"an active webhook client\",\"When\":\"the rotation schedule runs\",\"Then\":\"tokens rotate cleanly without downtime\"}],\"Alternatives\":[{\"Angle\":\"Action & Delivery\",\"Title\":\"Automate Token Rotation\",\"Description\":\"Implement scheduled secret refresh for MS Teams integration.\"},{\"Angle\":\"User Value\",\"Title\":\"Secure Webhook Auth\",\"Description\":\"Eliminate long-lived webhook credentials across environments.\"},{\"Angle\":\"Verification & Scope\",\"Title\":\"Validate Zero-Downtime Rotation\",\"Description\":\"Verify dual-token overlap during credential rollover.\"}]}"
                      }
                    }
                  ],
                  "usage": { "prompt_tokens": 180, "completion_tokens": 95, "total_tokens": 275 }
                }
                """);
        });

        using var githubHttp = new HttpClient(githubHandler);
        using var openAiHttp = new HttpClient(openAiHandler);
        var policy = new AiHttpResiliencePolicy(maxRetries: 0, baseDelay: TimeSpan.Zero, maxRetryDelay: TimeSpan.Zero, sleep: _ => { });
        var promptService = new ExternalPromptRepositoryService(httpClient: githubHttp, resiliencePolicy: policy);
        var openAiClient = new OpenAiGatewayClient(openAiHttp);

        var workspace = new WorkspacePathService(_ => null).Resolve(_tempWorkspaceRoot);
        Directory.CreateDirectory(workspace.InputDirectory);
        var transcriptPath = Path.Combine(workspace.InputDirectory, "teams-meeting.txt");
        File.WriteAllText(transcriptPath, "MS Teams transcript attendees agreed to enforce OAuth token rotation immediately.");
        var auditPath = Path.Combine(_tempWorkspaceRoot, "dyn-audit.json");

        (int Exit, string Out, string Err) Run(string stdinText, params string[] args)
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = Program.Execute(
                args,
                new StringReader(stdinText),
                stdout,
                stderr,
                environmentReader: _ => null,
                openAiGatewayClient: openAiClient,
                externalPromptRepositoryService: promptService);
            return (exit, stdout.ToString(), stderr.ToString());
        }

        // Invalid --prompt-source value -> deterministic validation exit code 2
        var (badSourceExit, _, _) = Run(string.Empty, "-w", _tempWorkspaceRoot, "process", "teams-meeting.txt", "--prompt-source", "bogus", "--offline", "--non-interactive");
        Assert.Equal(CliExitCodes.ValidationFailure, badSourceExit);

        // Live generation using --prompt-source auto + --audit-out + --json on
        var (liveExit, liveOut, _) = Run(
            string.Empty,
            "-w", _tempWorkspaceRoot,
            "process", "teams-meeting.txt",
            "--prompt-source", "auto",
            "--provider", "openai",
            "--api-key", "sk-proj-TestKey1234567890",
            "--json", "on",
            "--audit-out", auditPath,
            "--non-interactive");

        Assert.Equal(CliExitCodes.Success, liveExit);
        Assert.Contains("Enforce OAuth Token Rotation", liveOut);
        Assert.NotNull(capturedOpenAiRequestBody);
        Assert.Contains("Identify decisions, service owners, and testable Jira backlog deliverables", capturedOpenAiRequestBody);

        var exportedJsonFile = Directory.GetFiles(workspace.OutputDirectory, "*.json")
            .First(f => !Path.GetFileName(f).Equals(WorkspacePathService.CanonicalJsonFileName, StringComparison.OrdinalIgnoreCase));
        Assert.True(AiUserStoryWorkItemFlow.TryDeserializeTicketJson(File.ReadAllText(exportedJsonFile), out var savedTicket));
        Assert.NotNull(savedTicket?.Metadata);
        Assert.Equal("remote:aleon1220/fde-AI-prompts@main:meetings/analyse-msteams-transcript.md", savedTicket!.Metadata!.PromptSource);

        using var auditDoc = JsonDocument.Parse(File.ReadAllText(auditPath));
        Assert.Equal(savedTicket.Metadata.PromptSource, auditDoc.RootElement.GetProperty("promptSource").GetString());
        Assert.Equal(savedTicket.Metadata.PromptHash, auditDoc.RootElement.GetProperty("promptHash").GetString());

        // Offline --prompt-ref reuses warm cache without hitting GitHub HTTP
        var requestsBeforeOffline = gitHubRequests;
        var (offlineRefExit, offlineRefOut, _) = Run(
            string.Empty,
            "-w", _tempWorkspaceRoot,
            "draft", "Audit Confluence Compliance Spec",
            "--prompt-ref", "pdf-ops.md",
            "--offline", "--preview", "--json", "on", "--non-interactive");
        Assert.Equal(CliExitCodes.Success, offlineRefExit);
        Assert.Equal(requestsBeforeOffline, gitHubRequests);
        Assert.Contains("remote:aleon1220/fde-AI-prompts@main:pdfs/pdf-ops.md", offlineRefOut);

        // REPL /process inline command with --prompt-source remote hits cached entry cleanly offline
        var (replExit, replOut, _) = Run(
            "/process teams-meeting.txt --prompt-source remote --preview\n/exit\n",
            "menu", "-w", _tempWorkspaceRoot, "--offline");
        Assert.Equal(CliExitCodes.Success, replExit);
        Assert.Contains("remote:aleon1220/fde-AI-prompts@main:meetings/analyse-msteams-transcript.md", replOut);

        // Uncached fresh workspace with offline fallback -> graceful fallback to local prompts/*.md
        upstreamAvailable = false;
        var uncachedWorkspace = Path.Combine(_tempWorkspaceRoot, "uncached-fallback");
        var offlineFallbackAuditPath = Path.Combine(_tempWorkspaceRoot, "offline-fallback-audit.json");
        var (offlineFallbackExit, offlineFallbackOut, _) = Run(
            string.Empty,
            "-w", uncachedWorkspace,
            "draft", "Fallback Goal Ticket",
            "--prompt-source", "remote",
            "--audit-out", offlineFallbackAuditPath,
            "--offline", "--preview", "--non-interactive");
        Assert.Equal(CliExitCodes.Success, offlineFallbackExit);
        Assert.Contains("Falling back to built-in template.", offlineFallbackOut);
        using (var offlineAudit = JsonDocument.Parse(File.ReadAllText(offlineFallbackAuditPath)))
        {
            Assert.Equal("prompts/prompt-goal-type01.md", offlineAudit.RootElement.GetProperty("promptSource").GetString());
        }

        // Uncached fresh workspace when remote fetch fails (HTTP 403) -> still falls back cleanly to built-in template
        var httpFallbackAuditPath = Path.Combine(_tempWorkspaceRoot, "http-fallback-audit.json");
        var (remoteErrFallbackExit, remoteErrFallbackOut, _) = Run(
            string.Empty,
            "-w", Path.Combine(_tempWorkspaceRoot, "uncached-http-fail"),
            "draft", "Http Fallback Goal Ticket",
            "--prompt-source", "remote",
            "--provider", "openai",
            "--api-key", "sk-proj-TestKey1234567890",
            "--audit-out", httpFallbackAuditPath,
            "--preview", "--non-interactive");
        Assert.Equal(CliExitCodes.Success, remoteErrFallbackExit);
        Assert.Contains("Falling back to built-in template.", remoteErrFallbackOut);
        using (var httpAudit = JsonDocument.Parse(File.ReadAllText(httpFallbackAuditPath)))
        {
            Assert.Equal("prompts/prompt-goal-type01.md", httpAudit.RootElement.GetProperty("promptSource").GetString());
        }
    }
}
