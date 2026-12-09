using Microsoft.Extensions.Logging;
using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;
using SmartBacklogAssistant.Workflow;

namespace SmartBacklogAssistant.Tests.Integration;

public sealed class AiUserStoryWorkItemFlowTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _inputFilePath;
    private readonly string _promptFilePath;
    private readonly string _outputDir;

    public AiUserStoryWorkItemFlowTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"sba-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _inputFilePath = Path.Combine(_tempDir, "raw-notes.txt");
        _promptFilePath = Path.Combine(_tempDir, "ai-user-story-work-item-prompt.md");
        _outputDir = Path.Combine(_tempDir, "output");

        File.WriteAllText(_inputFilePath, """
            Discovery Note - Webhook Retry Policy
            Context: Outbound webhooks fail permanently on transient 503 errors.
            Requirement: As an integration developer, I want exponential backoff retries so that transient network glitches do not drop events.
            Precondition: A webhook endpoint returns HTTP 503.
            Action: The dispatcher handles the failed delivery attempt.
            Expected Outcome: The event is retried up to 5 times with exponential backoff.
            """);

        File.WriteAllText(_promptFilePath, """
            # AI User Story Work Item Prompt
            Analyze the following raw notes:
            {{RAW_DATA}}
            """);
    }

    [Fact]
    public void Execute_WhenNoGeminiKeyRegistered_PromptsForGeminiKeyInCliAndShowsRuntimeDiagnostics()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
            request.Method == HttpMethod.Get
                ? JsonResponse("""
                    {
                      "models": [{
                        "name": "models/gemini-2.5-flash",
                        "baseModelId": "gemini-2.5-flash",
                        "displayName": "Gemini 2.5 Flash",
                        "supportedGenerationMethods": ["generateContent"]
                      }]
                    }
                    """)
                : JsonResponse("""
                    {
                      "candidates": [{
                        "content": {
                          "parts": [{
                            "text": "{\"title\":\"Webhook Retry Policy\",\"description\":\"Retry transient webhook failures.\",\"userStory\":\"As an integration developer, I want retries, so that transient failures do not drop events.\",\"scenarios\":[{\"given\":\"A webhook endpoint returns HTTP 503\",\"when\":\"The delivery attempt fails\",\"then\":\"The event is retried\"}]}"
                          }]
                        }
                      }]
                    }
                    """)));

        var isolatedSecretProvider = new GeminiSecretProvider(
            environmentReader: _ => null,
            environmentWriter: (_, _) => { });

        var (ticket, consoleOutput, _) = RunWorkflow(
            new WorkflowOptions(
                InputFilePath: _inputFilePath,
                PromptFilePath: _promptFilePath,
                OutputDirectory: _outputDir,
                ModelName: "gemini-2.5-flash",
                GeminiLive: true,
                NonInteractive: false),
            stdin: "AIzaSyCliEnteredKey5566\n\n",
            secretProvider: isolatedSecretProvider,
            geminiApiClient: new GeminiApiClient(httpClient));

        Assert.Equal(BacklogType.Type01, ticket.BacklogType);
        Assert.Equal("complete", ticket.JiraStage);
        Assert.Equal("Webhook Retry Policy", ticket.Title);
        Assert.Single(ticket.AcceptanceCriteria);

        Assert.Contains("✓ Collected", consoleOutput);
        Assert.Contains("✓ Generated structured Type01 draft via Google Gemini", consoleOutput);
        Assert.Contains("https://aistudio.google.com/api-keys", consoleOutput);
        Assert.Contains("Enter your Gemini API key to proceed", consoleOutput);
        Assert.Contains("****5566", consoleOutput);
        Assert.DoesNotContain("AIzaSyCliEnteredKey5566", consoleOutput);

        var mdFiles = Directory.GetFiles(_outputDir, "*.md");
        var jsonFiles = Directory.GetFiles(_outputDir, "*.json");
        Assert.Single(mdFiles);
        Assert.Empty(jsonFiles);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-webhook-retry-policy-goal\.md$", Path.GetFileName(mdFiles[0]));
        Assert.False(File.Exists(Path.Combine(_outputDir, "jira-backlog-item.md")));
    }

    [Fact]
    public void Execute_WhenJsonFileOutIsEnabled_WritesBothMarkdownAndJsonArtifacts()
    {
        RunWorkflow(new WorkflowOptions(
            InputFilePath: _inputFilePath,
            PromptFilePath: _promptFilePath,
            ProviderInput: "gemini",
            ApiKey: "AIzaSyJsonEnabled9999",
            BacklogTypeInput: "Type01",
            OutputDirectory: _outputDir,
            NonInteractive: true,
            JsonFileOut: true));

        var mdFiles = Directory.GetFiles(_outputDir, "*.md");
        var jsonFiles = Directory.GetFiles(_outputDir, "*.json");
        Assert.Single(mdFiles);
        Assert.Single(jsonFiles);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-webhook-retry-policy-goal\.md$", Path.GetFileName(mdFiles[0]));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-webhook-retry-policy-goal\.json$", Path.GetFileName(jsonFiles[0]));
        Assert.Equal(Path.GetFileNameWithoutExtension(mdFiles[0]), Path.GetFileNameWithoutExtension(jsonFiles[0]));
        Assert.False(File.Exists(Path.Combine(_outputDir, "jira-backlog-item.md")));
    }

    [Fact]
    public void Execute_WhenGeminiKeyInjectedViaOsEnvironment_ProceedsWithoutKeyPrompt()
    {
        var envSecretProvider = new GeminiSecretProvider(
            environmentReader: name => name == GeminiSecretProvider.PrimaryEnvVar ? "AIzaSyOsEnvKey8899" : null,
            environmentWriter: (_, _) => { });

        var (ticket, consoleOutput, _) = RunWorkflow(
            new WorkflowOptions(
                InputFilePath: _inputFilePath,
                PromptFilePath: _promptFilePath,
                OutputDirectory: _outputDir,
                NonInteractive: false),
            stdin: "1\n",
            secretProvider: envSecretProvider);

        Assert.Equal(BacklogType.Type01, ticket.BacklogType);
        Assert.Contains("OS Environment Variable (GEMINI_API_KEY) [****8899]", consoleOutput);
        Assert.DoesNotContain("Enter your Gemini API key to proceed", consoleOutput);
        Assert.DoesNotContain("AIzaSyOsEnvKey8899", consoleOutput);
    }

    [Fact]
    public void Execute_InteractiveManualProviderFlow_RendersPromptAndGeneratesType01Artifacts()
    {
        var (ticket, consoleOutput, _) = RunWorkflow(
            new WorkflowOptions(
                InputFilePath: _inputFilePath,
                PromptFilePath: _promptFilePath,
                ProviderInput: "manual",
                OutputDirectory: _outputDir,
                NonInteractive: false),
            stdin: "\n");

        Assert.Equal(BacklogType.Type01, ticket.BacklogType);
        Assert.Equal("complete", ticket.JiraStage);
        Assert.Contains("Pre-Designed Prompt (Loaded from Markdown)", consoleOutput);
        Assert.Contains("run it in your desired AI model", consoleOutput);
    }

    [Fact]
    public void Execute_WithMockedClaudeProviderAndType02_GeneratesScheduleTicket()
    {
        var (ticket, consoleOutput, _) = RunWorkflow(new WorkflowOptions(
            InputFilePath: _inputFilePath,
            PromptFilePath: _promptFilePath,
            ProviderInput: "claude",
            ApiKey: "sk-ant-test9999",
            BacklogTypeInput: "Type02",
            OutputDirectory: _outputDir,
            NonInteractive: true));

        Assert.Equal(BacklogType.Type02, ticket.BacklogType);
        Assert.Equal("schedule", ticket.JiraStage);
        Assert.NotNull(ticket.Description);
        Assert.Empty(ticket.AcceptanceCriteria);

        Assert.Contains("Anthropic Claude", consoleOutput);
        Assert.Contains("****9999", consoleOutput);
    }

    [Fact]
    public void Execute_WithGeminiLive_UsesSelectedCompatibleModelAndGeneratedDraft()
    {
        var requestBody = string.Empty;
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return JsonResponse("""
                    {
                      "models": [{
                        "name": "models/gemini-3.8-flash",
                        "baseModelId": "gemini-3.8-flash",
                        "displayName": "Gemini 3.8 Flash",
                        "supportedGenerationMethods": ["generateContent"]
                      }]
                    }
                    """);
            }

            requestBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return JsonResponse("""
                {
                  "candidates": [{
                    "content": { "parts": [{ "text": "{\"title\":\"Gemini Draft\",\"description\":\"Created from Gemini\"}" }] }
                  }]
                }
                """);
        });
        using var httpClient = new HttpClient(handler);

        var (ticket, _, _) = RunWorkflow(
            new WorkflowOptions(
                InputFilePath: _inputFilePath,
                PromptFilePath: Path.Combine(TestPaths.RepositoryRoot, PromptTemplateService.Type02PromptFilePath),
                ApiKey: "AIzaSyLiveTestKey1234",
                ModelName: "gemini-3.8-flash",
                BacklogTypeInput: "Type02",
                OutputDirectory: _outputDir,
                NonInteractive: true,
                GeminiLive: true),
            geminiApiClient: new GeminiApiClient(httpClient));

        Assert.Equal(BacklogType.Type02, ticket.BacklogType);
        Assert.Equal("Gemini Draft", ticket.Title);
        Assert.Equal("Created from Gemini", ticket.Description);
        Assert.Contains("Schedule Item (Type 02)", requestBody);
        Assert.Contains("Do not add a user story", requestBody);
    }

    [Fact]
    public void Execute_WithCombinedOutput_FormatsAndSavesBothTypesFromOneExecution()
    {
        var (ticket, consoleText, _) = RunWorkflow(new WorkflowOptions(
            InputFilePath: _inputFilePath,
            PromptFilePath: _promptFilePath,
            ProviderInput: "manual",
            BacklogTypeInput: "Type01",
            OutputDirectory: _outputDir,
            NonInteractive: true,
            CombinedOutput: true));

        Assert.Equal(BacklogType.Type01, ticket.BacklogType);
        Assert.Contains("complete (Type01) + schedule (Type02)", consoleText);
        Assert.DoesNotContain("# [Jira -", consoleText);
        var mdFiles = Directory.GetFiles(_outputDir, "*.md");
        Assert.Equal(2, mdFiles.Length);
        Assert.Contains(mdFiles, f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @"^\d{4}-\d{2}-\d{2}_\d{4}-webhook-retry-policy-goal\.md$"));
        Assert.Contains(mdFiles, f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @"^\d{4}-\d{2}-\d{2}_\d{4}-webhook-retry-policy-type02-goal\.md$"));
    }

    [Fact]
    public void Execute_WithDryRunEnabled_PreviewsTicketWithoutWritingFiles()
    {
        var (ticket, consoleText, _) = RunWorkflow(new WorkflowOptions(
            InputFilePath: _inputFilePath,
            PromptFilePath: _promptFilePath,
            ProviderInput: "manual",
            BacklogTypeInput: "Type01",
            OutputDirectory: _outputDir,
            NonInteractive: true,
            DryRun: true));

        Assert.Equal(BacklogType.Type01, ticket.BacklogType);
        Assert.Contains("[Preview / Dry Run]", consoleText);
        Assert.False(Directory.Exists(_outputDir));
    }

    [Fact]
    public void Execute_WithWebSearchGrounding_InjectsSearchFindingsAndSourcesIntoGeminiDraft()
    {
        var capturedPosts = new List<string>();
        using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return JsonResponse("""
                    {
                      "models": [{
                        "name": "models/gemini-2.5-flash",
                        "baseModelId": "gemini-2.5-flash",
                        "displayName": "Gemini 2.5 Flash",
                        "supportedGenerationMethods": ["generateContent"]
                      }]
                    }
                    """);
            }

            var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            capturedPosts.Add(body);

            if (body.Contains("google_search", StringComparison.Ordinal))
            {
                return JsonResponse("""
                    {
                      "candidates": [{
                        "content": { "parts": [{ "text": "- Official Geocaching HQ 2026 hiding movie theme invites cinema-inspired caches." }] },
                        "groundingMetadata": {
                          "groundingChunks": [{ "web": { "title": "Geocaching HQ", "uri": "https://www.geocaching.com/blog/" } }]
                        }
                      }]
                    }
                    """);
            }

            if (body.Contains("Goal-to-Notes Expansion", StringComparison.Ordinal))
            {
                return JsonResponse("""
                    {
                      "candidates": [{
                        "content": {
                          "parts": [{
                            "text": "{\"enhancedTitle\":\"Verify & Document Geocaching 2026 Hiding Movie Theme Rules\",\"userStory\":\"As a cache organizer, I want to verify official 2026 movie hiding rules so that our submission qualifies for the campaign.\",\"discoverySummary\":\"**Objective:** Verify official 2026 cinema-inspired hide criteria and dates.\",\"keyChecklist\":[\"Verify Geocaching HQ blog dates\"],\"alternatives\":[{\"angle\":\"Action & Delivery\",\"title\":\"Verify & Document 2026 Movie Theme\",\"description\":\"Audit official campaign guidelines and dates.\"},{\"angle\":\"User Value / Story\",\"title\":\"Guide Hiders on 2026 Movie Theme\",\"description\":\"Help cache owners craft qualifying themed submissions.\"},{\"angle\":\"Verification & Scope\",\"title\":\"Confirm 2026 Movie Souvenir Criteria\",\"description\":\"Review eligibility dates and rule constraints.\"}]}"
                          }]
                        }
                      }]
                    }
                    """);
            }

            return JsonResponse("""
                {
                  "candidates": [{
                    "content": {
                      "parts": [{
                        "text": "{\"title\":\"Verify Geocaching 2026 Hiding Movie Theme Campaign\",\"description\":\"Objective: Confirm official 2026 cinema-inspired hide criteria.\\nChecklist:\\n- Verify Geocaching HQ blog dates\",\"alternatives\":[{\"angle\":\"Action & Delivery\",\"title\":\"Verify & Document 2026 Movie Theme\",\"description\":\"Audit official campaign guidelines and dates.\"},{\"angle\":\"User Value / Story\",\"title\":\"Guide Hiders on 2026 Movie Theme\",\"description\":\"Help cache owners craft qualifying themed submissions.\"},{\"angle\":\"Verification & Scope\",\"title\":\"Confirm 2026 Movie Souvenir Criteria\",\"description\":\"Review eligibility dates and rule constraints.\"}]}"
                      }]
                    }
                  }]
                }
                """);
        }));

        var (ticket, consoleText, _) = RunWorkflow(
            new WorkflowOptions(
                InputFilePath: _tempDir,
                PromptFilePath: Path.Combine(TestPaths.RepositoryRoot, PromptTemplateService.DefaultPromptFilePath),
                ApiKey: "AIzaSyLiveSearchTest1234",
                ModelName: "gemini-2.5-flash",
                BacklogTypeInput: "Type02",
                GoalTitle: "check Geocaching 2026 hiding movie theme",
                GoalContext: "Verify hiding criteria and dates",
                WebSearchGrounding: true,
                OutputDirectory: _outputDir,
                NonInteractive: true,
                GeminiLive: true),
            geminiApiClient: new GeminiApiClient(httpClient));

        Assert.Equal(3, capturedPosts.Count);
        Assert.Contains("google_search", capturedPosts[0]);
        Assert.Contains("Goal-to-Notes Expansion", capturedPosts[1]);
        Assert.Contains("Web Research Findings:", capturedPosts[1]);
        Assert.Contains("Synthesized Goal Brief (Goal Expansion):", capturedPosts[2]);
        Assert.Contains("Web Research Findings:", capturedPosts[2]);
        Assert.Contains("cinema-inspired caches", capturedPosts[2]);
        Assert.Contains("https://www.geocaching.com/blog/", capturedPosts[2]);
        Assert.Contains("Goal: check Geocaching 2026 hiding movie theme", capturedPosts[2]);
        Assert.Contains("Context: Verify hiding criteria and dates", capturedPosts[2]);

        Assert.Equal("Verify Geocaching 2026 Hiding Movie Theme Campaign", ticket.Title);
        Assert.Contains("cinema-inspired hide criteria", ticket.Description);
        Assert.Equal(3, ticket.Alternatives?.Count);
        Assert.DoesNotContain("│ Alternatives", consoleText);
        Assert.DoesNotContain("│ User Story", consoleText);
        Assert.Contains("web research from 1 source(s)", consoleText);
    }

    [Fact]
    public void Execute_WhenWebSearchGroundingReturnsHttp400_LogsWarningAndCompletesDraft()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return JsonResponse("""
                    {
                      "models": [{
                        "name": "models/gemini-2.5-flash",
                        "baseModelId": "gemini-2.5-flash",
                        "displayName": "Gemini 2.5 Flash",
                        "supportedGenerationMethods": ["generateContent"]
                      }]
                    }
                    """);
            }

            var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            if (body.Contains("google_search", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
                {
                    ReasonPhrase = "Bad Request",
                    Content = new StringContent("""{"error":"Search grounding unavailable"}""", System.Text.Encoding.UTF8, "application/json")
                };
            }

            if (body.Contains("Goal-to-Notes Expansion", StringComparison.Ordinal))
            {
                return JsonResponse("""
                    {
                      "candidates": [{
                        "content": { "parts": [{ "text": "{\"enhancedTitle\":\"Verify Theme Draft\",\"userStory\":\"As a PM, I want to verify theme rules so that requirements are clear.\",\"discoverySummary\":\"**Objective:** Verify theme criteria.\",\"keyChecklist\":[\"Check announcement\"],\"alternatives\":[{\"angle\":\"Action & Delivery\",\"title\":\"Verify Theme Draft\",\"description\":\"Confirm rules.\"},{\"angle\":\"User Value / Story\",\"title\":\"Support Theme Participation\",\"description\":\"Clarify user criteria.\"},{\"angle\":\"Verification & Scope\",\"title\":\"Audit Theme Dates\",\"description\":\"Verify campaign timeline.\"}]}" }] }
                      }]
                    }
                    """);
            }

            return JsonResponse("""
                {
                  "candidates": [{
                    "content": { "parts": [{ "text": "{\"title\":\"Verify Theme Draft\",\"description\":\"Standard fallback description without web grounding.\"}" }] }
                  }]
                }
                """);
        }));

        var (ticket, consoleText, _) = RunWorkflow(
            new WorkflowOptions(
                InputFilePath: _tempDir,
                PromptFilePath: Path.Combine(TestPaths.RepositoryRoot, PromptTemplateService.DefaultPromptFilePath),
                ApiKey: "AIzaSyLiveSearchWarn1234",
                ModelName: "gemini-2.5-flash",
                BacklogTypeInput: "Type02",
                GoalTitle: "check Geocaching 2026 hiding movie theme",
                WebSearchGrounding: true,
                OutputDirectory: _outputDir,
                NonInteractive: true,
                GeminiLive: true),
            geminiApiClient: new GeminiApiClient(httpClient));

        Assert.Equal("Verify Theme Draft", ticket.Title);
        Assert.Contains("Google Search grounding skipped (HTTP 400 (Bad Request))", consoleText);
    }

    [Fact]
    public void Execute_BareType02GoalOffline_CreativelySynthesizesUserStoryDescriptionAndThreeAlternatives()
    {
        var (ticket, consoleText, _) = RunWorkflow(new WorkflowOptions(
            InputFilePath: _tempDir,
            PromptFilePath: _promptFilePath,
            BacklogTypeInput: "Type02",
            GoalTitle: "check Geocaching 2026 hiding movie theme",
            DryRun: true,
            NonInteractive: true,
            GeminiLive: false));

        Assert.Equal(BacklogType.Type02, ticket.BacklogType);
        Assert.Equal("Check Geocaching 2026 hiding movie theme", ticket.Title);
        Assert.NotNull(ticket.Description);
        Assert.Contains("**Objective:**", ticket.Description);
        Assert.Contains("## Suggested Actions", ticket.Description);
        Assert.Contains("* Gather official rules", ticket.Description);
        Assert.True(DescriptionFormatter.CountWords(ticket.Description) <= DescriptionFormatter.MaxDescriptionWords);
        Assert.DoesNotContain("Not specified in discovery notes", ticket.Description);
        Assert.Equal(3, ticket.Alternatives?.Count);
        Assert.Contains("## Title & Description Alternatives", ticket.FormattedMarkdown);

        Assert.Contains("Smart Backlog Assistant — Markdown Outcome", consoleText);
        Assert.DoesNotContain("User Story", consoleText);
        Assert.DoesNotContain("Acceptance", consoleText);
        Assert.DoesNotContain("# [Jira -", consoleText);
        Assert.Contains("Objective:", consoleText);
        Assert.DoesNotContain("**Objective:**", consoleText);
        Assert.DoesNotContain("│ Alternatives", consoleText);
        Assert.Contains("--alternatives", consoleText);
        Assert.Contains("┌", consoleText);
        Assert.Contains("└", consoleText);
    }

    [Fact]
    public void Execute_WithVerboseFlagEnabled_RoutesRuntimeBannerAndWordBudgetTelemetryToStderrKeepingStdoutClean()
    {
        using var error = new StringWriter();
        using var loggerFactory = new StderrLoggerFactory(
            error,
            minimumLevel: Microsoft.Extensions.Logging.LogLevel.Debug,
            outputFormat: LogOutputFormat.Text,
            enableColor: false);

        var (_, stdoutText, _) = RunWorkflow(
            new WorkflowOptions(
                InputFilePath: _inputFilePath,
                PromptFilePath: _promptFilePath,
                BacklogTypeInput: "Type01",
                DryRun: true,
                NonInteractive: true,
                GeminiLive: false,
                Verbose: true),
            loggerFactory: loggerFactory);

        var stderrText = error.ToString();
        Assert.Contains("OS Running", stderrText);
        Assert.Contains("Build Info", stderrText);
        Assert.Contains("Description word budget:", stderrText);
        Assert.Contains("/57 words", stderrText);
        Assert.DoesNotContain("OS Running", stdoutText);
        Assert.DoesNotContain("Description word budget:", stdoutText);
    }

    [Fact]
    public void Execute_WithTraceLoggingAndGeminiLive_EmitsHttpAndPipelineTraceOnStderrWithoutLeakingApiKey()
    {
        const string secretKey = "AIzaSyWorkflowTraceSecret7788";
        using var error = new StringWriter();
        using var loggerFactory = new StderrLoggerFactory(
            error,
            minimumLevel: Microsoft.Extensions.Logging.LogLevel.Trace,
            outputFormat: LogOutputFormat.Text,
            enableColor: false);

        using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
            request.Method == HttpMethod.Get
                ? JsonResponse("""
                    {
                      "models": [{
                        "name": "models/gemini-2.5-flash",
                        "baseModelId": "gemini-2.5-flash",
                        "displayName": "Gemini 2.5 Flash",
                        "supportedGenerationMethods": ["generateContent"]
                      }]
                    }
                    """)
                : JsonResponse("""
                    {
                      "candidates": [{
                        "content": {
                          "parts": [{
                            "text": "{\"title\":\"Trace Logged Ticket\",\"description\":\"Validate trace telemetry.\",\"userStory\":\"As an SRE, I want trace logs on stderr so that stdout stays clean.\",\"scenarios\":[{\"given\":\"Trace logging is enabled\",\"when\":\"Workflow runs\",\"then\":\"Secrets are masked\"}]}"
                          }]
                        }
                      }]
                    }
                    """)));

        var (_, stdoutText, _) = RunWorkflow(
            new WorkflowOptions(
                InputFilePath: _inputFilePath,
                PromptFilePath: _promptFilePath,
                ApiKey: secretKey,
                ModelName: "gemini-2.5-flash",
                BacklogTypeInput: "Type01",
                DryRun: true,
                NonInteractive: true,
                GeminiLive: true),
            geminiApiClient: new GeminiApiClient(httpClient, loggerFactory.CreateLogger<GeminiApiClient>()),
            loggerFactory: loggerFactory);

        var stderrText = error.ToString();
        Assert.Contains(" TRC]", stderrText);
        Assert.Contains("Gemini HTTP", stderrText);
        Assert.Contains("****7788", stderrText);
        Assert.DoesNotContain(secretKey, stderrText);
        Assert.DoesNotContain(secretKey, stdoutText);
        Assert.DoesNotContain(" TRC]", stdoutText);
    }

    [Fact]
    public void Execute_OpenAiGateway_LiveInvalidUrlAndInteractiveFallback_BehavesDeterministically()
    {
        var secretKey = "sk-workflow-live-secret-3141";
        var redactor = new SecretRedactor();
        redactor.RegisterSecret(secretKey);
        using var stderr = new StringWriter();
        using var loggerFactory = new StderrLoggerFactory(
            stderr,
            Microsoft.Extensions.Logging.LogLevel.Trace,
            LogOutputFormat.Text,
            secretRedactor: redactor,
            enableColor: false);

        var httpCalls = 0;
        var handler = new StubHttpMessageHandler(request =>
        {
            httpCalls++;
            if (request.RequestUri!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal))
            {
                return JsonResponse("""{"object":"list","data":[{"id":"gpt-4o","owned_by":"openai"},{"id":"tts-1","owned_by":"openai"}]}""");
            }

            return JsonResponse("""
                {
                  "choices": [
                    {
                      "message": {
                        "content": "{\"title\":\"Workflow OpenAI Story\",\"description\":\"**Objective:** Live gateway generation succeeded.\",\"userStory\":\"As a user, I want live OpenAI Gateway synthesis.\",\"scenarios\":[{\"given\":\"Valid key\",\"when\":\"workflow runs\",\"then\":\"ticket is produced\"}]}"
                      }
                    }
                  ]
                }
                """);
        });

        var openAiClient = new OpenAiGatewayClient(new HttpClient(handler), loggerFactory.CreateLogger<OpenAiGatewayClient>());
        var env = new Dictionary<string, string?>
        {
            [OpenAiGatewayClient.ApiKeyEnvVar] = secretKey
        };
        var providerOrchestrator = new AiProviderOrchestrator(
            environmentReader: key => env.TryGetValue(key, out var val) ? val : null,
            loggerFactory: loggerFactory,
            openAiGatewayClient: openAiClient);

        // 1. Live Type01 execution with custom gateway URL
        var (liveTicket, liveOut, liveWorkflow) = RunWorkflow(
            new WorkflowOptions(
                InputFilePath: _inputFilePath,
                PromptFilePath: _promptFilePath,
                ProviderInput: "openai",
                BacklogTypeInput: "Type01",
                DryRun: true,
                NonInteractive: true,
                GeminiLive: true,
                OpenAiBaseUrl: "https://gateway.internal/v1"),
            loggerFactory: loggerFactory,
            providerOrchestrator: providerOrchestrator);

        Assert.Equal("Workflow OpenAI Story", liveTicket.Title);
        Assert.Equal(AiProviderType.OpenAiGateway, liveWorkflow.LastOutcome?.ProviderUsed);
        Assert.Contains("https://gateway.internal/v1/chat/completions", stderr.ToString());
        Assert.DoesNotContain(secretKey, stderr.ToString());
        Assert.DoesNotContain(secretKey, liveOut);

        // 2. Live /models catalog discovery via workflow
        var catalog = liveWorkflow.ListOpenAiModelCatalog(
            apiKey: secretKey,
            explicitBaseUrl: "https://gateway.internal/v1");
        Assert.Single(catalog.SupportedModels);
        Assert.Equal("gpt-4o", catalog.SupportedModels[0].ModelId);
        Assert.True(catalog.UnsupportedModelCapabilities.ContainsKey("tts-1"));

        // 3. Invalid gateway URL fails immediately without prompting for API key interactively
        var offlineOrchestrator = new AiProviderOrchestrator(
            environmentReader: _ => null,
            openAiGatewayClient: openAiClient);
        Assert.Throws<InvalidOperationException>(() =>
            RunWorkflow(
                new WorkflowOptions(
                    InputFilePath: _inputFilePath,
                    PromptFilePath: _promptFilePath,
                    ProviderInput: "openai",
                    BacklogTypeInput: "Type02",
                    DryRun: true,
                    NonInteractive: false,
                    GeminiLive: true,
                    OpenAiBaseUrl: "not-a-valid-url"),
                providerOrchestrator: offlineOrchestrator));

        // 4. Missing API key in interactive mode prompts for key -> Enter falls back deterministically
        var callsBeforePrompt = httpCalls;
        var (fallbackTicket, promptOut, fallbackWorkflow) = RunWorkflow(
            new WorkflowOptions(
                InputFilePath: _inputFilePath,
                PromptFilePath: _promptFilePath,
                ProviderInput: "openai",
                BacklogTypeInput: "Type02",
                DryRun: true,
                NonInteractive: false,
                GeminiLive: true),
            stdin: "\n",
            providerOrchestrator: offlineOrchestrator);

        Assert.Equal(callsBeforePrompt, httpCalls);
        Assert.Contains("Enter OpenAI Gateway API key", promptOut);
        Assert.False(string.IsNullOrWhiteSpace(fallbackTicket.Title));
        Assert.Equal(AiProviderType.OpenAiGateway, fallbackWorkflow.LastOutcome?.ProviderUsed);
    }

    [Fact]
    public void Execute_WhenOpenAiGatewayInteractivePromptWithKey_MasksKeystrokesAndConfirmsWithMaskedKey()
    {
        var secret = "sk-testkey-8888";
        var handler = new StubHttpMessageHandler(_ => JsonResponse("""
            {
              "choices": [
                {
                  "message": {
                    "content": "{\"title\":\"Workflow OpenAI Masked Story\",\"description\":\"**Objective:** Live gateway generation succeeded.\",\"userStory\":\"As a user, I want masked keystroke entry.\",\"scenarios\":[{\"given\":\"TTY entry\",\"when\":\"typing secret\",\"then\":\"masked with asterisks\"}]}"
                  }
                }
              ]
            }
            """));

        var openAiClient = new OpenAiGatewayClient(new HttpClient(handler));
        var providerOrchestrator = new AiProviderOrchestrator(
            environmentReader: _ => null,
            openAiGatewayClient: openAiClient);

        var (ticket, consoleOutput, workflow) = RunWorkflow(
            new WorkflowOptions(
                InputFilePath: _inputFilePath,
                PromptFilePath: _promptFilePath,
                ProviderInput: "openai",
                BacklogTypeInput: "Type02",
                DryRun: true,
                NonInteractive: false,
                GeminiLive: true),
            secretProvider: CreateMaskedSecretProvider(secret),
            providerOrchestrator: providerOrchestrator);

        Assert.Equal(secret, workflow.LastResolvedApiKey);
        Assert.Contains("Enter OpenAI Gateway API key", consoleOutput);
        Assert.Contains(new string('*', secret.Length), consoleOutput);
        Assert.Contains("****8888", consoleOutput);
        Assert.DoesNotContain(secret, consoleOutput);
    }

    [Fact]
    public void Execute_WhenGenericProviderInteractivePromptWithKey_MasksKeystrokesAndConfirmsWithMaskedKey()
    {
        var secret = "azure-secret-4444";
        var (_, consoleOutput, workflow) = RunWorkflow(
            new WorkflowOptions(
                InputFilePath: _inputFilePath,
                PromptFilePath: _promptFilePath,
                ProviderInput: "azure",
                BacklogTypeInput: "Type02",
                DryRun: true,
                NonInteractive: false),
            secretProvider: CreateMaskedSecretProvider(secret),
            providerOrchestrator: new AiProviderOrchestrator(environmentReader: _ => null));

        Assert.Equal(secret, workflow.LastResolvedApiKey);
        Assert.Contains("Enter API key for AzureOpenAi", consoleOutput);
        Assert.Contains(new string('*', secret.Length), consoleOutput);
        Assert.Contains("****4444", consoleOutput);
        Assert.DoesNotContain(secret, consoleOutput);
    }

    private static AiUserStoryWorkItemFlow CreateWorkflow(
        GeminiSecretProvider? secretProvider = null,
        GeminiApiClient? geminiApiClient = null,
        Microsoft.Extensions.Logging.ILoggerFactory? loggerFactory = null,
        AiProviderOrchestrator? providerOrchestrator = null) =>
        new(
            new RawDataCollector(loggerFactory?.CreateLogger<RawDataCollector>()),
            new PromptTemplateService(),
            new AiModelOrchestrator(loggerFactory?.CreateLogger<AiModelOrchestrator>()),
            new JiraBacklogFormatter(),
            new RuntimeEnvironmentService(),
            secretProvider ?? new GeminiSecretProvider(
                environmentReader: _ => null,
                environmentWriter: (_, _) => { }),
            geminiApiClient,
            providerOrchestrator: providerOrchestrator,
            loggerFactory: loggerFactory);

    private static (JiraBacklogTicket Ticket, string Output, AiUserStoryWorkItemFlow Workflow) RunWorkflow(
        WorkflowOptions options,
        string stdin = "",
        GeminiSecretProvider? secretProvider = null,
        GeminiApiClient? geminiApiClient = null,
        Microsoft.Extensions.Logging.ILoggerFactory? loggerFactory = null,
        AiProviderOrchestrator? providerOrchestrator = null)
    {
        var workflow = CreateWorkflow(secretProvider, geminiApiClient, loggerFactory, providerOrchestrator);
        using var input = new StringReader(stdin);
        using var output = new StringWriter();
        var ticket = workflow.Execute(options, input, output);
        return (ticket, output.ToString(), workflow);
    }

    private static GeminiSecretProvider CreateMaskedSecretProvider(string secret)
    {
        var keyQueue = new Queue<ConsoleKeyInfo>();
        foreach (var ch in secret)
        {
            keyQueue.Enqueue(new ConsoleKeyInfo(ch, ConsoleKey.NoName, false, false, false));
        }

        keyQueue.Enqueue(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false));
        return new GeminiSecretProvider(
            environmentReader: _ => null,
            environmentWriter: (_, _) => { },
            keyReader: () => keyQueue.Dequeue(),
            isInteractive: () => true);
    }

    private static HttpResponseMessage JsonResponse(string json) => TestHttp.Json(json);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
