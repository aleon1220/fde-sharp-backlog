using System.Text.Json;
using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;
using SmartBacklogAssistant.Workflow;

namespace SmartBacklogAssistant.Tests.Unit;

public sealed class MultiStoryAndPriorityTests : IDisposable
{
    private readonly string _tempRoot;

    public MultiStoryAndPriorityTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"sba-multi-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private (int ExitCode, string StdOut, string StdErr) RunCli(string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = Program.Execute(
            args,
            new StringReader(string.Empty),
            stdout,
            stderr,
            environmentReader: _ => null,
            userSecretsReader: new DotNetUserSecretsReader(Path.Combine(_tempRoot, "missing-secrets.json"), _ => null));
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void ProcessMulti_OfflineNoisyTranscript_ExtractsMultiplePrioritizedCollisionSafeTickets()
    {
        var inDir = Path.Combine(_tempRoot, "smart-backlog-assistant", "in");
        var outDir = Path.Combine(_tempRoot, "smart-backlog-assistant", "out");
        Directory.CreateDirectory(inDir);

        var transcriptPath = Path.Combine(inDir, "sprint-discovery.txt");
        File.WriteAllText(
            transcriptPath,
            """
            Meeting Transcript — Q1 Security & Platform Triage:

            Decision 1: Enforce mTLS and TLS 1.3 for Internal API Mesh [P0]
            Security constraint: block unencrypted east-west traffic immediately and rotate service certificates every 24h.
            As a platform engineer, I want strict mTLS enforced across internal services so lateral movement risks are eliminated.
            Given internal microservice traffic crosses cluster namespaces
            When mutual TLS validation is enabled
            Then plaintext connections fail closed and valid certificates succeed

            Decision 2: Implement OAuth2 PKCE Token Exchange (P1)
            High priority requirement for mobile client migration before Q2 deadline.
            As a mobile engineer, I want PKCE authorization codes so native apps do not store static client secrets.
            Given a mobile client starts an OAuth2 login flow
            When it submits a PKCE code_verifier
            Then tokens are issued only when the challenge matches

            Decision 3: Polish CLI Table Color Spacing (low priority)
            Minor visual cleanup for narrow terminal windows in table borders.
            As a CLI user, I want clean column alignment so table headers stay scannable.
            """);

        var auditPath = Path.Combine(_tempRoot, "multi-audit.json");
        var (exitCode, stdout, stderr) = RunCli([
            "-w", _tempRoot,
            "process", "sprint-discovery.txt",
            "--multi",
            "--offline",
            "--json",
            "--audit-out", auditPath,
            "--non-interactive"
        ]);

        Assert.Equal(CliExitCodes.Success, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("Priority", stdout);
        Assert.Contains("P0", stdout);
        Assert.Contains("P1", stdout);
        Assert.Contains("P3", stdout);

        var mdFiles = Directory.GetFiles(outDir, "*.md").OrderBy(p => p, StringComparer.Ordinal).ToArray();
        var jsonFiles = Directory.GetFiles(outDir, "*.json").OrderBy(p => p, StringComparer.Ordinal).ToArray();
        Assert.Equal(3, mdFiles.Length);
        Assert.Equal(3, jsonFiles.Length);

        var tickets = jsonFiles
            .Select(path =>
            {
                Assert.True(AiUserStoryWorkItemFlow.TryDeserializeTicketJson(File.ReadAllText(path), out var ticket));
                return ticket!;
            })
            .ToArray();

        Assert.Contains(tickets, t => t.Title.Contains("mTLS", StringComparison.OrdinalIgnoreCase) && t.Priority == TicketPriority.P0);
        Assert.Contains(tickets, t => t.Title.Contains("PKCE", StringComparison.OrdinalIgnoreCase) && t.Priority == TicketPriority.P1);
        Assert.Contains(tickets, t => t.Title.Contains("Color Spacing", StringComparison.OrdinalIgnoreCase) && t.Priority == TicketPriority.P3);

        foreach (var md in mdFiles)
        {
            var text = File.ReadAllText(md);
            Assert.Contains("**Priority:** P", text);
        }

        using var auditDoc = JsonDocument.Parse(File.ReadAllText(auditPath));
        Assert.Equal(6, auditDoc.RootElement.GetProperty("generatedArtifacts").GetArrayLength());
    }

    [Fact]
    public void AiModelOrchestrator_ProcessMulti_ParsesStoriesItemsAndArrayLiveJsonAndRespectsVerbosity()
    {
        var orchestrator = new AiModelOrchestrator();

        const string storiesEnvelope = """
            ```json
            {
              "stories": [
                {
                  "title": "Harden Token Storage",
                  "priority": "P0",
                  "userStory": "As a security lead, I want encrypted token storage so secrets never hit plaintext disk.",
                  "description": "Encrypt token blobs per user with strict permissions across runtime temp directories.",
                  "scenarios": [{ "given": "a Linux host", "when": "keys persist", "then": "mode 0600 encrypted tmpfs is enforced" }]
                },
                {
                  "title": "Add Readiness Telemetry Badges",
                  "priority": "low",
                  "userStory": "As an operator, I want badge indicators so table status reads quickly.",
                  "description": "Minor visual alignment improvement for terminal readiness summaries.",
                  "scenarios": [{ "given": "status runs", "when": "rows print", "then": "badges align cleanly" }]
                }
              ]
            }
            ```
            """;

        var fromStories = orchestrator.ProcessMulti("raw input", "prompt", AiProviderType.OpenAiGateway, generatedContent: storiesEnvelope);
        Assert.Equal(2, fromStories.Count);
        Assert.Equal(TicketPriority.P0, fromStories[0].Priority);
        Assert.Equal(TicketPriority.P3, fromStories[1].Priority);

        const string itemsEnvelope = """
            {
              "items": [
                { "title": "Fail Closed on Outage Vulnerability", "description": "Critical security mitigation." }
              ]
            }
            """;
        var fromItems = orchestrator.ProcessMulti("raw input", "prompt", AiProviderType.GoogleGemini, generatedContent: itemsEnvelope, backlogType: BacklogType.Type02);
        Assert.Single(fromItems);
        Assert.Equal(TicketPriority.P0, fromItems[0].Priority);

        const string arrayJson = """
            [
              { "title": "Story One", "priority": "P1", "description": "Core SLA feature." },
              { "title": "Story Two", "priority": "P2", "description": "Standard improvement." }
            ]
            """;
        var fromArray = orchestrator.ProcessMulti("raw input", "prompt", AiProviderType.GoogleGemini, generatedContent: arrayJson, verbosity: OutcomeVerbosity.Minimalistic);
        Assert.Equal(2, fromArray.Count);
        Assert.Equal(TicketPriority.P1, fromArray[0].Priority);
        Assert.Equal(TicketPriority.P2, fromArray[1].Priority);
    }

    [Fact]
    public void SingleItemFlowWithoutMultiFlag_PreservesLegacyOutputWithoutPriorityBanner()
    {
        var outDir = Path.Combine(_tempRoot, "smart-backlog-assistant", "out");
        var (exitCode, _, _) = RunCli([
            "-w", _tempRoot,
            "draft", "Maintain Legacy Single Ticket Behavior",
            "--type", "01",
            "--offline",
            "--json",
            "--non-interactive"
        ]);

        Assert.Equal(CliExitCodes.Success, exitCode);
        var mdPath = Directory.GetFiles(outDir, "*.md").Single();
        var jsonPath = Directory.GetFiles(outDir, "*.json").Single();

        Assert.DoesNotContain("**Priority:**", File.ReadAllText(mdPath));
        Assert.True(AiUserStoryWorkItemFlow.TryDeserializeTicketJson(File.ReadAllText(jsonPath), out var ticket));
        Assert.Null(ticket!.Priority);
        Assert.DoesNotContain("\"priority\":", File.ReadAllText(jsonPath));
    }

    [Fact]
    public void CliMenuRunner_MultiStoryExtractReviewLoop_SupportsAcceptRetypeAndSkipWithCollisionSafeSave()
    {
        var inDir = Path.Combine(_tempRoot, "smart-backlog-assistant", "in");
        var outDir = Path.Combine(_tempRoot, "smart-backlog-assistant", "out");
        Directory.CreateDirectory(inDir);

        File.WriteAllText(
            Path.Combine(inDir, "discovery-multi.txt"),
            """
            1. Rotate Expired Webhook Signing Keys [P0]
            Security blocker requiring automated signing secret rotation.

            2. Export Weekly Governance Audit Summary [P1]
            Must generate structured Type02 status summary every Friday before SLA deadline.

            3. Tweak Table Divider Glyphs [P3]
            Minor polish task for narrow consoles.
            """);

        var workspaceService = new WorkspacePathService();
        var collector = new RawDataCollector();
        var promptService = new PromptTemplateService();
        var modelOrchestrator = new AiModelOrchestrator();
        var formatter = new JiraBacklogFormatter();
        var runtimeEnvService = new RuntimeEnvironmentService();
        var secretProvider = new GeminiSecretProvider(_ => null);
        var settingsService = new CliSettingsService();
        var geminiClient = new GeminiApiClient();
        var providerOrchestrator = new AiProviderOrchestrator(geminiClient, environmentReader: _ => null);
        var diagnosticService = new WorkspaceDiagnosticService(
            workspaceService,
            runtimeEnvService,
            secretProvider,
            settingsService,
            modelOrchestrator,
            providerOrchestrator,
            _ => null);
        var workflow = new AiUserStoryWorkItemFlow(
            collector,
            promptService,
            modelOrchestrator,
            formatter,
            runtimeEnvService,
            secretProvider,
            geminiClient,
            providerOrchestrator);

        var runner = new CliMenuRunner(
            workflow,
            workspaceService,
            runtimeEnvService,
            secretProvider,
            modelOrchestrator,
            settingsService,
            diagnosticService,
            environmentReader: _ => null);

        // Main [2] Create -> [2] Process Files -> [4] Multi-Story Extract -> format [1] Type01
        // -> item 1 [a]ccept -> item 2 [r]e-type (Type02) then [a]ccept -> item 3 [s]kip -> [0] back -> [0] back -> [0] quit
        var commands = string.Join('\n', ["2", "2", "4", "1", "a", "r", "a", "s", "0", "0", "0"]);
        using var stdout = new StringWriter();
        var initialOptions = new WorkflowOptions(
            InputFilePath: Path.Combine(inDir, "discovery-multi.txt"),
            PromptFilePath: PromptTemplateService.DefaultPromptFilePath,
            OutputDirectory: outDir,
            WorkspaceRoot: _tempRoot,
            GeminiLive: false);

        var exit = runner.Run(initialOptions, new StringReader(commands), stdout);
        Assert.Equal(0, exit);

        var output = stdout.ToString();
        Assert.Contains("Multi-Story Extract", output);
        Assert.Contains("Saved 2 multi-story ticket(s)", output);

        var mdFiles = Directory.GetFiles(outDir, "*.md").Select(File.ReadAllText).ToArray();
        Assert.Equal(2, mdFiles.Length);
        Assert.Single(mdFiles, content => content.Contains("# [Jira - complete (Type01)]", StringComparison.Ordinal) && content.Contains("**Priority:** P0", StringComparison.Ordinal));
        Assert.Single(mdFiles, content => content.Contains("# [Jira - schedule (Type02)]", StringComparison.Ordinal) && content.Contains("**Priority:** P1", StringComparison.Ordinal));
        Assert.DoesNotContain(mdFiles, content => content.Contains("Table Divider Glyphs", StringComparison.OrdinalIgnoreCase));
    }
}
