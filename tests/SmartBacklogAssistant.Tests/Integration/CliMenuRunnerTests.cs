using Microsoft.Extensions.Logging;
using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;
using SmartBacklogAssistant.Workflow;
using System.Net;
using System.Text;

namespace SmartBacklogAssistant.Tests.Integration;

public sealed class CliMenuRunnerTests : IDisposable
{
    private readonly string _tempWorkspaceRoot;
    private readonly string _promptFilePath;

    public CliMenuRunnerTests()
    {
        _tempWorkspaceRoot = Path.Combine(Path.GetTempPath(), $"sba-menu-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempWorkspaceRoot);

        _promptFilePath = Path.Combine(_tempWorkspaceRoot, "ai-user-story-work-item-prompt.md");
        File.WriteAllText(_promptFilePath, """
            # AI User Story Work Item Prompt
            Analyze the following raw notes:
            {{RAW_DATA}}
            """);
    }

    [Fact]
    public void Run_ProcessAllFiles_UsesInputDirectoryAndWritesToOutputDirectory()
    {
        var dirs = new WorkspacePathService(environmentReader: _ => null).Resolve(_tempWorkspaceRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        Directory.CreateDirectory(dirs.OutputDirectory);
        File.WriteAllText(Path.Combine(dirs.InputDirectory, "discovery-01.txt"), """
            Discovery Note - Automated Failover Check
            Context: Regional database failover requires manual intervention today.
            Requirement: As an SRE, I want automated health-probe failover so that regional outages recover within 60 seconds.
            Precondition: Primary database region becomes unreachable.
            Action: Health monitor detects 3 consecutive probe failures.
            Expected Outcome: Traffic routes to standby region automatically.
            """);

        // [1] Backlog Assisted Orchestrator -> [2] Process Input Files -> [1] Process All Files -> 01 -> [0] Back -> [0] Back -> [0] Exit
        var (exitCode, consoleText, _, _, _) = RunMenu("1\n2\n1\n01\n0\n0\n0\n", apiKey: "AIzaSyMenuTestKey1234");

        Assert.Equal(0, exitCode);
        var processMdFiles = Directory.GetFiles(dirs.OutputDirectory, "*.md");
        Assert.Single(processMdFiles);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-automated-failover-check-goal\.md$", Path.GetFileName(processMdFiles[0]));
        Assert.Empty(Directory.GetFiles(dirs.OutputDirectory, "*.json"));
        Assert.False(File.Exists(Path.Combine(dirs.OutputDirectory, "jira-backlog-item.md")));

        Assert.Contains("Smart Backlog Assistant", consoleText);
        Assert.Contains("SHARP BACKLOG ASSISTANT", consoleText);
        Assert.Contains("Process Input Files", consoleText);
        Assert.Contains("In: ./in (1 files)   │   Out: ./out   │   Export: .md (JSON: OFF)", consoleText);
        Assert.Contains("Automated Failover Check", consoleText);
    }

    [Fact]
    public void Run_DryRunPreviewsSelectedFileWithoutWritingArtifacts()
    {
        var dirs = new WorkspacePathService(environmentReader: _ => null).Resolve(_tempWorkspaceRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        Directory.CreateDirectory(dirs.OutputDirectory);
        File.WriteAllText(Path.Combine(dirs.InputDirectory, "preview.txt"), "Title: Preview only\nContext: Validate dry-run behavior.");

        // [2] Create / Generate Backlog -> [2] Process Input Files -> [3] Dry Run (Preview Only) -> 01 -> [0] Back -> [0] Back -> [0] Exit
        var (exitCode, text, _, _, _) = RunMenu("2\n2\n3\n01\n0\n0\n0\n", apiKey: "AIzaSyDryRunKey1234");

        Assert.Equal(0, exitCode);
        Assert.Empty(Directory.GetFiles(dirs.OutputDirectory));
        Assert.Contains("Dry Run (Preview Only)", text);
        Assert.Contains("No files written", text);
    }

    [Fact]
    public void Run_WorkspaceSettings_PersistsJsonThemeAndInspectsDiagnosticsAndExports()
    {
        var dirs = new WorkspacePathService(environmentReader: _ => null).Resolve(_tempWorkspaceRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        Directory.CreateDirectory(dirs.OutputDirectory);
        File.WriteAllText(Path.Combine(dirs.InputDirectory, "queued.txt"), "queued");
        var settingsService = new CliSettingsService();

        // [4] Workspace & Settings -> [4] Theme (uv -> kubectl) -> [3] Toggle JSON ON -> [5] Inspect Dirs -> [6] Diagnostics -> [7] View settings.json -> [0] Back
        // -> [2] Create / Generate Backlog -> [1] Draft Goal -> [1] Type01 -> Goal -> Skip details -> [A] Accept & Save -> [0] Back -> [0] Exit
        var (exitCode, consoleText, _, _, _) = RunMenu(
            "4\n4\n2\n4\n3\n3\n5\n6\n7\n0\n2\n1\n1\nEnable JSON Export Setting\n\na\n0\n0\n",
            apiKey: "AIzaSyMenuSettingsKey1234",
            settingsService: settingsService);

        Assert.Equal(0, exitCode);

        var persistedSettings = settingsService.Load(dirs);
        Assert.True(persistedSettings.JsonFileOut);
        Assert.Equal(CliThemeStyle.Kubectl, persistedSettings.Theme);
        Assert.True(File.Exists(settingsService.GetSettingsFilePath(dirs)));

        var settingsMdFiles = Directory.GetFiles(dirs.OutputDirectory, "*.md");
        var settingsJsonFiles = Directory.GetFiles(dirs.OutputDirectory, "*.json");
        Assert.Single(settingsMdFiles);
        Assert.Single(settingsJsonFiles);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-enable-json-export-setting-goal\.md$", Path.GetFileName(settingsMdFiles[0]));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-enable-json-export-setting-goal\.json$", Path.GetFileName(settingsJsonFiles[0]));
        Assert.False(File.Exists(Path.Combine(dirs.OutputDirectory, "jira-backlog-item.md")));

        Assert.Contains("Workspace & Settings", consoleText);
        Assert.Contains("Theme: agy", consoleText);
        Assert.Contains("=== CLI Theme Configuration ===", consoleText);
        Assert.Contains("CLI Theme is now uv (Astral uv Style)", consoleText);
        Assert.Contains("CLI Theme is now kubectl (Kubernetes CLI Style)", consoleText);
        Assert.Contains("Theme: kubectl", consoleText);
        Assert.Contains("JSON Export is now ON", consoleText);
        Assert.Contains("Export: .md (JSON: ON)", consoleText);
        Assert.Contains("queued.txt (6 bytes)", consoleText);
        Assert.Contains("GEMINI_API_KEY:", consoleText);
        Assert.Contains("AI Model Enabled", consoleText);
        Assert.Contains("=== Settings JSON (", consoleText);
        Assert.Contains("persisted on disk", consoleText);
        Assert.Contains("\"jsonFileOut\": true", consoleText);
    }

    [Fact]
    public void Run_BacklogOrchestrator_DraftsType01Type02AndBothOutputsWithDiagnostics()
    {
        var (exitCode, consoleText, dirs, _, _) = RunMenu(
            "1\n1\n1\nImplement OAuth2 PKCE Login\n\na\n1\n2\nMigrate Telemetry to OpenTelemetry\n\na\n1\n3\nGenerate Both OAuth2 Formats\n\na\n5\n6\n0\n0\n0\n",
            apiKey: "AIzaSyMenuKey7788");

        Assert.Equal(0, exitCode);

        var mdFiles = Directory.GetFiles(dirs.OutputDirectory, "*.md");
        Assert.Equal(4, mdFiles.Length);

        var type01MdPath = Assert.Single(mdFiles, f => Path.GetFileName(f).EndsWith("-implement-oauth2-pkce-login-goal.md", StringComparison.Ordinal));
        var type02MdPath = Assert.Single(mdFiles, f => Path.GetFileName(f).EndsWith("-migrate-telemetry-to-opentelemetry-goal.md", StringComparison.Ordinal));
        var combinedType01Path = Assert.Single(mdFiles, f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @"^\d{4}-\d{2}-\d{2}_\d{4}-generate-both-oauth2-formats-goal\.md$"));
        var combinedType02Path = Assert.Single(mdFiles, f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @"^\d{4}-\d{2}-\d{2}_\d{4}-generate-both-oauth2-formats-type02-goal\.md$"));

        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-implement-oauth2-pkce-login-goal\.md$", Path.GetFileName(type01MdPath));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-migrate-telemetry-to-opentelemetry-goal\.md$", Path.GetFileName(type02MdPath));
        Assert.True(File.Exists(combinedType01Path));
        Assert.True(File.Exists(combinedType02Path));

        var type01Content = File.ReadAllText(type01MdPath);
        Assert.Contains("# [Jira - complete (Type01)] Implement OAuth2 PKCE Login", type01Content);
        Assert.Contains("## Acceptance Criteria (Given / When / Then)", type01Content);

        var type02Content = File.ReadAllText(type02MdPath);
        Assert.Contains("# [Jira - schedule (Type02)] Migrate Telemetry to OpenTelemetry", type02Content);
        Assert.Contains("## Description", type02Content);

        Assert.Contains(@"Windows: c:\workspace\smart-backlog-assistant\in", consoleText);
        Assert.Contains("WSL    : /mnt/c/workspace/smart-backlog-assistant/in", consoleText);
    }

    [Fact]
    public void Run_DraftGoal_CallsGeminiAndUsesGeneratedResponse()
    {
        var requestMethods = new List<HttpMethod>();
        var requestBodies = new List<string>();
        using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
        {
            requestMethods.Add(request.Method);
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

            requestBodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            return JsonResponse("""
                {
                  "candidates": [{
                    "content": {
                      "parts": [{
                        "text": "{\"title\":\"Account recovery\",\"description\":\"Users can recover account access.\",\"userStory\":\"As a user, I want to recover my account, so that I can regain access.\",\"scenarios\":[{\"given\":\"I cannot sign in\",\"when\":\"I request account recovery\",\"then\":\"I can regain access\"}]}"
                      }]
                    }
                  }]
                }
                """);
        }));

        // [2] Create / Generate Backlog -> [1] Draft Goal -> [1] Type01 -> Goal -> skip details -> [n] No search -> [\n] default model -> [a] Accept & Save -> [0] Back -> [0] Exit
        var (exitCode, text, dirs, _, _) = RunMenu(
            "2\n1\n1\nImplement account recovery\n\nn\n\na\n0\n0\n",
            geminiLive: null,
            apiKey: "test-key-not-a-real-credential",
            geminiApiClient: new GeminiApiClient(httpClient));

        Assert.Equal(0, exitCode);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Post }, requestMethods);
        var generationRequest = Assert.Single(requestBodies);
        Assert.Contains("Goal: Implement account recovery", generationRequest);
        Assert.DoesNotContain("Context: Backlog goal added", generationRequest);
        Assert.Contains("✓ Generated structured Type01 draft via Google Gemini", text);
        var accountFile = Assert.Single(Directory.GetFiles(dirs.OutputDirectory, "*.md"));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-account-recovery-goal\.md$", Path.GetFileName(accountFile));
        Assert.Contains("Account recovery", File.ReadAllText(accountFile));
    }

    [Fact]
    public void Run_DraftPreview_DoesNotSaveArtifacts()
    {
        var (exitCode, text, dirs, clipboard, _) = RunMenu(
            "1\n1\n2\ncheck Geocaching 2026 hiding movie theme\n\nv\n1\nn\np\n0\n0\n");

        Assert.Equal(0, exitCode);
        Assert.Empty(Directory.GetFiles(dirs.OutputDirectory));
        Assert.Contains("=== Backlog Assisted Orchestrator ===", text);
        Assert.Contains("Outcome Verbosity: [1/min] Minimalistic (<=25w)", text);
        Assert.Contains("✓ Outcome verbosity set to Minimalistic (<=25w).", text);
        Assert.Contains("✓ Copied Simple Unformatted Text to clipboard", text);
        Assert.Contains("[Preview] Type02 item 'Check Geocaching 2026 hiding movie theme' generated. No files written.", text);
        Assert.DoesNotContain("Not specified in discovery notes", text);

        var simpleLines = Assert.Single(clipboard.CopiedPayloads).Replace("\r\n", "\n").Split('\n');
        Assert.Equal("Check Geocaching 2026 hiding movie theme", simpleLines[0]);
        Assert.Equal("---", simpleLines[1]);
        Assert.Contains("Objective:", simpleLines[2]);
    }

    [Fact]
    public void Run_DisablingLiveGeminiPersistsAndSkipsApiForNextInteractiveDraft()
    {
        var apiRequestCount = 0;
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
        {
            apiRequestCount++;
            return JsonResponse("{}");
        }));
        var settingsService = new CliSettingsService();

        var (_, settingsOut, _, _, _) = RunMenu("4\n1\n5\n0\n0\n0\n", geminiLive: null, settingsService: settingsService, geminiApiClient: new GeminiApiClient(httpClient));
        Assert.Contains("Live AI API is now OFF", settingsOut);

        var (_, output, dirs, _, _) = RunMenu("2\n1\n1\nImplement account recovery\n\na\n0\n0\n", geminiLive: null, settingsService: settingsService, geminiApiClient: new GeminiApiClient(httpClient));

        Assert.False(settingsService.Load(dirs).GeminiLive);
        Assert.Equal(0, apiRequestCount);
        Assert.Contains("✓ Generated deterministic Type01 draft", output);
        var mdFile = Assert.Single(Directory.GetFiles(dirs.OutputDirectory, "*.md"));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-implement-account-recovery-goal\.md$", Path.GetFileName(mdFile));
    }

    [Fact]
    public void Run_SlashCommandsInMainRepl_UpdateSettingsRenderStatusAndRunInlineDrafts()
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempWorkspaceRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        File.WriteAllText(Path.Combine(dirs.InputDirectory, "notes.txt"), "Title: Slash Note\nContext: Validate slash processing.");

        var (exitCode, text, _, _, settingsService) = RunMenu(
            "/help\n/status\n/theme uv\n/json on\n/provider copilot-sdk\n/live off\n/process notes.txt --dry-run\n/draft \"Inline Slash Draft\" -t 02 --preview\n/exit\n");

        Assert.Equal(0, exitCode);
        foreach (var expected in new[]
        {
            "Interactive REPL Commands & Context Mentions",
            "Smart Backlog Assistant — Workspace & AI Status",
            "CLI Theme is now uv (Astral uv Style)",
            "JSON Export is now ON",
            "Active AI Provider set to 'copilot-sdk'",
            "Export: .md (JSON: ON)",
            "Provider: copilot-sdk",
            "[Preview] Type02 item 'Inline Slash Draft' generated"
        })
        {
            Assert.Contains(expected, text);
        }
        Assert.Empty(Directory.GetFiles(dirs.OutputDirectory));

        var saved = settingsService.Load(dirs);
        Assert.Equal(SmartBacklogAssistant.Domain.CliThemeStyle.Uv, saved.Theme);
        Assert.Equal(SmartBacklogAssistant.Domain.AiProviderType.GitHubCopilot, saved.PreferredProvider);
        Assert.True(saved.JsonFileOut);
        Assert.False(saved.GeminiLive);
    }

    [Fact]
    public void Run_AtFileContextMentions_AttachContextForDraftsOrHandleMissingGracefully()
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempWorkspaceRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        File.WriteAllText(Path.Combine(dirs.InputDirectory, "discovery.txt"), """
            Context: Existing checkout takes 4 clicks.
            Requirement: As a shopper, I want 1-click checkout so that conversion increases.
            Precondition: Cart contains items.
            Action: Shopper confirms order.
            Expected Outcome: Order completes in one step.
            """);

        var (exitCode, text, _, _, _) = RunMenu(
            "@missing-file.txt\n@discovery.txt Optimize Checkout Flow --dry-run\n@\n/exit\n");

        Assert.Equal(0, exitCode);
        Assert.Contains("Could not resolve context reference(s): @missing-file.txt", text);
        Assert.Contains("✓ Attached context '@discovery.txt'", text);
        Assert.Contains("[Preview] 'Optimize Checkout Flow' generated from @context", text);
        Assert.Contains("Available @context files in", text);
        Assert.Empty(Directory.GetFiles(dirs.OutputDirectory));
    }

    [Fact]
    public void Run_DraftType02WithInlineDetailsAndSearch_RunsGroundingAndSavesVerifiedDraftWithoutExtraPrompts()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var dirs = workspaceService.Resolve(_tempWorkspaceRoot);
        var requestMethods = new List<HttpMethod>();
        var postBodies = new List<string>();
        using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
        {
            requestMethods.Add(request.Method);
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
            postBodies.Add(body);
            if (body.Contains("google_search", StringComparison.Ordinal))
            {
                return JsonResponse("""
                    {
                      "candidates": [{
                        "content": { "parts": [{ "text": "- Official 2026 Geocaching movie hiding theme covers blockbuster genres." }] },
                        "groundingMetadata": {
                          "groundingChunks": [{ "web": { "title": "Geocaching Blog", "uri": "https://www.geocaching.com/blog/" } }]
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
                        "text": "{\"title\":\"Verify Geocaching 2026 Hiding Movie Theme Rules\",\"description\":\"Objective: Confirm 2026 hiding movie theme guidelines and promo window.\\nChecklist:\\n- Verify official blog post\"}"
                      }]
                    }
                  }]
                }
                """);
        }));

        var menu = CreateMenuRunner(workspaceService, geminiApiClient: new GeminiApiClient(httpClient));
        using var input = new StringReader(
            "2\n1\n2\ncheck Geocaching 2026 hiding movie theme | Verify official HQ rules and submission dates --search\n\na\n0\n0\n");
        using var output = new StringWriter();
        var options = new WorkflowOptions(
            InputFilePath: dirs.InputDirectory,
            PromptFilePath: _promptFilePath,
            ApiKey: "test-key-inline-search",
            WorkspaceRoot: _tempWorkspaceRoot);

        var exitCode = menu.Run(options, input, output);

        Assert.Equal(0, exitCode);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Post, HttpMethod.Post }, requestMethods);
        Assert.Contains("google_search", postBodies[0]);
        Assert.Contains("Context: Verify official HQ rules and submission dates", postBodies[1]);
        Assert.Contains("Web Research Findings:", postBodies[1]);
        Assert.Contains("blockbuster genres", postBodies[1]);

        var mdFiles = Directory.GetFiles(dirs.OutputDirectory, "*.md");
        var savedPath = Assert.Single(mdFiles);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-verify-geocaching-2026-hiding-movie-goal\.md$", Path.GetFileName(savedPath));
        Assert.Contains("Confirm 2026 hiding movie theme guidelines", File.ReadAllText(savedPath));
    }

    [Fact]
    public void Run_OrchestratorDraft_SupportsSearchRefinementTypeSwitchAndAcceptSave()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var dirs = workspaceService.Resolve(_tempWorkspaceRoot);
        var postBodies = new List<string>();
        var generationCallCount = 0;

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
            postBodies.Add(body);

            if (body.Contains("google_search", StringComparison.Ordinal))
            {
                return JsonResponse("""
                    {
                      "candidates": [{
                        "content": { "parts": [{ "text": "- 2026 Geocaching hiding theme spotlights classic cinema tributes." }] },
                        "groundingMetadata": {
                          "groundingChunks": [{ "web": { "title": "Geocaching HQ", "uri": "https://www.geocaching.com/blog/" } }]
                        }
                      }]
                    }
                    """);
            }

            generationCallCount++;
            return generationCallCount switch
            {
                1 => JsonResponse("""
                    {
                      "candidates": [{
                        "content": { "parts": [{ "text": "{\"title\":\"Draft v1 Theme Check\",\"description\":\"Initial cinema theme verification.\"}" }] }
                      }]
                    }
                    """),
                2 => JsonResponse("""
                    {
                      "candidates": [{
                        "content": { "parts": [{ "text": "{\"title\":\"Refined 2026 Geocaching Movie Theme Check\",\"description\":\"Refined scope with souvenir deadline and HQ blog link.\"}" }] }
                      }]
                    }
                    """),
                _ => JsonResponse("""
                    {
                      "candidates": [{
                        "content": { "parts": [{ "text": "{\"title\":\"Refined 2026 Geocaching Movie Theme Check\",\"description\":\"Refined scope with souvenir deadline and HQ blog link.\",\"userStory\":\"As a player coordinator, I want to verify 2026 movie hiding rules so that our cache submission qualifies.\",\"scenarios\":[{\"given\":\"2026 campaign is active\",\"when\":\"A themed cache is submitted\",\"then\":\"Souvenir eligibility is confirmed\"}]}" }] }
                      }]
                    }
                    """)
            };
        }));

        var menu = CreateMenuRunner(workspaceService, geminiApiClient: new GeminiApiClient(httpClient));
        using var input = new StringReader(
            "1\n1\n" +
            "2\n" +
            "check Geocaching 2026 hiding movie theme\n" +
            "Verify 2026 movie hiding theme guidelines\n" +
            "y\n" +
            "\n" +
            "r\n" +
            "Add souvenir deadline and blog link\n" +
            "t\n1\n" +
            "t\n2\n" +
            "a\n" +
            "0\n0\n");
        using var output = new StringWriter();
        var options = new WorkflowOptions(
            InputFilePath: dirs.InputDirectory,
            PromptFilePath: _promptFilePath,
            ApiKey: "test-key-guided-wizard",
            WorkspaceRoot: _tempWorkspaceRoot);

        var exitCode = menu.Run(options, input, output);

        Assert.Equal(0, exitCode);
        Assert.Equal(4, postBodies.Count); // 1 search + 3 generation passes (initial Type02, refine, switch Type02->Type01; switch back to Type02 & Accept reuse outcome with 0 extra HTTP calls)
        Assert.Contains("google_search", postBodies[0]);
        Assert.Contains("Previous Draft:", postBodies[2]);
        Assert.Contains("Draft v1 Theme Check", postBodies[2]);
        Assert.Contains("Refinement Instructions:", postBodies[2]);
        Assert.Contains("Add souvenir deadline and blog link", postBodies[2]);
        Assert.Contains("Web Research Findings:", postBodies[2]);

        var consoleText = output.ToString();
        Assert.Contains("[4/5 Review Decision]", consoleText);
        Assert.Contains("Ready-to-add Type02 item 'Refined 2026 Geocaching Movie Theme Check' saved", consoleText);

        var refinedFiles = Directory.GetFiles(dirs.OutputDirectory, "*.md");
        var finalFile = Assert.Single(refinedFiles);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-refined-2026-geocaching-movie-theme-goal\.md$", Path.GetFileName(finalFile));
        Assert.Contains("Refined scope with souvenir deadline and HQ blog link.", File.ReadAllText(finalFile));
        Assert.Empty(Directory.GetFiles(dirs.OutputDirectory, "*-draft-v1-theme-check*"));
    }

    [Fact]
    public void Run_OrchestratorDraft_CancelAndSlashDraftDetailsHandleNoWriteAndContextCleanly()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var dirs = workspaceService.Resolve(_tempWorkspaceRoot);
        var menu = CreateMenuRunner(workspaceService);

        using var input = new StringReader(
            "1\n1\n2\nDraft to Cancel\nInitial details\n" +
            "c\n" +
            "1\n2\nStep 5 Preview Only\n\n" +
            "4\n2\n" +
            "0\n" +
            "/draft \"Slash Draft With Details\" -t 02 -d \"Verify release date & reviewer rules\" --preview\n" +
            "/exit\n");
        using var output = new StringWriter();
        var options = new WorkflowOptions(
            InputFilePath: dirs.InputDirectory,
            PromptFilePath: _promptFilePath,
            WorkspaceRoot: _tempWorkspaceRoot,
            GeminiLive: false);

        var exitCode = menu.Run(options, input, output);

        Assert.Equal(0, exitCode);
        Assert.Empty(Directory.GetFiles(dirs.OutputDirectory));
        var consoleText = output.ToString();
        Assert.Contains("Draft cancelled. No files written.", consoleText);
        Assert.Contains("[5/5 Process Completion]", consoleText);
        Assert.Contains("[Preview] Type02 item 'Step 5 Preview Only' generated. No files written.", consoleText);
        Assert.Contains("Verify release date & reviewer rules", consoleText);
        Assert.Contains("[Preview] Type02 item 'Slash Draft With Details' generated. No files written.", consoleText);
    }

    [Fact]
    public void Run_OrchestratorDraft_AdoptsAlternativeAndSavesUpdatedTicket()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var dirs = workspaceService.Resolve(_tempWorkspaceRoot);
        var menu = CreateMenuRunner(workspaceService);

        using var input = new StringReader(
            "1\n1\n" +
            "2\n" +
            "check Geocaching 2026 hiding movie theme\n" +
            "\n" +
            "3\n" +
            "2\n" +
            "a\n" +
            "0\n0\n");
        using var output = new StringWriter();
        var options = new WorkflowOptions(
            InputFilePath: dirs.InputDirectory,
            PromptFilePath: _promptFilePath,
            WorkspaceRoot: _tempWorkspaceRoot,
            GeminiLive: false);

        var exitCode = menu.Run(options, input, output);

        Assert.Equal(0, exitCode);
        var consoleText = output.ToString();
        Assert.Contains("❯ [1] Copy full outcome from table (Simple Text)", consoleText);
        Assert.Contains("[2] Select & Copy a field", consoleText);
        Assert.Contains("[3] More options", consoleText);
        Assert.Contains("[4/5 Review Decision — More Options]", consoleText);
        Assert.Contains("❯ [A] Accept & Save", consoleText);
        Assert.Contains("[1] Adopt Alternative #1", consoleText);
        Assert.Contains("✓ Adopted Alternative #2 (User Value / Story): 'Align Stakeholder Criteria for Geocaching 2026 Hiding Movie Theme'", consoleText);

        var adoptedFiles = Directory.GetFiles(dirs.OutputDirectory, "*.md");
        var savedFile = Assert.Single(adoptedFiles);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-align-stakeholder-criteria-for-goal\.md$", Path.GetFileName(savedFile));
        var content = File.ReadAllText(savedFile);
        Assert.Contains("# [Jira - schedule (Type02)] Align Stakeholder Criteria for Geocaching 2026 Hiding Movie Theme", content);
        Assert.Contains("**Objective (User Value / Story):**", content);
    }

    [Fact]
    public void Run_PreviewMenuAndOrchestratorCopy_ReadsMarkdownTableAndCopiesRawAndMarkdown()
    {
        var (exitCode, consoleText, _, clipboard, _) = RunMenu(
            "1\n1\n2\nCheck Geocaching 2026 hiding movie theme\n\nw\nm\na\n0\n" +
            "3\n\n1\n2\n0\n/preview geocaching\n/copy raw\n/exit\n");

        Assert.Equal(0, exitCode);
        Assert.Contains("=== Preview Workspace & Outcomes ===", consoleText);
        Assert.Contains("✓ Copied Raw Text outcome to clipboard", consoleText);
        Assert.Contains("✓ Copied Markdown outcome to clipboard", consoleText);
        Assert.Equal(5, clipboard.CopiedPayloads.Count);
        Assert.Contains("┌", clipboard.CopiedPayloads[0]);
        Assert.Contains("1. Gather official rules", clipboard.CopiedPayloads[0]);
        Assert.StartsWith("# [Jira - schedule (Type02)] Check Geocaching 2026 hiding movie theme", clipboard.CopiedPayloads[1]);
        Assert.DoesNotContain("┌", clipboard.CopiedPayloads[1]);
        Assert.Contains("┌", clipboard.CopiedPayloads[2]);
        Assert.Contains("1. Gather official rules", clipboard.CopiedPayloads[2]);
        Assert.StartsWith("# [Jira - schedule (Type02)] Check Geocaching 2026 hiding movie theme", clipboard.CopiedPayloads[3]);
        Assert.Contains("┌", clipboard.CopiedPayloads[4]);
    }

    [Fact]
    public void Run_MainMenuQuickShortcuts_NavigateToOrchestratorGeneratePreviewCopyAndHelp()
    {
        var (exitCode, text, dirs, clipboard, _) = RunMenu(
            "?\nw\n1\n2\nSimplify CLI menu\n\na\n0\ng\n0\nv\n\n0\nc\n1\n0\nq\n");

        Assert.Equal(0, exitCode);
        Assert.Contains("Tip: ↑/↓ + Enter or [0-4] │ Shortcuts [w/g/d/p/v/s/c/?/q]", text);
        Assert.Contains("Shortcuts      [w] Orchestrator  [g] Generate  [d] Draft  [p] Process  [v] Preview", text);
        Assert.Contains("=== Backlog Assisted Orchestrator ===", text);
        Assert.Contains("=== Create / Generate Backlog ===", text);
        Assert.Contains("--- Backlog Assisted Orchestrator: Draft & Refine ---", text);
        Assert.Contains("Ready-to-add Type02 item 'Simplify CLI menu' saved", text);
        Assert.Contains("=== Preview Workspace & Outcomes ===", text);
        Assert.Contains("✓ Copied Raw Text outcome to clipboard", text);
        Assert.Single(clipboard.CopiedPayloads);
        var shortcutFile = Assert.Single(Directory.GetFiles(dirs.OutputDirectory, "*.md"));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-simplify-cli-menu-goal\.md$", Path.GetFileName(shortcutFile));
    }

    [Fact]
    public void Run_UniversalBackAndQuitShortcuts_WorkAcrossSubmenus()
    {
        var (exitCode, text, dirs, _, _) = RunMenu("p\nb\nd\nb\n/wizard\n1\n\nCancelled Draft\n\nc\n0\ns\nq\n");

        Assert.Equal(0, exitCode);
        Assert.Empty(Directory.GetFiles(dirs.OutputDirectory));
        Assert.Contains("=== Process Input Files ===", text);
        Assert.Contains("=== Backlog Assisted Orchestrator ===", text);
        Assert.Contains("--- Backlog Assisted Orchestrator: Draft & Refine ---", text);
        Assert.Contains("Draft cancelled. No files written.", text);
        Assert.Contains("=== Workspace & Settings ===", text);
        Assert.Contains("  Paths  : In:", text);
        Assert.Contains("  Active : Provider:", text);
        Assert.Contains("  Config :", text);
        Assert.DoesNotContain("Windows Root    :", text);
        Assert.Contains("Goodbye! Backlog artifacts are ready in:", text);
    }

    [Fact]
    public void Run_PreviewFuzzyFilterAndUnifiedFieldCopy_CopiesCleanTextAndIndividualFields()
    {
        var (exitCode, text, _, clipboard, _) = RunMenu(
            "w\n1\n2\nBuild OSC52 Clipboard\n\ns\nclean\ntitle\n0\na\n1\n2\nAudit Release Gates\n\na\n0\nv\nosc52\ndesc\nalt1\n0\n/copy title\nq\n");

        Assert.Equal(0, exitCode);
        Assert.Contains("Selectable Output Formats & Jira Fields:", text);
        Assert.Matches(@"✓ Matched '\d{4}-\d{2}-\d{2}_\d{4}-build-osc52-clipboard-goal\.md'", text);
        Assert.Contains("✓ Copied Clean Plain Text outcome to clipboard", text);
        Assert.Contains("✓ Copied Title to clipboard", text);
        Assert.Contains("✓ Copied Description to clipboard", text);
        Assert.Contains("✓ Copied Alternative #1 to clipboard", text);
        Assert.Equal(5, clipboard.CopiedPayloads.Count);
        Assert.DoesNotContain("┌", clipboard.CopiedPayloads[0]);
        Assert.DoesNotContain("**", clipboard.CopiedPayloads[0]);
        Assert.Contains("Build OSC52 Clipboard", clipboard.CopiedPayloads[0]);
        Assert.Equal("Build OSC52 Clipboard", clipboard.CopiedPayloads[1]);
        Assert.Contains("Objective:", clipboard.CopiedPayloads[2]);
        Assert.DoesNotContain("**", clipboard.CopiedPayloads[2]);
        Assert.Contains("\n", clipboard.CopiedPayloads[3]);
        Assert.Equal("Build OSC52 Clipboard", clipboard.CopiedPayloads[4]);
    }

    [Fact]
    public void Run_BacklogOrchestrator_SupportsSingleFileReviewSavedPreviewCopySettingsAndStatus()
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempWorkspaceRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        File.WriteAllText(
            Path.Combine(dirs.InputDirectory, "note.txt"),
            "Migrate cache layer to Redis cluster for lower tail latency and zero-downtime failover.");

        var (exitCode, text, _, clipboard, settingsService) = RunMenu(
            "1\n@note.txt\n2\nn\na\n3\n\nv\n3\nt\n1\nn\na\n4\n4\n0\n5\n2\n1\n0\n6\n/verbosity det\n0\n0\n");

        Assert.Equal(0, exitCode);
        Assert.Contains("=== Backlog Assisted Orchestrator ===", text);
        Assert.Contains("--- Backlog Assisted Orchestrator: Reviewing 'note.txt' ---", text);
        Assert.Contains("Outcome verbosity set to Detailed (<=95w)", text);
        Assert.Contains("Type01", text);
        Assert.Contains("Default Outcome Verbosity set to Minimalistic (<=25w)", text);
        Assert.Contains("AI Provider Matrix:", text);
        Assert.Equal(SmartBacklogAssistant.Domain.OutcomeVerbosity.Detailed, settingsService.Load(dirs).DefaultVerbosity);

        Assert.Equal(3, clipboard.CopiedPayloads.Count);
        foreach (var copied in clipboard.CopiedPayloads)
        {
            Assert.Contains("\n---\n", copied);
            Assert.DoesNotContain("┌", copied);
            Assert.DoesNotContain("**", copied);
        }

        var outMdFiles = Directory.GetFiles(dirs.OutputDirectory, "*.md");
        Assert.True(outMdFiles.Length >= 2);
        Assert.All(outMdFiles, file => Assert.Matches(@"^\d{4}-\d{2}-\d{2}_\d{4}-.*-goal\.md$", Path.GetFileName(file)));
    }

    [Fact]
    public void Run_PreviewMenu_CanPromoteToOrchestratorReviewAndUseSimpleCopy()
    {
        var dirs = new WorkspacePathService(_ => null).Resolve(_tempWorkspaceRoot);
        Directory.CreateDirectory(dirs.OutputDirectory);
        File.WriteAllText(
            Path.Combine(dirs.OutputDirectory, "type02-release-check.md"),
            """
            # [Jira - schedule (Type02)] Release Check

            ## Description
            **Objective:** Verify deployment readiness and rollback plan.
            **Suggested Actions:**
            * Confirm health check endpoints
            * Verify canary metrics
            * Sign off release notes
            """);

        var (exitCode, text, _, clipboard, _) = RunMenu("3\n\n4\ne\nv\n1\n4\n3\n0\n");

        Assert.Equal(0, exitCode);
        Assert.Contains("=== Preview Workspace & Outcomes ===", text);
        Assert.Contains("[4/5 Review Decision]", text);
        Assert.Contains("[5/5 Process Completion]", text);
        Assert.Equal(2, clipboard.CopiedPayloads.Count);
        Assert.StartsWith("Release Check\n---\n", clipboard.CopiedPayloads[0]);
        Assert.StartsWith("Release Check\n---\n", clipboard.CopiedPayloads[1]);
        Assert.True(clipboard.CopiedPayloads[1].Length <= clipboard.CopiedPayloads[0].Length);
    }

    [Fact]
    public void Run_AiProvidersManagement_HighlightsActiveSelectionsValidatesModelsAndHandlesCopilotFallback()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var settingsService = new CliSettingsService();
        var dirs = workspaceService.Resolve(_tempWorkspaceRoot);
        var menu = CreateMenuRunner(
            workspaceService,
            settingsService,
            copilotGateway: new StubCopilotSdkGateway(runtimeAvailable: true, models: []));

        // 4 (Workspace & Settings) -> highlights [1] AI Providers Management
        // -> 4 (CLI Theme) -> sees Agy [selected] -> 2 (uv) -> highlights [4] Select CLI Theme [uv]
        // -> 1 (AI Providers Management) -> highlights [1] Select AI
        // -> 1 (Select AI) -> sees Gemini [selected] -> 1 (Gemini) -> Model submenu -> validates rejections -> 1 (gemini-2.5-flash)
        // -> 1 (Select AI) -> 2 (copilot-sdk, empty live catalog fallback) -> 1 (gpt-5-mini) -> returns to AI Providers Management [copilot-sdk • gpt-5-mini]
        // -> 0 (Back to Settings) -> 2 (Default Verbosity) -> sees Balanced [selected] -> 3 (Detailed) -> highlights [2]
        // -> 0 (Back to Main Menu highlighting [4] Workspace & Settings) -> 0 (Exit)
        using var input = new StringReader(
            "4\n" +
            "4\n2\n" +
            "1\n" +
            "1\n1\ntext-embedding-004\ngpt-4o\ngemini-1.0-pro\n1\n" +
            "1\n2\n1\n" +
            "0\n" +
            "2\n3\n" +
            "0\n0\n");
        using var output = new StringWriter();

        var options = new WorkflowOptions(
            InputFilePath: dirs.InputDirectory,
            PromptFilePath: _promptFilePath,
            WorkspaceRoot: _tempWorkspaceRoot,
            GeminiLive: false);

        var exitCode = menu.Run(options, input, output);

        Assert.Equal(0, exitCode);
        var text = output.ToString();
        Assert.Contains("❯ [1] Backlog Assisted Orchestrator", text);
        Assert.Contains("❯ [1] AI Providers Management [gemini • automatic •", text);
        Assert.Contains("❯ [1] Agy Style (Default) [selected]", text);
        Assert.Contains("❯ [4] Select CLI Theme [uv]", text);
        Assert.Contains("❯ [1] Select AI [gemini • auto]", text);
        Assert.Contains("❯ [1] Google Gemini (gemini) [selected]", text);
        Assert.Contains("=== AI Model Selection (gemini) ===", text);
        Assert.Contains("Model 'text-embedding-004' is not supported for 'gemini'.", text);
        Assert.Contains("Model 'gpt-4o' is not supported for 'gemini'.", text);
        Assert.Contains("Model 'gemini-1.0-pro' is not supported for 'gemini'.", text);
        Assert.Contains(ModelCatalogService.GeminiModelsDocsUrl, text);
        Assert.Contains("Recommended Models:", text);
        Assert.Contains("gemini model set to 'gemini-2.5-flash'", text);
        Assert.Contains("❯ [1] Select AI [gemini • gemini-2.5-flash]", text);
        Assert.Contains("returned 0 models", text);
        Assert.Contains("=== AI Model Selection (copilot-sdk) ===", text);
        Assert.Contains("copilot-sdk model set to 'gpt-5-mini'", text);
        Assert.Contains("❯ [1] Select AI [copilot-sdk • gpt-5-mini]", text);
        Assert.Contains("❯ [2] Balanced (<= 57 words) [selected]", text);
        Assert.Contains("❯ [2] Default Outcome Verbosity [Detailed (<=95w)]", text);
        Assert.Contains("❯ [4] Workspace & Settings [copilot-sdk • gpt-5-mini]", text);
        Assert.Equal("gpt-5-mini", settingsService.Load(dirs).ModelName);
    }

    [Fact]
    public void Run_SelectGeminiProviderWithLiveCatalog_DetectsNonGenerateContentMethodAndPersistsSupportedModel()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var settingsService = new CliSettingsService();
        var dirs = workspaceService.Resolve(_tempWorkspaceRoot);
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ => JsonResponse("""
            {
              "models": [
                {
                  "name": "models/gemini-2.5-flash",
                  "baseModelId": "gemini-2.5-flash",
                  "displayName": "Gemini 2.5 Flash",
                  "description": "Fast balanced model",
                  "supportedGenerationMethods": ["generateContent"]
                },
                {
                  "name": "models/gemini-embedding-001",
                  "baseModelId": "gemini-embedding-001",
                  "displayName": "Gemini Embedding",
                  "supportedGenerationMethods": ["embedContent"]
                }
              ]
            }
            """)));

        var menu = CreateMenuRunner(
            workspaceService,
            settingsService,
            geminiApiClient: new GeminiApiClient(httpClient));

        // 4 (Settings) -> 1 (AI Providers Management) -> 1 (Select AI) -> 1 (Gemini -> live catalog query)
        // -> gemini-embedding-001 (rejected with actual supported method [embedContent])
        // -> 1 (select live supported gemini-2.5-flash -> returns to AI Providers Management)
        // -> 0 (Settings) -> 0 (Main) -> 0 (Exit)
        using var input = new StringReader("4\n1\n1\n1\ngemini-embedding-001\n1\n0\n0\n0\n");
        using var output = new StringWriter();

        var options = new WorkflowOptions(
            InputFilePath: dirs.InputDirectory,
            PromptFilePath: _promptFilePath,
            ApiKey: "AIzaSyLiveCatalogTest1234",
            WorkspaceRoot: _tempWorkspaceRoot,
            GeminiLive: true);

        var exitCode = menu.Run(options, input, output);

        Assert.Equal(0, exitCode);
        var text = output.ToString();
        Assert.Contains("only supports [embedContent]", text);
        Assert.Contains(ModelCatalogService.GeminiModelsDocsUrl, text);
        Assert.Contains("gemini model set to 'gemini-2.5-flash'", text);
        Assert.Equal("gemini-2.5-flash", settingsService.Load(dirs).ModelName);
    }

    [Fact]
    public void Run_CreateGenerateBacklogSubmenu_CombinesGoalAndFileProcessingAndHighlightsLastSelection()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var dirs = workspaceService.Resolve(_tempWorkspaceRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        File.WriteAllText(Path.Combine(dirs.InputDirectory, "audit.txt"), "Title: Audit Trail\nContext: Track admin role changes.");
        var menu = CreateMenuRunner(workspaceService);

        // 2 (Create / Generate Backlog) -> 3 (Dry Run / Scan Workspace) -> 01 -> back in Create highlighting [3]
        // -> 1 (Draft from Goal) -> 2 (Type02) -> "Add Login SLA" -> skip details -> p (Preview only) -> back in Create highlighting [1]
        // -> 2 (Process Input Files) -> 1 (Process All) -> 01 -> 0 (Back to Create highlighting [2])
        // -> 0 (Back to Main highlighting [2] Create / Generate Backlog) -> 0 (Exit)
        using var input = new StringReader(
            "2\n" +
            "3\n01\n" +
            "1\n2\nAdd Login SLA\n\np\n" +
            "2\n1\n01\n0\n" +
            "0\n0\n");
        using var output = new StringWriter();

        var options = new WorkflowOptions(
            InputFilePath: dirs.InputDirectory,
            PromptFilePath: _promptFilePath,
            WorkspaceRoot: _tempWorkspaceRoot,
            GeminiLive: false);

        var exitCode = menu.Run(options, input, output);

        Assert.Equal(0, exitCode);
        var text = output.ToString();
        Assert.Contains("=== Create / Generate Backlog ===", text);
        Assert.Contains("❯ [1] Draft from Goal / Title [goal]", text);
        Assert.Contains("❯ [3] Dry Run / Scan Workspace", text);
        Assert.Contains("❯ [2] Process Input Files (./in)", text);
        Assert.Contains("❯ [2] Create / Generate Backlog", text);
        Assert.Contains("[Preview] Type02 item 'Add Login SLA' generated. No files written.", text);
        Assert.NotEmpty(Directory.GetFiles(dirs.OutputDirectory, "*.md"));
    }

    [Fact]
    public void Run_GeneralPreview_ListsAndPreviewsActiveSessionMarkdownJsonAndInputNotes()
    {
        var dirs = new WorkspacePathService(environmentReader: _ => null).Resolve(_tempWorkspaceRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        Directory.CreateDirectory(dirs.OutputDirectory);
        File.WriteAllText(Path.Combine(dirs.InputDirectory, "raw-discovery.txt"), "Raw requirement note: Support SSO login.");
        File.WriteAllText(Path.Combine(dirs.OutputDirectory, "sample-outcome.md"), "# [Jira - schedule (Type02)] Sample Outcome\n\n## Description\n**Objective:** Verify preview.");
        File.WriteAllText(Path.Combine(dirs.OutputDirectory, "sample-outcome.json"), "{\"title\":\"Sample Outcome\",\"type\":\"Type02\"}");

        // /draft inline creates in-memory active session draft without writing to disk
        // -> 3 (Preview) -> fuzzy 'raw-discovery' (shows raw note) -> 2 (Copy Raw Note) -> b (Back to Main highlighting [3] Preview)
        // -> 3 (Preview) -> fuzzy 'json' (shows JSON export) -> 1 (Copy JSON) -> 0 (Back to Preview List) -> 0 (Back to Main)
        // -> 0 (Exit)
        var (exitCode, text, _, clipboard, _) = RunMenu(
            "/draft \"In Memory Session Draft\" -t 02 --preview\n" +
            "3\nraw-discovery\n2\nb\n" +
            "3\njson\n1\n0\n0\n" +
            "0\n");

        Assert.Equal(0, exitCode);
        Assert.Contains("=== Preview Workspace & Outcomes ===", text);
        Assert.Contains("Active: In Memory Session Draft [session]", text);
        Assert.Contains("sample-outcome.md [md]", text);
        Assert.Contains("sample-outcome.json [json]", text);
        Assert.Contains("raw-discovery.txt [input]", text);
        Assert.Contains("=== Preview (INPUT): raw-discovery.txt ===", text);
        Assert.Contains("=== Preview (JSON): sample-outcome.json ===", text);
        Assert.Contains("  \"title\": \"Sample Outcome\",", text);
        Assert.Contains("❯ [3] Preview", text);
        Assert.Equal(2, clipboard.CopiedPayloads.Count);
        Assert.Contains("Support SSO login", clipboard.CopiedPayloads[0]);
        Assert.Contains("\"Sample Outcome\"", clipboard.CopiedPayloads[1]);
    }

    [Fact]
    public void Run_ReplSlashLogLevelAndSettingsSubmenu_ReconfiguresLiveStderrLoggerAndPersistsSettings()
    {
        var settingsService = new CliSettingsService();
        using var stderr = new StringWriter();
        using var loggerFactory = new StderrLoggerFactory(
            stderr,
            minimumLevel: LogLevel.Warning,
            outputFormat: LogOutputFormat.Text,
            enableColor: false);

        var (exitCode, text, dirs, _, _) = RunMenu(
            "/log-level debug\n/log-format json\n/log-level bogus\n/verbose off\n4\n8\n1\n0\n/status\n0\n",
            settingsService: settingsService,
            loggerFactory: loggerFactory);

        Assert.Equal(0, exitCode);
        Assert.Contains("Log Level is now Debug (text -> stderr).", text);
        Assert.Contains("Log Format is now json (stderr).", text);
        Assert.Contains("Unknown log level 'bogus'", text);
        Assert.Contains("Verbose pipeline diagnostics are now OFF", text);
        Assert.Contains("=== Diagnostic Logging Configuration (stderr) ===", text);
        Assert.Contains("Log Level is now Trace (json -> stderr).", text);
        Assert.Contains("Trace (CLI --log-level)", text);

        var saved = settingsService.Load(dirs);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Trace, saved.LogLevel);
        Assert.Equal(LogOutputFormat.Json, saved.LogFormat);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Trace, loggerFactory.MinimumLevel);
        Assert.Equal(LogOutputFormat.Json, loggerFactory.OutputFormat);

        // Live stderr received structured NDJSON reconfiguration events without polluting stdout
        Assert.Contains("\"level\":\"Debug\"", stderr.ToString());
        Assert.DoesNotContain("\"eventName\":\"ReplLoggingReconfigured\"", text);
    }

    [Fact]
    public void Run_ReplSlashCommands_WithOpenAiGateway_ExecutesModelsDraftAndStatusSafely()
    {
        var secretKey = "sk-menu-secret-5566";
        var env = new Dictionary<string, string?>
        {
            [OpenAiGatewayClient.ApiKeyEnvVar] = secretKey
        };

        var capturedPaths = new List<string>();
        var openAiHandler = new StubHttpMessageHandler(request =>
        {
            capturedPaths.Add(request.RequestUri!.AbsoluteUri);
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.EndsWith("/models", StringComparison.Ordinal))
            {
                return JsonResponse("""{"object":"list","data":[{"id":"gpt-4o","owned_by":"openai"},{"id":"gpt-4.1-mini","owned_by":"openai"}]}""");
            }

            return JsonResponse("""
                {
                  "output_text": "{\"title\":\"Add OpenAI Gateway REPL\",\"description\":\"**Objective:** Support OpenAI Gateway inside REPL.\\n* Wire /provider and /config\"}"
                }
                """);
        });

        var (exitCode, text, _, _, _) = RunMenu(
            "/provider openai\n" +
            "/config --gateway-url https://proxy.internal/v1 --wire-api responses\n" +
            "/providers\n0\n" +
            "/models\n" +
            "/draft \"Add OpenAI Gateway REPL\" -t 02 --preview\n" +
            "/status\n" +
            "4\n6\n0\n0\n",
            geminiLive: true,
            openAiGatewayClient: new OpenAiGatewayClient(new HttpClient(openAiHandler)),
            environmentReader: key => env.TryGetValue(key, out var val) ? val : null);

        Assert.Equal(0, exitCode);
        Assert.Contains("Active AI Provider set to 'openai'.", text);
        Assert.Contains("=== AI Providers Management ===", text);
        Assert.Contains("Available OpenAI Gateway Models (https://proxy.internal/v1):", text);
        Assert.Contains("gpt-4.1-mini", text);
        Assert.Contains("Add OpenAI Gateway REPL", text);
        Assert.Contains("OPENAI_API_KEY: configured [****5566]", text);
        Assert.Contains("https://proxy.internal/v1 (responses)", text);
        Assert.Contains("https://proxy.internal/v1/models", capturedPaths);
        Assert.Contains("https://proxy.internal/v1/responses", capturedPaths);
        Assert.DoesNotContain(secretKey, text);
    }

    private static CliMenuRunner CreateMenuRunner(
        WorkspacePathService workspaceService,
        CliSettingsService? settingsService = null,
        GeminiApiClient? geminiApiClient = null,
        IClipboardService? clipboardService = null,
        ICopilotSdkGateway? copilotGateway = null,
        StderrLoggerFactory? loggerFactory = null,
        Func<string, string?>? environmentReader = null,
        OpenAiGatewayClient? openAiGatewayClient = null,
        GeminiSecretProvider? secretProvider = null,
        ApiKeyManagementService? apiKeyService = null,
        SecretRedactor? secretRedactor = null)
    {
        var effectiveEnvReader = environmentReader ?? (_ => null);
        var effectiveSecretProvider = secretProvider ?? new GeminiSecretProvider(
            environmentReader: _ => null,
            environmentWriter: (_, _) => { });
        var runtimeService = new RuntimeEnvironmentService();
        var orchestrator = new AiModelOrchestrator(loggerFactory?.CreateLogger<AiModelOrchestrator>());
        var effectiveGemini = geminiApiClient ?? new GeminiApiClient(logger: loggerFactory?.CreateLogger<GeminiApiClient>());
        var effectiveCopilot = copilotGateway ?? new StubCopilotSdkGateway(runtimeAvailable: false, models: []);
        var providerOrchestrator = new AiProviderOrchestrator(
            effectiveGemini,
            effectiveCopilot,
            environmentReader: effectiveEnvReader,
            loggerFactory: loggerFactory,
            openAiGatewayClient: openAiGatewayClient);

        var workflow = new AiUserStoryWorkItemFlow(
            new RawDataCollector(loggerFactory?.CreateLogger<RawDataCollector>()),
            new PromptTemplateService(),
            orchestrator,
            new JiraBacklogFormatter(),
            runtimeService,
            effectiveSecretProvider,
            effectiveGemini,
            providerOrchestrator,
            loggerFactory);

        return new CliMenuRunner(
            workflow,
            workspaceService,
            runtimeService,
            effectiveSecretProvider,
            orchestrator,
            settingsService ?? new CliSettingsService(),
            clipboardService: clipboardService,
            loggerFactory: loggerFactory,
            environmentReader: effectiveEnvReader,
            apiKeyService: apiKeyService,
            secretRedactor: secretRedactor);
    }

    private (int ExitCode, string Output, WorkspaceDirectories Dirs, TestClipboardService Clipboard, CliSettingsService Settings) RunMenu(
        string stdinScript,
        bool? geminiLive = false,
        string? apiKey = null,
        CliSettingsService? settingsService = null,
        TestClipboardService? clipboard = null,
        GeminiApiClient? geminiApiClient = null,
        ICopilotSdkGateway? copilotGateway = null,
        OpenAiGatewayClient? openAiGatewayClient = null,
        Func<string, string?>? environmentReader = null,
        StderrLoggerFactory? loggerFactory = null,
        GeminiSecretProvider? secretProvider = null,
        ApiKeyManagementService? apiKeyService = null,
        SecretRedactor? secretRedactor = null)
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var dirs = workspaceService.Resolve(_tempWorkspaceRoot);
        var effectiveSettings = settingsService ?? new CliSettingsService();
        var effectiveClipboard = clipboard ?? new TestClipboardService();
        var runner = CreateMenuRunner(
            workspaceService,
            effectiveSettings,
            geminiApiClient,
            effectiveClipboard,
            copilotGateway,
            loggerFactory,
            environmentReader,
            openAiGatewayClient,
            secretProvider: secretProvider,
            apiKeyService: apiKeyService,
            secretRedactor: secretRedactor);

        using var input = new StringReader(stdinScript);
        using var output = new StringWriter();
        var exitCode = runner.Run(
            new WorkflowOptions(
                InputFilePath: dirs.InputDirectory,
                PromptFilePath: _promptFilePath,
                ApiKey: apiKey,
                WorkspaceRoot: _tempWorkspaceRoot,
                GeminiLive: geminiLive),
            input,
            output);

        return (exitCode, output.ToString(), dirs, effectiveClipboard, effectiveSettings);
    }

    [Fact]
    public void Run_AiProvidersManagement_UnifiesOpenAiDefaultCustomVocareumGatewayKeysAndSecurity()
    {
        var workspaceService = new WorkspacePathService();
        var dirs = workspaceService.Resolve(_tempWorkspaceRoot);
        Directory.CreateDirectory(dirs.InputDirectory);
        Directory.CreateDirectory(dirs.OutputDirectory);
        var settingsService = new CliSettingsService();

        var processEnv = new Dictionary<string, string?>(StringComparer.Ordinal);
        var userEnv = new Dictionary<string, string?>(StringComparer.Ordinal);
        var envStore = new SessionEnvironmentStore(
            externalScopedWriter: (name, value, target) =>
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
            },
            externalScopedReader: (name, target) =>
            {
                var dict = target == EnvironmentVariableTarget.User ? userEnv : processEnv;
                return dict.TryGetValue(name, out var val) ? val : null;
            },
            isWindowsOverride: true);

        const string geminiSecret = "AIzaSyMenuGeminiSecret11223344";
        const string wrongProviderKey = "sk-ant-WrongProviderKeyForOpenAi5566";
        const string vocareumSecret = "voc-MenuVocareumGatewayKey7788";

        var capturedModelUris = new List<string>();
        var openAiHandler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
            {
                capturedModelUris.Add(req.RequestUri.AbsoluteUri);
                return JsonResponse("""{"data":[{"id":"gpt-4o","owned_by":"openai"},{"id":"gpt-4.1-mini","owned_by":"openai"}]}""");
            }

            return JsonResponse("""{"choices":[{"message":{"content":"{\"title\":\"Menu Key Test\",\"description\":\"Ok\",\"userStory\":\"As a user...\",\"scenarios\":[{\"given\":\"g\",\"when\":\"w\",\"then\":\"t\"}]}"}}]}""");
        });
        using var openAiHttpClient = new HttpClient(openAiHandler);
        var openAiClient = new OpenAiGatewayClient(openAiHttpClient);
        var secretRedactor = new SecretRedactor();
        using var logErr = new StringWriter();
        using var loggerFactory = new StderrLoggerFactory(
            logErr,
            minimumLevel: LogLevel.Information,
            outputFormat: LogOutputFormat.Text,
            enableColor: false);

        var apiKeyService = new ApiKeyManagementService(
            envStore,
            openAiGatewayClient: openAiClient,
            secretRedactor: secretRedactor,
            loggerFactory: loggerFactory);
        var secretProvider = new GeminiSecretProvider(
            environmentReader: envStore.Read,
            environmentWriter: envStore.WriteProcess);

        var runner = CreateMenuRunner(
            workspaceService,
            settingsService,
            loggerFactory: loggerFactory,
            environmentReader: envStore.Read,
            openAiGatewayClient: openAiClient,
            secretProvider: secretProvider,
            apiKeyService: apiKeyService,
            secretRedactor: secretRedactor);

        // Flow:
        // 4 (Workspace & Settings) -> 1 (AI Providers Management)
        // -> 4 (OpenAI Endpoint) -> 2 (Custom URL) -> https://openai.vocareum.com/v1 -> 2 (Responses)
        // -> 4 (OpenAI Endpoint) -> 1 (OpenAI Direct Default) -> 1 (Chat)
        // -> 2 (Manage API Keys)
        //    -> 1 (Gemini): YOUR_API_KEY (rejected) -> valid geminiSecret -> n -> 1 (session)
        //    -> 2 (OpenAI): wrongProviderKey (mismatch) -> vocareumSecret (non-sk inline custom URL recovery -> y -> https://openai.vocareum.com/v1 -> y verify -> 2 OS user)
        //    -> C (Clear) -> 1 (Gemini) -> 1 (Session) -> 0 (Back to AI Providers Management)
        // -> 1 (Select AI) -> 3 (OpenAI / Custom Gateway) -> A (Auto model -> returns to AI Providers Management)
        // -> 0 (Back to Settings) -> 6 (Diagnostics) -> 0 (Back to Main) -> /status -> 0 (Exit)
        using var input = new StringReader(
            "4\n1\n" +
            "4\n2\nhttps://openai.vocareum.com/v1\n2\n" +
            "4\n1\n1\n" +
            "2\n" +
            "1\nYOUR_API_KEY\n" + geminiSecret + "\nn\n1\n" +
            "2\n" + wrongProviderKey + "\n" + vocareumSecret + "\ny\nhttps://openai.vocareum.com/v1\ny\n2\n" +
            "C\n1\n1\n0\n" +
            "1\n3\nA\n" +
            "0\n6\n0\n" +
            "/status\n0\n");
        using var output = new StringWriter();

        var exitCode = runner.Run(
            new WorkflowOptions(dirs.InputDirectory, _promptFilePath, WorkspaceRoot: _tempWorkspaceRoot, GeminiLive: true),
            input,
            output);

        Assert.Equal(0, exitCode);
        var text = output.ToString();
        Assert.Contains("❯ [1] AI Providers Management", text);
        var settingsSectionStart = text.IndexOf("=== Workspace & Settings ===", StringComparison.Ordinal);
        var settingsSectionEnd = text.IndexOf("=== AI Providers Management ===", settingsSectionStart, StringComparison.Ordinal);
        var settingsSection = text[settingsSectionStart..settingsSectionEnd];
        Assert.DoesNotContain("[K] Manage AI Provider API Keys", settingsSection);
        Assert.Contains("Select option (0-8, ↑/↓, b=back, q=quit):", settingsSection);
        Assert.Contains("=== AI Providers Management ===", text);
        Assert.Contains("[1] Select AI", text);
        Assert.Contains("[2] Manage AI Provider API Keys", text);
        Assert.Contains("[4] OpenAI Endpoint & Gateway API", text);
        Assert.Contains("=== Select AI ===", text);
        Assert.Contains("[3] OpenAI / Custom Gateway (openai)", text);
        Assert.Contains("OpenAI Gateway settings updated (URL: https://openai.vocareum.com/v1, API: responses).", text);
        Assert.Contains("OpenAI Gateway settings updated (URL: default (https://api.openai.com/v1), API: chat).", text);
        Assert.Contains("=== AI Provider API Key Manager ===", text);
        Assert.Contains("Rejected placeholder API key", text);
        Assert.Contains("****3344", text);
        Assert.Contains("Mismatched provider key", text);
        Assert.Contains("Anthropic Claude (claude)", text);
        Assert.Contains("Custom gateway keys (such as Vocareum)", text);
        Assert.Contains("Custom OpenAI Gateway set to 'https://openai.vocareum.com/v1'", text);
        Assert.Contains("https://openai.vocareum.com/v1/models", capturedModelUris);
        Assert.Contains("****7788", text);
        Assert.Contains("Cleared Google Gemini REST key [****3344]", text);
        Assert.Contains("Active AI Provider set to 'openai'.", text);
        Assert.Contains("OPENAI_API_KEY: configured [****7788]", text);
        Assert.False(processEnv.ContainsKey(GeminiSecretProvider.PrimaryEnvVar));
        Assert.Equal(vocareumSecret, userEnv[OpenAiGatewayClient.ApiKeyEnvVar]);
        Assert.DoesNotContain(geminiSecret, text);
        Assert.DoesNotContain(wrongProviderKey, text);
        Assert.DoesNotContain(vocareumSecret, text);
        Assert.DoesNotContain(geminiSecret, logErr.ToString());
        Assert.DoesNotContain(vocareumSecret, logErr.ToString());

        var saved = settingsService.Load(dirs);
        Assert.Equal(AiProviderType.OpenAiGateway, saved.PreferredProvider);
        Assert.Equal("https://openai.vocareum.com/v1", saved.OpenAiBaseUrl);
        Assert.Equal("chat", saved.OpenAiWireApi);

        var settingsPath = settingsService.GetSettingsFilePath(dirs);
        var json = File.ReadAllText(settingsPath);
        Assert.DoesNotContain(geminiSecret, json);
        Assert.DoesNotContain(vocareumSecret, json);
        Assert.DoesNotContain("apiKey", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Run_InteractiveTtyKeyManager_MasksKeystrokesWithAsterisksWithoutEchoingPlaintext()
    {
        var envStore = new SessionEnvironmentStore(externalReader: _ => null);
        var apiKeyService = new ApiKeyManagementService(envStore);

        // Simulate interactive TTY keystrokes for entering 'AIzaTtySecret99888' with a mistyped char fixed via Backspace
        var keystrokes = new Queue<ConsoleKeyInfo>();
        foreach (var ch in "AIzaTtySecret998X")
        {
            keystrokes.Enqueue(new ConsoleKeyInfo(ch, ConsoleKey.A, false, false, false));
        }

        keystrokes.Enqueue(new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false));
        keystrokes.Enqueue(new ConsoleKeyInfo('8', ConsoleKey.D8, false, false, false));
        keystrokes.Enqueue(new ConsoleKeyInfo('8', ConsoleKey.D8, false, false, false));
        keystrokes.Enqueue(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false));

        var ttySecretProvider = new GeminiSecretProvider(
            environmentReader: envStore.Read,
            environmentWriter: envStore.WriteProcess,
            keyReader: () => keystrokes.Dequeue(),
            isInteractive: () => true);

        var (exitCode, text, _, _, _) = RunMenu(
            "/keys\n1\nn\n1\n0\n0\n",
            geminiLive: null,
            environmentReader: envStore.Read,
            secretProvider: ttySecretProvider,
            apiKeyService: apiKeyService);

        Assert.Equal(0, exitCode);
        Assert.Equal("AIzaTtySecret99888", envStore.Read(GeminiSecretProvider.PrimaryEnvVar));
        Assert.Contains("****9888", text);
        Assert.Contains("*****************\b \b**", text);
        Assert.DoesNotContain("AIzaTtySecret99888", text);
    }

    [Fact]
    public void Run_SlashKeysAndAzureClaudeModels_DiscoverLiveModelsWhenConfiguredAndFallbackAfterClear()
    {
        var envStore = new SessionEnvironmentStore(externalReader: _ => null);
        const string claudeSecret = "sk-ant-ReplClaudeSecret1234";
        const string azureSecret = "AzureReplSecretKey99887766";

        var openAiHandler = new StubHttpMessageHandler(req =>
        {
            Assert.True(req.RequestUri!.Host.Contains("foundry-repl.openai.azure.com", StringComparison.OrdinalIgnoreCase));
            return JsonResponse("""{"data":[{"id":"gpt-4o","owned_by":"azure"}]}""");
        });
        using var openAiHttpClient = new HttpClient(openAiHandler);
        var openAiClient = new OpenAiGatewayClient(openAiHttpClient);

        var verificationHandler = new StubHttpMessageHandler(req =>
        {
            Assert.True(req.Headers.Contains("x-api-key"));
            return JsonResponse("""{"data":[{"id":"claude-sonnet-4-5-20250929","display_name":"Claude Sonnet 4.5"}]}""");
        });
        using var verifyHttp = new HttpClient(verificationHandler);

        var apiKeyService = new ApiKeyManagementService(
            envStore,
            openAiGatewayClient: openAiClient,
            verificationHttpClient: verifyHttp);
        var secretProvider = new GeminiSecretProvider(
            environmentReader: envStore.Read,
            environmentWriter: envStore.WriteProcess);

        var (exitCode, text, _, _, _) = RunMenu(
            $"/keys set claude {claudeSecret} --verify\n" +
            "/provider claude\n" +
            "/models\n" +
            "/keys clear claude\n" +
            "/models\n" +
            "/keys endpoint https://foundry-repl.openai.azure.com\n" +
            $"/keys set azure {azureSecret} --verify\n" +
            "/provider azure\n" +
            "/models\n" +
            "4\n6\n0\n0\n",
            geminiLive: true,
            environmentReader: envStore.Read,
            openAiGatewayClient: openAiClient,
            secretProvider: secretProvider,
            apiKeyService: apiKeyService);

        Assert.Equal(0, exitCode);
        Assert.Contains("Available Anthropic Claude Models:", text);
        Assert.Contains("claude-sonnet-4-5-20250929", text);
        Assert.Contains("ANTHROPIC_API_KEY not configured", text);
        Assert.Contains("Available Azure OpenAI Models (https://foundry-repl.openai.azure.com):", text);
        Assert.Contains("gpt-4o", text);
        Assert.Contains("AZURE_OPENAI_API_KEY: configured [****7766]", text);
        Assert.Contains("AZURE_OPENAI_ENDPOINT: https://foundry-repl.openai.azure.com", text);
        Assert.DoesNotContain(claudeSecret, text);
        Assert.DoesNotContain(azureSecret, text);
    }

    [Fact]
    public void Run_ModelsSlashCommandWithGemini_OfflineAndMissingKey_ShowsRecommendationsWithoutPrompting()
    {
        var envStore = new SessionEnvironmentStore(externalReader: _ => null);
        var secretProvider = new GeminiSecretProvider(
            environmentReader: envStore.Read,
            environmentWriter: envStore.WriteProcess);

        var (offlineExit, offlineText, _, _, _) = RunMenu(
            "/models\n0\n",
            geminiLive: false,
            environmentReader: envStore.Read,
            secretProvider: secretProvider);

        Assert.Equal(0, offlineExit);
        Assert.Contains("Offline mode (--offline) active; showing curated Google Gemini recommendations.", offlineText);
        Assert.Contains("Recommended Models (gemini):", offlineText);
        Assert.DoesNotContain("Enter your Gemini API key to proceed", offlineText);

        var (liveMissingExit, liveMissingText, _, _, _) = RunMenu(
            "/models\n0\n",
            geminiLive: true,
            environmentReader: envStore.Read,
            secretProvider: secretProvider);

        Assert.Equal(0, liveMissingExit);
        Assert.Contains("GEMINI_API_KEY not configured; showing curated Google Gemini recommendations.", liveMissingText);
        Assert.Contains("Recommended Models (gemini):", liveMissingText);
        Assert.DoesNotContain("Enter your Gemini API key to proceed", liveMissingText);
    }

    [Fact]
    public void Run_ReviewDecision_SimplifiedMainMenuAndMoreOptionsFlow_CopiesOutcomeFieldAndSavesCleanly()
    {
        // [1] Orchestrator -> [1] Draft -> [2] Type02 -> goal -> skip details
        // -> [1] Copy full outcome -> Enter (Step 5/5) -> [0] Back -> [2] Select & Copy field -> title -> [0]
        // -> [3] More options -> [0] -> [3] More options -> [N] Step 5/5 -> [1] Accept, Save & Finish -> [0] -> [0] Exit
        var (exitCode, text, dirs, clipboard, _) = RunMenu(
            "1\n1\n2\nStreamline Post Outcome UX\n\n1\n\n0\n2\ntitle\n0\n3\n0\n3\nn\n1\n0\n0\n");

        Assert.Equal(0, exitCode);
        Assert.Contains("Outcome (schedule (Type02))", text);
        Assert.DoesNotContain("Smart Backlog Assistant — Markdown Outcome", text);
        Assert.DoesNotContain("[Preview / Dry Run]", text);
        Assert.Contains("[4/5 Review Decision]", text);
        Assert.Contains("❯ [1] Copy full outcome from table (Simple Text)", text);
        Assert.Contains("[2] Select & Copy a field", text);
        Assert.Contains("[3] More options", text);
        Assert.Contains("❯ [4] Next: Complete & Save (Step 5/5)", text);
        Assert.Contains("[recommended next]", text);
        Assert.Contains("[5/5 Process Completion]", text);
        Assert.Contains("Clipboard: copied in Step 4", text);
        Assert.Contains("❯ [1] Accept, Save & Finish", text);
        Assert.Contains("Select & Copy a Field or Output Format:", text);
        Assert.Contains("[4/5 Review Decision — More Options]", text);
        Assert.Contains("[N] Next: Complete & Save (Step 5/5)", text);
        Assert.Contains("Ready-to-add Type02 item 'Streamline Post Outcome UX' saved to", text);
        Assert.Equal(2, clipboard.CopiedPayloads.Count);
        Assert.StartsWith("Streamline Post Outcome UX\n---\n", clipboard.CopiedPayloads[0]);
        Assert.Equal("Streamline Post Outcome UX", clipboard.CopiedPayloads[1]);
        Assert.Single(Directory.GetFiles(dirs.OutputDirectory, "*.md"));
    }

    [Fact]
    public void Run_PreviewMenuWithPairedJsonTicket_DisplaysPairedBadgesAndCopiesStructuredJiraFieldsFromJson()
    {
        var dirs = new WorkspacePathService(environmentReader: _ => null).Resolve(_tempWorkspaceRoot);
        Directory.CreateDirectory(dirs.OutputDirectory);

        var ticket = new JiraBacklogTicket(
            BacklogType.Type01,
            "complete",
            "Rotate OAuth Signing Keys",
            "**Objective:** Rotate signing keys cleanly.",
            "As a security engineer, I want key rotation so sessions remain safe.",
            [new GherkinScenario("Keys expire", "Rotation runs", "Clients trust new JWKS")],
            """
            # [Jira - complete (Type01)] Rotate OAuth Signing Keys

            ## User Story
            As a security engineer, I want key rotation so sessions remain safe.

            ## Description
            **Objective:** Rotate signing keys cleanly.
            """);

        File.WriteAllText(
            Path.Combine(dirs.OutputDirectory, "2026-12-08_1000-rotate-oauth-keys-goal.md"),
            ticket.FormattedMarkdown);
        File.WriteAllText(
            Path.Combine(dirs.OutputDirectory, "2026-12-08_1000-rotate-oauth-keys-goal.json"),
            System.Text.Json.JsonSerializer.Serialize(ticket, AiUserStoryWorkItemFlow.TicketJsonOptions));

        // 3 (Preview) -> 2 (select .json item) -> 2 (Copy Individual Jira Fields) -> title -> 0 (Done/Back) -> 0 (Back to Main) -> 0 (Exit)
        var (exitCode, text, _, clipboard, _) = RunMenu("3\n2\n2\ntitle\n0\n0\n0\n");

        Assert.Equal(0, exitCode);
        Assert.Contains("paired [.md + .json]", text);
        Assert.Contains("Copy Individual Jira Fields", text);
        Assert.Contains("Rotate OAuth Signing Keys", clipboard.CopiedPayloads);
    }

    [Fact]
    public void Run_SlashStatusVerify_ExecutesLiveVerificationInsideRepl()
    {
        const string geminiSecret = "AIzaSyReplStatusVerify5544";
        var envStore = new SessionEnvironmentStore(
            externalReader: key => key == GeminiSecretProvider.PrimaryEnvVar ? geminiSecret : null);

        using var geminiHttp = new HttpClient(new StubHttpMessageHandler(_ =>
            JsonResponse("""{"models":[{"name":"models/gemini-2.5-flash","baseModelId":"gemini-2.5-flash","displayName":"Gemini 2.5 Flash","supportedGenerationMethods":["generateContent"]}]}""")));
        var geminiClient = new GeminiApiClient(geminiHttp);
        var apiKeyService = new ApiKeyManagementService(envStore, geminiApiClient: geminiClient);
        var secretProvider = new GeminiSecretProvider(
            environmentReader: envStore.Read,
            environmentWriter: envStore.WriteProcess);

        var (exitCode, text, _, _, _) = RunMenu(
            "/status --verify\n0\n",
            environmentReader: envStore.Read,
            geminiApiClient: geminiClient,
            secretProvider: secretProvider,
            apiKeyService: apiKeyService);

        Assert.Equal(0, exitCode);
        Assert.Contains("Live Provider Verification (--verify):", text);
        Assert.Contains("[✓] gemini", text);
        Assert.Contains("****5544", text);
        Assert.DoesNotContain(geminiSecret, text);
    }

    [Fact]
    public void Run_SlashCommandError_RedactsRegisteredOpaqueSecretViaWriteActionableError()
    {
        const string opaqueSecret = "opaque-repl-secret-6677";
        var redactor = new SecretRedactor();
        redactor.RegisterSecret(opaqueSecret);

        var (exitCode, text, _, _, _) = RunMenu(
            $"/preview {opaqueSecret}.md\n0\n",
            secretRedactor: redactor);

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain(opaqueSecret, text);
        Assert.Contains("****6677", text);
    }

    private sealed class StubCopilotSdkGateway(
        bool runtimeAvailable,
        IReadOnlyList<CopilotModelDescriptor> models) : ICopilotSdkGateway
    {
        public CopilotRuntimeDiagnostics InspectDiagnostics() => new(
            RuntimeAvailable: runtimeAvailable,
            ConnectionMode: runtimeAvailable ? "stub-live" : "unavailable",
            RuntimeLocation: null,
            HasGitHubToken: false,
            ByokConfigured: false,
            Summary: runtimeAvailable ? "Stub live Copilot gateway" : "Offline stub Copilot gateway");

        public Task<IReadOnlyList<CopilotModelDescriptor>> ListModelsAsync(
            string? gitHubToken = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(models);

        public Task<string> GenerateContentAsync(
            CopilotGenerationRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Generation not used in menu tests.");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempWorkspaceRoot))
        {
            Directory.Delete(_tempWorkspaceRoot, recursive: true);
        }
    }

    private static HttpResponseMessage JsonResponse(string json) => TestHttp.Json(json);
}
