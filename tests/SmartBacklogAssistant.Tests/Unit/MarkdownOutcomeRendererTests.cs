using SmartBacklogAssistant.Services;

namespace SmartBacklogAssistant.Tests.Unit;

public sealed class MarkdownOutcomeRendererTests
{
    [Fact]
    public void WriteOutcomeTable_RendersSingleTwoColumnTableFromMarkdownWithAlignedBorders()
    {
        var markdown = """
            # [Jira - schedule (Type02)] Check Geocaching 2026 hiding movie theme

            ## Description
            **Objective:** Verify official rules and dates.
            **Suggested Actions:**
            * Gather official rules and dates
            * Check open questions

            ## Title & Description Alternatives
            1. **[Action & Delivery] Verify & Document Theme** — Audit official rules and dates.
            2. **[User Value / Story] Align Theme Criteria** — Frame user success criteria.
            """;

        using var writer = new StringWriter();
        var color = new ConsoleColorWriter(writer, enableColor: false);

        MarkdownOutcomeRenderer.WriteOutcomeTable(
            color,
            [markdown],
            supplementalUserStory: "As a stakeholder, I want theme rules verified so that plans align.");

        var rendered = writer.ToString().Replace("\r\n", "\n");
        var tableLines = rendered
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => l.StartsWith('┌') || l.StartsWith('├') || l.StartsWith('│') || l.StartsWith('└'))
            .ToArray();

        Assert.True(tableLines.Length >= 8);
        Assert.StartsWith("┌", tableLines[0]);
        Assert.EndsWith("┐", tableLines[0]);
        Assert.StartsWith("└", tableLines[^1]);
        Assert.EndsWith("┘", tableLines[^1]);

        var width = tableLines[0].Length;
        Assert.All(tableLines, line => Assert.Equal(width, line.Length));
        Assert.Contains("Stage / Type", rendered);
        Assert.Contains("schedule (Type02)", rendered);
        Assert.Contains("Check Geocaching 2026 hiding movie theme", rendered);
        Assert.DoesNotContain("# [Jira -", rendered);
        Assert.DoesNotContain("**Objective:**", rendered);
        Assert.Contains("Objective: Verify official rules and dates.", rendered);
        Assert.Contains("User Story", rendered);
        Assert.Contains("Description", rendered);
        Assert.Contains("1. Gather official rules and dates", rendered);
        Assert.Contains("2. Check open questions", rendered);
        Assert.Contains("Alternatives", rendered);

        var objIdx = Array.FindIndex(tableLines, l => l.Contains("Objective: Verify official rules and dates."));
        var actionsHeaderIdx = Array.FindIndex(tableLines, l => l.Contains("Suggested Actions"));
        Assert.True(actionsHeaderIdx >= objIdx + 3);
        Assert.DoesNotContain("Suggested Actions:", rendered);
        Assert.True(string.IsNullOrWhiteSpace(tableLines[actionsHeaderIdx - 2].Split('│')[2]));
        Assert.Contains(new string('─', 20), tableLines[actionsHeaderIdx - 1]);
    }

    [Fact]
    public void BuildTableRows_WithType01AcceptanceCriteria_FormatsCleanScenarioAndGivenWhenThenLines()
    {
        var markdown = """
            # [Jira - complete (Type01)] Simplify CLI output format

            ## User Story
            As an operator, I want a simpler CLI output format, so that tables are scannable.

            ## Description
            **Objective:** Simplify Type01 and Type02 output tables.
            * Strip redundant Markdown syntax from cells

            ## Acceptance Criteria (Given / When / Then)
            ### Scenario 1
            - **Given** A user runs draft with Type01
            - **When** The table renders in the terminal
            - **Then** Clean Scenario and Given/When/Then lines appear without raw markers
            """;

        var rows = MarkdownOutcomeRenderer.BuildTableRows([markdown]);

        Assert.Equal("complete (Type01)", rows.Single(r => r.Section == "Stage / Type").Content);
        Assert.Equal("Simplify CLI output format", rows.Single(r => r.Section == "Title").Content);
        var acceptance = rows.Single(r => r.Section == "Acceptance").Content;
        Assert.Contains("Scenario 1:", acceptance);
        Assert.Contains("Given A user runs draft with Type01", acceptance);
        Assert.Contains("When The table renders in the terminal", acceptance);
        Assert.Contains("Then Clean Scenario and Given/When/Then lines appear without raw markers", acceptance);
        Assert.DoesNotContain("###", acceptance);
        Assert.DoesNotContain("**", acceptance);
    }

    [Fact]
    public void RenderRawTableTextAndRenderMarkdownText_PreserveTableNewlinesBulletsAndMarkdown()
    {
        var markdown = """
            # [Jira - schedule (Type02)] Plan Canary Rollout

            ## Description
            **Objective:** Roll out service safely.
            **Suggested Actions:**
            * Enable canary routing
            * Monitor latency metrics
            """;

        var rawText = MarkdownOutcomeRenderer.RenderRawTableText([markdown]);
        var mdText = MarkdownOutcomeRenderer.RenderMarkdownText([markdown]);

        Assert.Contains("┌", rawText);
        Assert.Contains("\n", rawText);
        Assert.Contains("1. Enable canary routing", rawText);
        Assert.Contains("2. Monitor latency metrics", rawText);
        Assert.DoesNotContain("\u001b[", rawText, StringComparison.Ordinal);

        Assert.StartsWith("# [Jira - schedule (Type02)] Plan Canary Rollout", mdText);
        Assert.Contains("* Enable canary routing", mdText);
        Assert.DoesNotContain("┌", mdText);
    }

    [Fact]
    public void BuildTableRows_WithCombinedType01AndType02_DeduplicatesAlternativesInOneTable()
    {
        var type01 = """
            # [Jira - complete (Type01)] Enable SSO Login

            ## User Story
            As an admin, I want SSO so that users sign in securely.

            ## Acceptance Criteria (Given / When / Then)
            ### Scenario 1
            - **Given** IdP is configured
            - **When** User logs in
            - **Then** Session opens

            ## Title & Description Alternatives
            1. **[Action & Delivery] Enable SSO** — Ship OIDC integration.
            """;

        var type02 = """
            # [Jira - schedule (Type02)] Enable SSO Login

            ## Description
            **Objective:** Deliver OIDC SSO integration.
            * Configure IdP metadata

            ## Title & Description Alternatives
            1. **[Action & Delivery] Enable SSO** — Ship OIDC integration.
            """;

        var rows = MarkdownOutcomeRenderer.BuildTableRows([type01, type02]);

        Assert.Single(rows, r => r.Section == "Alternatives");
        Assert.Contains(rows, r => r.Section == "Type01");
        Assert.Contains(rows, r => r.Section == "Type02");
        Assert.Contains(rows, r => r.Section == "Acceptance");
        Assert.Contains(rows, r => r.Section == "Description");
    }

    [Fact]
    public void RenderCleanPlainTextAndExtractSelectableItems_StripBordersMarkdownAndExposeAllFields()
    {
        var markdown = """
            # [Jira - complete (Type01)] Enable OAuth2 PKCE Login

            ## User Story
            As a **mobile user**, I want `PKCE` login so that sessions stay secure.

            ## Description
            **Objective:** Replace implicit flow with PKCE.
            * Configure `code_challenge` verifier

            ## Acceptance Criteria (Given / When / Then)
            ### Scenario 1
            - **Given** User opens login
            - **When** Authorization completes
            - **Then** Token rotates cleanly

            ## Title & Description Alternatives
            1. **[Action & Delivery] Ship OAuth2 PKCE** — Deliver PKCE auth flow.
            2. **[User Value / Story] Secure Mobile Sign-In** — Protect mobile users with PKCE.
            """;

        var cleanText = MarkdownOutcomeRenderer.RenderCleanPlainText([markdown]);
        Assert.DoesNotContain("┌", cleanText);
        Assert.DoesNotContain("**", cleanText);
        Assert.DoesNotContain("`", cleanText);
        Assert.DoesNotContain("# ", cleanText);
        Assert.Contains("Title: Enable OAuth2 PKCE Login", cleanText);
        Assert.Contains("As a mobile user, I want PKCE login so that sessions stay secure.", cleanText);
        Assert.Contains("* Configure code_challenge verifier", cleanText);

        var items = MarkdownOutcomeRenderer.ExtractSelectableItems([markdown]);
        Assert.Equal("raw", items[0].Id);
        Assert.Equal("md", items[1].Id);
        Assert.Equal("clean", items[2].Id);
        Assert.Equal("simple", items[3].Id);
        Assert.Equal("Enable OAuth2 PKCE Login\n---\nObjective: Replace implicit flow with PKCE.\n* Configure code_challenge verifier", items[3].Value);
        Assert.Equal("Enable OAuth2 PKCE Login", items.Single(i => i.Id == "title").Value);
        Assert.Equal("As a mobile user, I want PKCE login so that sessions stay secure.", items.Single(i => i.Id == "story").Value);
        Assert.Contains("Objective: Replace implicit flow with PKCE.", items.Single(i => i.Id == "desc").Value);
        Assert.Contains("Scenario 1", items.Single(i => i.Id == "ac").Value);
        Assert.Contains("Ship OAuth2 PKCE\nDeliver PKCE auth flow.", items.Single(i => i.Id == "alt1").Value);
        Assert.Contains("Secure Mobile Sign-In\nProtect mobile users with PKCE.", items.Single(i => i.Id == "alt2").Value);
    }

    [Fact]
    public void InteractiveSelector_FuzzyMatchesOutputItemsAndFilePaths()
    {
        var markdown = """
            # [Jira - schedule (Type02)] Plan Canary Rollout

            ## Description
            **Objective:** Roll out service safely.
            """;
        var items = MarkdownOutcomeRenderer.ExtractSelectableItems([markdown]);

        var cleanMatch = InteractiveSelector.FilterOutputItems(items, "clean");
        Assert.Single(cleanMatch);
        Assert.Equal("clean", cleanMatch[0].Id);

        var titleMatch = InteractiveSelector.FilterOutputItems(items, "ttl");
        Assert.Contains(titleMatch, m => m.Id == "title");

        var files = new[]
        {
            @"c:\out\type01-oauth2-pkce.md",
            @"c:\out\type02-canary-rollout.md",
            @"c:\out\jira-backlog-item.md"
        };

        var fileMatches = InteractiveSelector.FilterFilePaths(files, "cnry");
        var matchedFile = Assert.Single(fileMatches);
        Assert.EndsWith("type02-canary-rollout.md", matchedFile);
    }

    [Fact]
    public void ReconstructOutcomeFromMarkdown_RestoresType01ScenariosAndType02Fields()
    {
        var type01Markdown = """
            # [User Story (Type01)] Improve Onboarding Checklist

            ## Context / Overview
            Streamline first-run workspace setup and defaults.

            ## Story
            **As a** CLI user
            **I want** guided workspace initialization
            **So that** drafts succeed without manual setup

            ## Acceptance Scenarios
            1. **Scenario 1: Missing directories**
               - **Given** a fresh workspace
               - **When** the user launches the wizard
               - **Then** `./in` and `./out` are created automatically
            2. **Scenario 2: Saved default verbosity**
               - **Given** `settings.json` sets minimalistic mode
               - **When** a draft runs
               - **Then** compact descriptions are used

            ## Title & Description Alternatives
            1. **[Action & Delivery] Streamline Workspace Bootstrap** — Automatically prepare `./in` and `./out`.
            """;

        var (type01Kind, type01Outcome) = MarkdownOutcomeRenderer.ReconstructOutcomeFromMarkdown(type01Markdown);

        Assert.Equal(SmartBacklogAssistant.Domain.BacklogType.Type01, type01Kind);
        Assert.Equal("Improve Onboarding Checklist", type01Outcome.Title);
        Assert.Contains("CLI user", type01Outcome.UserStory);
        Assert.Contains("guided workspace initialization", type01Outcome.UserStory);
        Assert.Equal(2, type01Outcome.Scenarios.Count);
        Assert.Equal("a fresh workspace", type01Outcome.Scenarios[0].Given);
        Assert.Equal("the user launches the wizard", type01Outcome.Scenarios[0].When);
        Assert.Equal("`./in` and `./out` are created automatically", type01Outcome.Scenarios[0].Then);
        Assert.NotNull(type01Outcome.Alternatives);
        Assert.Single(type01Outcome.Alternatives!);

        var type02Markdown = """
            # [Jira - schedule (Type02)] Check Geocaching 2026 hiding movie theme

            ## Description
            **Objective:** Verify official rules and dates.
            **Suggested Actions:**
            * Gather official rules and dates
            * Confirm release timeline
            """;

        var (type02Kind, type02Outcome) = MarkdownOutcomeRenderer.ReconstructOutcomeFromMarkdown(type02Markdown);

        Assert.Equal(SmartBacklogAssistant.Domain.BacklogType.Type02, type02Kind);
        Assert.Equal("Check Geocaching 2026 hiding movie theme", type02Outcome.Title);
        Assert.Contains("Objective:", type02Outcome.Description);
        Assert.Contains("Gather official rules and dates", type02Outcome.Description);
    }

    [Fact]
    public void WriteOutcomeTable_WithSimplifiedMode_UsesConciseOutcomeTitleAndOmitsRedundantChrome()
    {
        var markdown = """
            # [Jira - schedule (Type02)] Simplify Outcome Header

            ## Description
            **Objective:** Keep rendered output readable and uncluttered.
            """;

        using var writer = new StringWriter();
        var color = new ConsoleColorWriter(writer, enableColor: false);

        MarkdownOutcomeRenderer.WriteOutcomeTable(
            color,
            [markdown],
            includeAlternatives: false,
            simplified: true);

        var rendered = writer.ToString().Replace("\r\n", "\n");
        Assert.Contains("Outcome (schedule (Type02))", rendered);
        Assert.Contains("Title", rendered);
        Assert.Contains("Simplify Outcome Header", rendered);
        Assert.Contains("Objective: Keep rendered output readable and uncluttered.", rendered);
        Assert.DoesNotContain("Smart Backlog Assistant — Markdown Outcome", rendered);
        Assert.DoesNotContain("Markdown Content", rendered);
        Assert.DoesNotContain("Stage / Type", rendered);
        Assert.DoesNotContain("Provider Badge:", rendered);
    }

    [Fact]
    public void WriteOutcomeTable_WithSuggestedActions_RendersBlankLineInCellSeparatorAndNumberedActionList()
    {
        var markdown = """
            # [Jira - complete (Type01)] Improve Suggested Actions Presentation

            ## User Story
            As a reviewer, I want Suggested Actions clearly separated and numbered, so that steps are easy to read.

            ## Description
            **Objective:** Clarify Suggested Actions layout across terminal and clean text exports.

            ## Suggested Actions
            * Add a blank line above Suggested Actions
            - Render a horizontal separator inside the Description table cell
            • Convert bulleted actions into a numbered list

            ## Acceptance Criteria (Given / When / Then)
            ### Scenario 1
            - **Given** An outcome includes a Suggested Actions list
            - **When** The outcome renders in the terminal table
            - **Then** A blank line, horizontal separator, and numbered items appear
            """;

        using var writer = new StringWriter();
        var color = new ConsoleColorWriter(writer, enableColor: false);
        MarkdownOutcomeRenderer.WriteOutcomeTable(color, [markdown], simplified: true);

        var rendered = writer.ToString().Replace("\r\n", "\n");
        var lines = rendered.Split('\n');
        var tableWidth = lines.First(l => l.StartsWith('┌')).Length;

        var headerIdx = Array.FindIndex(lines, l => l.Contains("Suggested Actions", StringComparison.Ordinal) &&
                                                  !l.Contains("Presentation", StringComparison.Ordinal) &&
                                                  !l.Contains("clearly separated", StringComparison.Ordinal) &&
                                                  !l.Contains("layout across", StringComparison.Ordinal) &&
                                                  !l.Contains("Add a blank line", StringComparison.Ordinal) &&
                                                  !l.Contains("list", StringComparison.Ordinal));
        var objIdx = Array.FindIndex(lines, l => l.Contains("Clarify Suggested Actions", StringComparison.Ordinal));
        Assert.True(headerIdx >= objIdx + 3);
        Assert.DoesNotContain("Suggested Actions:", rendered);

        var blankRowIdx = headerIdx - 2;
        Assert.StartsWith("│", lines[blankRowIdx]);
        Assert.True(string.IsNullOrWhiteSpace(lines[blankRowIdx].Split('│')[2]));

        var sepIdx = headerIdx - 1;
        Assert.StartsWith("│", lines[sepIdx]);
        Assert.Equal(tableWidth, lines[sepIdx].Length);
        Assert.Contains(new string('─', 20), lines[sepIdx]);

        Assert.Contains("1. Add a blank line above Suggested Actions", rendered);
        Assert.Contains("2. Render a horizontal separator inside the Description table cell", rendered);
        Assert.Contains("3. Convert bulleted actions into a numbered list", rendered);

        var simpleText = MarkdownOutcomeRenderer.RenderSimpleUnformattedText([markdown]);
        Assert.Contains("\n\nSuggested Actions\n1. Add a blank line above Suggested Actions\n2. Render a horizontal separator inside the Description table cell\n3. Convert bulleted actions into a numbered list", simpleText);

        var cleanText = MarkdownOutcomeRenderer.RenderCleanPlainText([markdown]);
        Assert.Contains("Objective: Clarify Suggested Actions layout across terminal and clean text exports.\n\nSuggested Actions\n1. Add a blank line above Suggested Actions\n2. Render a horizontal separator inside the Description table cell\n3. Convert bulleted actions into a numbered list", cleanText);

        var (reconstructedType, reconstructedOutcome) = MarkdownOutcomeRenderer.ReconstructOutcomeFromMarkdown(markdown);
        Assert.Equal(SmartBacklogAssistant.Domain.BacklogType.Type01, reconstructedType);
        Assert.Contains("## Suggested Actions", reconstructedOutcome.Description);
        Assert.Contains("* Add a blank line above Suggested Actions", reconstructedOutcome.Description);
    }
}
