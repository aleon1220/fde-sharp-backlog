using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;
using SmartBacklogAssistant.Workflow;

namespace SmartBacklogAssistant.Tests.Unit;

/// <summary>
/// Contract verification for Milestone #4 / Issue #92:
/// versioned ticket artifact metadata envelope (<see cref="TicketMetadata"/>), optional
/// <see cref="TicketPriority"/> (<c>P0</c>–<c>P3</c>), <c>schemas/ticket.schema.json</c> alignment,
/// legacy JSON backward compatibility, and zero secret leakage.
/// </summary>
public sealed class TicketSchemaContractTests : IDisposable
{
    private static readonly string RepositoryRoot = TestPaths.RepositoryRoot;
    private readonly string _tempWorkspaceRoot;

    public TicketSchemaContractTests()
    {
        _tempWorkspaceRoot = Path.Combine(Path.GetTempPath(), $"sba-ticket-schema-{Guid.NewGuid():N}");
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
    public void TicketSchemaJson_ExistsIsValidDraft202012_AndDocumentsEnvelopeAndPriorityFields()
    {
        var schemaPath = Path.Combine(RepositoryRoot, "schemas", "ticket.schema.json");
        Assert.True(File.Exists(schemaPath), $"Expected ticket JSON schema at '{schemaPath}'.");

        using var schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath));
        var root = schemaDoc.RootElement;
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", root.GetProperty("$schema").GetString());
        Assert.Equal("object", root.GetProperty("type").GetString());

        var required = root.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray();
        foreach (var reqField in new[] { "BacklogType", "JiraStage", "Title", "AcceptanceCriteria", "FormattedMarkdown" })
        {
            Assert.Contains(reqField, required);
        }

        var props = root.GetProperty("properties");
        var priorityEnum = props.GetProperty("Priority").GetProperty("enum").EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Null ? null : e.GetString()).ToArray();
        Assert.Contains("P0", priorityEnum);
        Assert.Contains("P1", priorityEnum);
        Assert.Contains("P2", priorityEnum);
        Assert.Contains("P3", priorityEnum);

        var metadataObj = props.GetProperty("Metadata");
        Assert.False(metadataObj.GetProperty("additionalProperties").GetBoolean());
        var metaProps = metadataObj.GetProperty("properties");
        foreach (var metaField in new[] { "schemaVersion", "generatedAtUtc", "provider", "model", "promptSource", "promptHash" })
        {
            Assert.True(metaProps.TryGetProperty(metaField, out _), $"Expected Metadata.{metaField} in schemas/ticket.schema.json.");
        }
    }

    [Fact]
    public void GeneratedTicketJson_PopulatesVersionedMetadataEnvelope_MatchesSchema_AndContainsZeroSecrets()
    {
        const string injectedSecret = "AIzaSyTicketSchemaSecret7788";
        var fixedNow = new DateTimeOffset(2026, 12, 16, 18, 30, 0, TimeSpan.Zero);
        var fixedTime = new FixedTimeProvider(fixedNow);
        var collector = new RawDataCollector(environmentReader: _ => null);
        var promptService = new PromptTemplateService();
        var orchestrator = new AiModelOrchestrator();
        var formatter = new JiraBacklogFormatter();
        var runtimeEnv = new RuntimeEnvironmentService();
        var secretProvider = new GeminiSecretProvider(key => key == GeminiSecretProvider.PrimaryEnvVar ? injectedSecret : null, (_, _) => { });
        var providerOrchestrator = new AiProviderOrchestrator(environmentReader: key => key == GeminiSecretProvider.PrimaryEnvVar ? injectedSecret : null);

        var workflow = new AiUserStoryWorkItemFlow(
            collector,
            promptService,
            orchestrator,
            formatter,
            runtimeEnv,
            secretProvider,
            providerOrchestrator: providerOrchestrator,
            timeProvider: fixedTime);

        var outputDir = Path.Combine(_tempWorkspaceRoot, "out");
        using var input = new StringReader(string.Empty);
        using var output = new StringWriter();

        var ticket = workflow.Execute(
            new WorkflowOptions(
                InputFilePath: Path.Combine(RepositoryRoot, "samples", "raw-notes.txt"),
                PromptFilePath: PromptTemplateService.DefaultPromptFilePath,
                ProviderInput: "gemini",
                BacklogTypeInput: "01",
                OutputDirectory: outputDir,
                NonInteractive: true,
                JsonFileOut: true,
                GeminiLive: false,
                WorkspaceRoot: _tempWorkspaceRoot,
                GoalTitle: "Publish Versioned Ticket Schema"),
            input,
            output);

        Assert.NotNull(ticket.Metadata);
        Assert.Equal(TicketMetadata.CurrentSchemaVersion, ticket.Metadata.SchemaVersion);
        Assert.Equal(fixedNow, ticket.Metadata.GeneratedAtUtc);
        Assert.Equal("gemini", ticket.Metadata.Provider);
        Assert.False(string.IsNullOrWhiteSpace(ticket.Metadata.Model));
        Assert.Equal("prompts/prompt-goal-type01.md", ticket.Metadata.PromptSource);
        Assert.Matches("^[a-f0-9]{64}$", ticket.Metadata.PromptHash);

        var jsonFiles = Directory.GetFiles(outputDir, "*.json", SearchOption.TopDirectoryOnly);
        Assert.Single(jsonFiles);
        var rawJson = File.ReadAllText(jsonFiles[0]);
        Assert.DoesNotContain(injectedSecret, rawJson);
        Assert.DoesNotContain("AIzaSy", rawJson);

        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;
        Assert.Equal("Type01", root.GetProperty("BacklogType").GetString());
        Assert.Equal("complete", root.GetProperty("JiraStage").GetString());
        Assert.False(root.TryGetProperty("Priority", out _), "Unclassified Priority should stay omitted when null.");

        var meta = root.GetProperty("Metadata");
        Assert.Equal("1.0.0", meta.GetProperty("schemaVersion").GetString());
        Assert.True(DateTimeOffset.TryParse(meta.GetProperty("generatedAtUtc").GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _));
        Assert.Equal("gemini", meta.GetProperty("provider").GetString());
        Assert.False(string.IsNullOrWhiteSpace(meta.GetProperty("model").GetString()));
        Assert.Equal("prompts/prompt-goal-type01.md", meta.GetProperty("promptSource").GetString());
        Assert.Matches("^[a-f0-9]{64}$", meta.GetProperty("promptHash").GetString() ?? string.Empty);

        Assert.True(AiUserStoryWorkItemFlow.TryDeserializeTicketJson(rawJson, out var roundTripped));
        Assert.NotNull(roundTripped);
        Assert.Equal(ticket.Title, roundTripped.Title);
        Assert.NotNull(roundTripped.Metadata);
        Assert.Equal(ticket.Metadata.PromptHash, roundTripped.Metadata.PromptHash);
    }

    [Fact]
    public void TryDeserializeTicketJson_RemainsBackwardCompatible_WithLegacyExportsWithoutMetadataOrPriority()
    {
        const string legacyTicketJson = """
            {
              "BacklogType": "Type02",
              "JiraStage": "schedule",
              "Title": "Legacy v1.1 Ticket Without Metadata",
              "Description": "**Objective:** Keep reading legacy exports cleanly.",
              "UserStory": null,
              "AcceptanceCriteria": [],
              "FormattedMarkdown": "# [Jira - schedule (Type02)] Legacy v1.1 Ticket Without Metadata\n\n## Description\n**Objective:** Keep reading legacy exports cleanly.",
              "Alternatives": null
            }
            """;

        Assert.True(AiUserStoryWorkItemFlow.TryDeserializeTicketJson(legacyTicketJson, out var legacyTicket));
        Assert.NotNull(legacyTicket);
        Assert.Equal(BacklogType.Type02, legacyTicket.BacklogType);
        Assert.Equal("Legacy v1.1 Ticket Without Metadata", legacyTicket.Title);
        Assert.Null(legacyTicket.Priority);
        Assert.Null(legacyTicket.Metadata);

        const string versionedWithPriorityJson = """
            {
              "BacklogType": "Type01",
              "JiraStage": "complete",
              "Title": "Prioritized Versioned Ticket",
              "Description": "**Objective:** Enforce priority P1 and versioned provenance.",
              "UserStory": "As an SRE, I want provenance on every ticket, so that audits stay traceable.",
              "AcceptanceCriteria": [
                {
                  "Given": "A P1 ticket with Metadata is serialized",
                  "When": "TryDeserializeTicketJson loads the export",
                  "Then": "Priority and Metadata deserialize faithfully"
                }
              ],
              "FormattedMarkdown": "# [Jira - complete (Type01)] Prioritized Versioned Ticket",
              "Priority": "P1",
              "Metadata": {
                "schemaVersion": "1.0.0",
                "generatedAtUtc": "2026-12-16T18:30:00Z",
                "provider": "openai",
                "model": "gpt-4o",
                "promptSource": "prompts/prompt-goal-type01.md",
                "promptHash": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
              }
            }
            """;

        Assert.True(AiUserStoryWorkItemFlow.TryDeserializeTicketJson(versionedWithPriorityJson, out var v2Ticket));
        Assert.NotNull(v2Ticket);
        Assert.Equal(TicketPriority.P1, v2Ticket.Priority);
        Assert.NotNull(v2Ticket.Metadata);
        Assert.Equal("1.0.0", v2Ticket.Metadata.SchemaVersion);
        Assert.Equal("openai", v2Ticket.Metadata.Provider);
        Assert.Equal("gpt-4o", v2Ticket.Metadata.Model);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
