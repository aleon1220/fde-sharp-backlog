using System.Text;
using SmartBacklogAssistant.Domain;

namespace SmartBacklogAssistant.Services;

/// <summary>
/// Parses generated or saved Jira backlog Markdown documents and renders them
/// into one unified 2-column colored CLI table, plus raw-text and Markdown clipboard outputs.
/// </summary>
public static class MarkdownOutcomeRenderer
{
    private const string InCellHorizontalRuleToken = "\u001f__SBA_IN_CELL_RULE__";

    public sealed record ParsedMarkdownOutcome(
        string? StageLabel,
        string? TitleLine,
        IReadOnlyList<(string Section, string Content)> Sections,
        string? Priority = null);

    public sealed record OutcomeTableRow(
        string Section,
        string Content,
        bool DividerBefore = false,
        ConsoleColor? OverrideTextColor = null);

    public sealed record SelectableOutputItem(
        string NumberKey,
        string Id,
        string Label,
        string CopyBadgeLabel,
        string Value,
        string PreviewSummary,
        IReadOnlyList<string> Aliases);

    public static ParsedMarkdownOutcome ParseMarkdown(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return new ParsedMarkdownOutcome(null, null, []);
        }

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        string? titleLine = null;
        string? stageLabel = null;
        string? priority = null;
        var sections = new List<(string Section, string Content)>();
        var currentSection = string.Empty;
        var currentLines = new List<string>();
        var bodyLinesBeforeHeading = new List<string>();

        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd();
            if (titleLine is null && line.StartsWith("# ", StringComparison.Ordinal))
            {
                titleLine = line;
                stageLabel = ExtractStageLabel(line);
                continue;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (!string.IsNullOrEmpty(currentSection) && IsSuggestedActionsHeaderLine(line[3..].Trim()))
                {
                    currentLines.Add(line);
                    continue;
                }

                FlushSection(sections, currentSection, currentLines);
                currentSection = MapHeadingToSectionName(line[3..].Trim());
                currentLines.Clear();
                continue;
            }

            if (string.IsNullOrEmpty(currentSection))
            {
                var trimmedHeaderLine = line.Replace("**", string.Empty, StringComparison.Ordinal).Trim();
                if (priority is null && trimmedHeaderLine.StartsWith("Priority:", StringComparison.OrdinalIgnoreCase))
                {
                    var rawPriority = trimmedHeaderLine["Priority:".Length..].Trim();
                    if (!string.IsNullOrWhiteSpace(rawPriority))
                    {
                        priority = rawPriority.ToUpperInvariant();
                        continue;
                    }
                }

                if (!string.IsNullOrWhiteSpace(line) || bodyLinesBeforeHeading.Count > 0)
                {
                    bodyLinesBeforeHeading.Add(line);
                }
            }
            else
            {
                currentLines.Add(line);
            }
        }

        FlushSection(sections, currentSection, currentLines);

        if (sections.Count == 0 && bodyLinesBeforeHeading.Count > 0)
        {
            var body = TrimBlankLines(bodyLinesBeforeHeading);
            if (!string.IsNullOrWhiteSpace(body))
            {
                sections.Add(("Content", body));
            }
        }

        return new ParsedMarkdownOutcome(stageLabel, titleLine, sections, priority);
    }

    private static bool IsSuggestedActionsHeaderLine(string text) =>
        text.TrimStart('#', ' ')
            .Replace("**", string.Empty, StringComparison.Ordinal)
            .Trim()
            .TrimEnd(':')
            .Equals("Suggested Actions", StringComparison.OrdinalIgnoreCase);

    public static (BacklogType BacklogType, ProcessedOutcome Outcome) ReconstructOutcomeFromMarkdown(
        string markdown,
        AiProviderType provider = AiProviderType.ManualPrompt)
    {
        var parsed = ParseMarkdown(markdown);
        var title = !string.IsNullOrWhiteSpace(parsed.TitleLine)
            ? ExtractCleanTitle(parsed.TitleLine)
            : "Saved Backlog Item";
        if (string.IsNullOrWhiteSpace(title))
        {
            title = "Saved Backlog Item";
        }

        var description = parsed.Sections
            .FirstOrDefault(s => s.Section.Equals("Description", StringComparison.OrdinalIgnoreCase)).Content
            ?? parsed.Sections.FirstOrDefault(s => s.Section.Equals("Context / Overview", StringComparison.OrdinalIgnoreCase)).Content
            ?? parsed.Sections.FirstOrDefault(s => s.Section.Equals("Content", StringComparison.OrdinalIgnoreCase)).Content
            ?? "Not specified in discovery notes.";

        var userStory = parsed.Sections
            .FirstOrDefault(s => s.Section.Equals("User Story", StringComparison.OrdinalIgnoreCase) ||
                                 s.Section.Equals("Story", StringComparison.OrdinalIgnoreCase)).Content
            ?? "Not specified in discovery notes.";

        var acceptanceContent = parsed.Sections
            .FirstOrDefault(s => s.Section.Equals("Acceptance", StringComparison.OrdinalIgnoreCase)).Content;
        var scenarios = string.IsNullOrWhiteSpace(acceptanceContent)
            ? Array.Empty<GherkinScenario>()
            : ParseScenarios(acceptanceContent);

        var alternativesContent = parsed.Sections
            .FirstOrDefault(s => s.Section.Equals("Alternatives", StringComparison.OrdinalIgnoreCase)).Content;
        var alternatives = string.IsNullOrWhiteSpace(alternativesContent)
            ? null
            : ParseAlternatives(alternativesContent)
                .Select(a => new DraftAlternative(
                    string.IsNullOrWhiteSpace(a.Angle) ? "Alternative" : a.Angle,
                    a.Title,
                    a.Description))
                .ToArray();

        var headerHint = $"{parsed.StageLabel} {parsed.TitleLine}";
        var backlogType = (headerHint.Contains("Type02", StringComparison.OrdinalIgnoreCase) ||
                           headerHint.Contains("schedule", StringComparison.OrdinalIgnoreCase))
            ? BacklogType.Type02
            : (headerHint.Contains("Type01", StringComparison.OrdinalIgnoreCase) ||
               headerHint.Contains("complete", StringComparison.OrdinalIgnoreCase) ||
               headerHint.Contains("User Story", StringComparison.OrdinalIgnoreCase))
                ? BacklogType.Type01
                : scenarios.Count > 0 || !userStory.Equals("Not specified in discovery notes.", StringComparison.OrdinalIgnoreCase)
                    ? BacklogType.Type01
                    : BacklogType.Type02;

        var outcome = new ProcessedOutcome(
            ProviderUsed: provider,
            RenderedPrompt: "Loaded from saved Markdown",
            GuidanceMessage: "Loaded saved Markdown outcome into Wizard Orchestrator.",
            Title: title,
            Description: description,
            UserStory: userStory,
            Scenarios: scenarios,
            Alternatives: alternatives is { Length: > 0 } ? alternatives : null,
            Priority: AiModelOrchestrator.TryParsePriority(parsed.Priority));

        return (backlogType, outcome);
    }

    private static IReadOnlyList<GherkinScenario> ParseScenarios(string acceptanceContent)
    {
        var lines = acceptanceContent.Replace("\r\n", "\n").Split('\n');
        var scenarios = new List<GherkinScenario>();
        string? given = null;
        string? when = null;
        string? then = null;

        void FlushScenario()
        {
            if (!string.IsNullOrWhiteSpace(given) || !string.IsNullOrWhiteSpace(when) || !string.IsNullOrWhiteSpace(then))
            {
                scenarios.Add(new GherkinScenario(
                    given ?? "Not specified in discovery notes.",
                    when ?? "Not specified in discovery notes.",
                    then ?? "Not specified in discovery notes."));
            }

            given = null;
            when = null;
            then = null;
        }

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
            {
                continue;
            }

            if (line.StartsWith("###", StringComparison.Ordinal) ||
                (line.StartsWith("Scenario ", StringComparison.OrdinalIgnoreCase) && line.EndsWith(':')))
            {
                FlushScenario();
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal) ||
                line.StartsWith("* ", StringComparison.Ordinal) ||
                line.StartsWith("• ", StringComparison.Ordinal))
            {
                line = line[2..].TrimStart();
            }

            line = line.Replace("**", string.Empty, StringComparison.Ordinal).Trim();

            if (line.StartsWith("Given ", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(given) || !string.IsNullOrWhiteSpace(when) || !string.IsNullOrWhiteSpace(then))
                {
                    FlushScenario();
                }

                given = line["Given ".Length..].Trim();
            }
            else if (line.StartsWith("When ", StringComparison.OrdinalIgnoreCase))
            {
                when = line["When ".Length..].Trim();
            }
            else if (line.StartsWith("Then ", StringComparison.OrdinalIgnoreCase))
            {
                then = line["Then ".Length..].Trim();
            }
        }

        FlushScenario();
        return scenarios;
    }

    public static IReadOnlyList<OutcomeTableRow> BuildTableRows(
        IReadOnlyList<string> markdownDocuments,
        string? supplementalUserStory = null,
        string? supplementalDescription = null,
        bool includeAlternatives = true,
        bool omitStageRow = false)
    {
        ArgumentNullException.ThrowIfNull(markdownDocuments);

        var rows = new List<OutcomeTableRow>();
        string? sharedAlternatives = null;
        var addedSupplementalStory = false;
        var addedSupplementalDescription = false;
        var parsedDocs = markdownDocuments.Select(ParseMarkdown).ToArray();

        if (!omitStageRow && parsedDocs.Length > 1)
        {
            var combinedStages = parsedDocs
                .Select(p => p.StageLabel)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (combinedStages.Length > 0)
            {
                rows.Add(new OutcomeTableRow("Stage / Type", string.Join(" + ", combinedStages), OverrideTextColor: ConsoleColor.Green));
            }
        }

        for (var docIndex = 0; docIndex < parsedDocs.Length; docIndex++)
        {
            var parsed = parsedDocs[docIndex];
            var isFirstDoc = docIndex == 0;

            if (!omitStageRow && parsedDocs.Length == 1 && !string.IsNullOrWhiteSpace(parsed.StageLabel))
            {
                rows.Add(new OutcomeTableRow("Stage / Type", parsed.StageLabel, OverrideTextColor: ConsoleColor.Green));
            }

            if (!string.IsNullOrWhiteSpace(parsed.TitleLine))
            {
                var titleSection = parsedDocs.Length > 1
                    ? ResolveMultiDocTitleSection(parsed.StageLabel, docIndex)
                    : "Title";
                var cleanTitle = ExtractCleanTitle(parsed.TitleLine);
                rows.Add(new OutcomeTableRow(
                    titleSection,
                    cleanTitle,
                    DividerBefore: !isFirstDoc,
                    OverrideTextColor: ConsoleColor.Cyan));
            }

            if (!string.IsNullOrWhiteSpace(parsed.Priority))
            {
                var priorityColor = parsed.Priority.Trim().ToUpperInvariant() switch
                {
                    "P0" => ConsoleColor.Red,
                    "P1" => ConsoleColor.Yellow,
                    "P2" => ConsoleColor.Cyan,
                    _ => ConsoleColor.DarkGray
                };
                rows.Add(new OutcomeTableRow("Priority", parsed.Priority.Trim().ToUpperInvariant(), OverrideTextColor: priorityColor));
            }

            var hasUserStorySection = parsed.Sections.Any(s => s.Section.Equals("User Story", StringComparison.OrdinalIgnoreCase));
            var hasDescriptionSection = parsed.Sections.Any(s => s.Section.Equals("Description", StringComparison.OrdinalIgnoreCase));

            if (!addedSupplementalStory &&
                !hasUserStorySection &&
                IsMeaningfulSupplemental(supplementalUserStory))
            {
                rows.Add(new OutcomeTableRow("User Story", StripMarkdownFormatting(supplementalUserStory!.Trim()), DividerBefore: true));
                addedSupplementalStory = true;
            }

            if (!addedSupplementalDescription &&
                parsedDocs.Length == 1 &&
                !hasDescriptionSection &&
                IsMeaningfulSupplemental(supplementalDescription))
            {
                rows.Add(new OutcomeTableRow("Description", FormatSectionForTable("Description", supplementalDescription!.Trim()), DividerBefore: true));
                addedSupplementalDescription = true;
            }

            foreach (var (section, content) in parsed.Sections)
            {
                if (section.Equals("Alternatives", StringComparison.OrdinalIgnoreCase))
                {
                    sharedAlternatives ??= FormatSectionForTable(section, content);
                    continue;
                }

                if (section.Equals("User Story", StringComparison.OrdinalIgnoreCase))
                {
                    if (addedSupplementalStory)
                    {
                        continue;
                    }

                    addedSupplementalStory = true;
                }

                if (section.Equals("Description", StringComparison.OrdinalIgnoreCase))
                {
                    if (addedSupplementalDescription)
                    {
                        continue;
                    }

                    addedSupplementalDescription = true;
                }

                rows.Add(new OutcomeTableRow(
                    section,
                    FormatSectionForTable(section, content),
                    DividerBefore: rows.Count > 0));
            }
        }

        if (includeAlternatives && !string.IsNullOrWhiteSpace(sharedAlternatives))
        {
            rows.Add(new OutcomeTableRow("Alternatives", sharedAlternatives, DividerBefore: rows.Count > 0));
        }

        return rows;
    }

    public static void WriteOutcomeTable(
        ConsoleColorWriter color,
        IReadOnlyList<string> markdownDocuments,
        string? supplementalUserStory = null,
        string? supplementalDescription = null,
        string tableTitle = "Smart Backlog Assistant — Markdown Outcome",
        bool includeAlternatives = true,
        AiProviderType? provider = null,
        bool simplified = false)
    {
        ArgumentNullException.ThrowIfNull(color);
        ArgumentNullException.ThrowIfNull(markdownDocuments);

        var rows = BuildTableRows(
            markdownDocuments,
            supplementalUserStory,
            supplementalDescription,
            includeAlternatives,
            omitStageRow: simplified);
        if (rows.Count == 0)
        {
            return;
        }

        using var _ = color.BeginBatch();

        var effectiveTitle = tableTitle;
        if (simplified && string.Equals(tableTitle, "Smart Backlog Assistant — Markdown Outcome", StringComparison.Ordinal))
        {
            var stages = markdownDocuments
                .Select(ParseMarkdown)
                .Select(p => p.StageLabel)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            effectiveTitle = stages.Length > 0
                ? $"Outcome ({string.Join(" + ", stages)})"
                : "Outcome";
        }

        var col1Width = Math.Clamp(
            Math.Max(simplified ? 5 : "Section".Length, rows.Max(r => r.Section.Length)),
            12,
            16);
        var wrapCol2Width = ResolveColumn2Width(color.InnerWriter, col1Width);
        var preparedRows = new List<(OutcomeTableRow Row, IReadOnlyList<string> WrappedLines)>(rows.Count);
        var maxCol2LineLength = simplified ? 24 : "Markdown Content".Length;

        foreach (var row in rows)
        {
            var wrapped = WrapCellLines(row.Content, wrapCol2Width);
            foreach (var line in wrapped)
            {
                if (!string.Equals(line, InCellHorizontalRuleToken, StringComparison.Ordinal) &&
                    line.Length > maxCol2LineLength)
                {
                    maxCol2LineLength = line.Length;
                }
            }

            preparedRows.Add((row, wrapped));
        }

        var col2Width = Math.Max(wrapCol2Width, maxCol2LineLength);
        var borderColor = color.GetSubHeaderColor();
        var sectionColor = color.GetOptionKeyColor();

        var topBorder = $"┌{new string('─', col1Width + 2)}┬{new string('─', col2Width + 2)}┐";
        var midBorder = $"├{new string('─', col1Width + 2)}┼{new string('─', col2Width + 2)}┤";
        var botBorder = $"└{new string('─', col1Width + 2)}┴{new string('─', col2Width + 2)}┘";
        var ruleWidth = topBorder.Length;

        color.WriteLine();
        color.WriteHorizontalRule(ruleWidth);
        color.WriteHeader(effectiveTitle);
        if (!simplified && provider is { } activeProvider)
        {
            color.WriteColored("  Provider Badge: ", ConsoleColor.DarkGray);
            ProviderBadgeService.WriteBadge(color, activeProvider, includeDisplayName: true);
            color.WriteLine();
        }

        color.WriteLineColored(topBorder, borderColor);

        if (!simplified)
        {
            color.WriteColored("│ ", borderColor);
            color.WriteColored("Section".PadRight(col1Width), ConsoleColor.White);
            color.WriteColored(" │ ", borderColor);
            color.WriteColored("Markdown Content".PadRight(col2Width), ConsoleColor.White);
            color.WriteLineColored(" │", borderColor);
            color.WriteLineColored(midBorder, borderColor);
        }

        var firstRow = true;
        foreach (var (row, lines) in preparedRows)
        {
            if (!firstRow && row.DividerBefore)
            {
                color.WriteLineColored(midBorder, borderColor);
            }

            firstRow = false;
            var sectionLabel = TruncatePad(row.Section, col1Width);

            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var col1Text = i == 0 ? sectionLabel : new string(' ', col1Width);

                color.WriteColored("│ ", borderColor);
                color.WriteColored(col1Text, sectionColor);
                color.WriteColored(" │ ", borderColor);
                if (string.Equals(line, InCellHorizontalRuleToken, StringComparison.Ordinal))
                {
                    color.WriteColored(new string('─', col2Width), borderColor);
                }
                else
                {
                    var padding = new string(' ', Math.Max(0, col2Width - line.Length));
                    WriteStyledMarkdownCellLine(color, line, row.OverrideTextColor);
                    color.Write(padding);
                }

                color.WriteLineColored(" │", borderColor);
            }
        }

        color.WriteLineColored(botBorder, borderColor);
        color.WriteHorizontalRule(ruleWidth);
    }

    public static string RenderRawTableText(
        IReadOnlyList<string> markdownDocuments,
        string? supplementalUserStory = null,
        string? supplementalDescription = null)
    {
        using var writer = new StringWriter();
        var plainColor = new ConsoleColorWriter(writer, enableColor: false);
        WriteOutcomeTable(plainColor, markdownDocuments, supplementalUserStory, supplementalDescription);
        return writer.ToString().Replace("\r\n", "\n").Trim();
    }

    public static string RenderMarkdownText(IReadOnlyList<string> markdownDocuments)
    {
        ArgumentNullException.ThrowIfNull(markdownDocuments);

        var nonEmpty = markdownDocuments
            .Where(doc => !string.IsNullOrWhiteSpace(doc))
            .Select(doc => doc.Replace("\r\n", "\n").Trim())
            .ToArray();

        return nonEmpty.Length switch
        {
            0 => string.Empty,
            1 => nonEmpty[0],
            _ => string.Join("\n\n---\n\n", nonEmpty)
        };
    }

    public static ClipboardCopyResult CopyOutcomeToClipboard(
        IClipboardService clipboardService,
        bool asMarkdown,
        IReadOnlyList<string> markdownDocuments,
        string? supplementalUserStory,
        string? supplementalDescription,
        ConsoleColorWriter color)
    {
        ArgumentNullException.ThrowIfNull(clipboardService);
        ArgumentNullException.ThrowIfNull(markdownDocuments);
        ArgumentNullException.ThrowIfNull(color);

        if (markdownDocuments.Count == 0)
        {
            var emptyResult = new ClipboardCopyResult(false, "none", "No outcome available to copy.");
            color.WriteWarning($"  [!] {emptyResult.Message}");
            return emptyResult;
        }

        var payload = asMarkdown
            ? RenderMarkdownText(markdownDocuments)
            : RenderRawTableText(markdownDocuments, supplementalUserStory, supplementalDescription);
        var label = asMarkdown ? "Markdown outcome" : "Raw Text outcome";
        return CopyTextAndReport(clipboardService, payload, label, color);
    }

    public static ClipboardCopyResult CopySelectableItemToClipboard(
        IClipboardService clipboardService,
        SelectableOutputItem item,
        ConsoleColorWriter color)
    {
        ArgumentNullException.ThrowIfNull(clipboardService);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(color);

        if (string.IsNullOrWhiteSpace(item.Value))
        {
            var emptyResult = new ClipboardCopyResult(false, "none", $"Selected item '{item.Label}' has no content to copy.");
            color.WriteWarning($"  [!] {emptyResult.Message}");
            return emptyResult;
        }

        return CopyTextAndReport(clipboardService, item.Value, item.CopyBadgeLabel, color);
    }

    private static ClipboardCopyResult CopyTextAndReport(
        IClipboardService clipboardService,
        string payload,
        string badgeLabel,
        ConsoleColorWriter color)
    {
        var result = clipboardService.CopyText(payload);
        if (result.Succeeded)
        {
            color.WriteSuccess($"  ✓ Copied {badgeLabel} to clipboard ({result.Method}).");
        }
        else
        {
            color.WriteWarning($"  [!] {result.Message}");
        }

        return result;
    }

    public static string StripMarkdownFormatting(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var cleaned = new List<string>(lines.Length);
        var inSuggestedActions = false;
        var actionNumber = 0;

        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd();
            if (line.StartsWith("# [Jira - ", StringComparison.OrdinalIgnoreCase))
            {
                cleaned.Add(ExtractCleanTitle(line));
                inSuggestedActions = false;
                continue;
            }

            if (line.StartsWith('#'))
            {
                var idx = 0;
                while (idx < line.Length && line[idx] == '#')
                {
                    idx++;
                }

                line = line[idx..].TrimStart();
            }

            line = line.Replace("**", string.Empty, StringComparison.Ordinal)
                       .Replace("`", string.Empty, StringComparison.Ordinal);

            var trimmed = line.Trim();
            if (IsSuggestedActionsHeaderLine(trimmed))
            {
                if (cleaned.Count > 0 && !string.IsNullOrWhiteSpace(cleaned[^1]))
                {
                    cleaned.Add(string.Empty);
                }

                var headerIndentLen = line.Length - line.TrimStart(' ').Length;
                var headerIndent = headerIndentLen > 0 ? line[..headerIndentLen] : string.Empty;
                cleaned.Add($"{headerIndent}Suggested Actions");
                inSuggestedActions = true;
                actionNumber = 0;
                continue;
            }

            if (inSuggestedActions)
            {
                if (string.IsNullOrWhiteSpace(trimmed))
                {
                    if (actionNumber > 0)
                    {
                        inSuggestedActions = false;
                    }

                    cleaned.Add(string.Empty);
                    continue;
                }

                var indentLen = line.Length - line.TrimStart(' ').Length;
                var indent = indentLen > 0 ? line[..indentLen] : string.Empty;

                if (trimmed.StartsWith("* ", StringComparison.Ordinal) ||
                    trimmed.StartsWith("- ", StringComparison.Ordinal) ||
                    trimmed.StartsWith("• ", StringComparison.Ordinal))
                {
                    actionNumber++;
                    cleaned.Add($"{indent}{actionNumber}. {trimmed[2..].TrimStart()}");
                    continue;
                }

                if (GetNumberedListPrefixLength(trimmed) is > 0 and var numPrefixLen)
                {
                    actionNumber++;
                    cleaned.Add($"{indent}{actionNumber}. {trimmed[numPrefixLen..].TrimStart()}");
                    continue;
                }

                inSuggestedActions = false;
            }

            cleaned.Add(line);
        }

        return TrimBlankLines(cleaned);
    }

    public static string RenderSimpleUnformattedText(
        IReadOnlyList<string> markdownDocuments,
        string? supplementalUserStory = null,
        string? supplementalDescription = null)
    {
        ArgumentNullException.ThrowIfNull(markdownDocuments);

        var rows = BuildTableRows(markdownDocuments, supplementalUserStory, supplementalDescription);
        if (rows.Count == 0)
        {
            return string.Empty;
        }

        var titleRow = rows.FirstOrDefault(r => r.Section is "Title" or "Type01" or "Type02");
        var cleanTitle = titleRow is not null
            ? ExtractCleanTitle(titleRow.Content)
            : string.Empty;

        var descRow = rows.FirstOrDefault(r => r.Section.Equals("Description", StringComparison.OrdinalIgnoreCase))
                      ?? rows.FirstOrDefault(r => r.Section.Equals("User Story", StringComparison.OrdinalIgnoreCase));
        var cleanDesc = descRow is not null
            ? StripMarkdownFormatting(descRow.Content)
            : string.Empty;

        if (string.IsNullOrWhiteSpace(cleanTitle))
        {
            return cleanDesc;
        }

        if (string.IsNullOrWhiteSpace(cleanDesc))
        {
            return cleanTitle;
        }

        return $"{cleanTitle}\n---\n{cleanDesc}";
    }

    public static ClipboardCopyResult CopySimpleUnformattedToClipboard(
        IClipboardService clipboardService,
        IReadOnlyList<string> markdownDocuments,
        string? supplementalUserStory,
        string? supplementalDescription,
        ConsoleColorWriter color)
    {
        ArgumentNullException.ThrowIfNull(clipboardService);
        ArgumentNullException.ThrowIfNull(markdownDocuments);
        ArgumentNullException.ThrowIfNull(color);

        var payload = RenderSimpleUnformattedText(markdownDocuments, supplementalUserStory, supplementalDescription);
        if (string.IsNullOrWhiteSpace(payload))
        {
            var emptyResult = new ClipboardCopyResult(false, "none", "No outcome available to copy.");
            color.WriteWarning($"  [!] {emptyResult.Message}");
            return emptyResult;
        }

        return CopyTextAndReport(clipboardService, payload, "Simple Unformatted Text", color);
    }

    public static string RenderCleanPlainText(
        IReadOnlyList<string> markdownDocuments,
        string? supplementalUserStory = null,
        string? supplementalDescription = null)
    {
        ArgumentNullException.ThrowIfNull(markdownDocuments);

        var rows = BuildTableRows(markdownDocuments, supplementalUserStory, supplementalDescription);
        if (rows.Count == 0)
        {
            return string.Empty;
        }

        var blocks = new List<string>(rows.Count);
        foreach (var row in rows)
        {
            if (row.Section.Equals("Stage / Type", StringComparison.OrdinalIgnoreCase))
            {
                blocks.Add($"Stage / Type: {row.Content.Trim()}");
                continue;
            }

            if (row.Section is "Title" or "Type01" or "Type02")
            {
                blocks.Add($"{row.Section}: {ExtractCleanTitle(row.Content)}");
                continue;
            }

            var header = row.Section.Equals("Acceptance", StringComparison.OrdinalIgnoreCase)
                ? "Acceptance Criteria"
                : row.Section;
            var cleanBody = StripMarkdownFormatting(row.Content);
            if (!string.IsNullOrWhiteSpace(cleanBody))
            {
                blocks.Add($"{header}:\n{cleanBody}");
            }
        }

        return string.Join("\n\n", blocks).Trim();
    }

    public static IReadOnlyList<SelectableOutputItem> ExtractSelectableItems(
        IReadOnlyList<string> markdownDocuments,
        string? supplementalUserStory = null,
        string? supplementalDescription = null)
    {
        ArgumentNullException.ThrowIfNull(markdownDocuments);
        if (markdownDocuments.Count == 0)
        {
            return [];
        }

        var items = new List<SelectableOutputItem>();
        var rawTable = RenderRawTableText(markdownDocuments, supplementalUserStory, supplementalDescription);
        var fullMarkdown = RenderMarkdownText(markdownDocuments);
        var cleanText = RenderCleanPlainText(markdownDocuments, supplementalUserStory, supplementalDescription);
        var simpleText = RenderSimpleUnformattedText(markdownDocuments, supplementalUserStory, supplementalDescription);

        items.Add(new SelectableOutputItem(
            "1",
            "raw",
            "Raw Text (table)",
            "Raw Text outcome",
            rawTable,
            SummarizePreview(rawTable),
            ["raw", "table", "w"]));

        items.Add(new SelectableOutputItem(
            "2",
            "md",
            "Markdown",
            "Markdown outcome",
            fullMarkdown,
            SummarizePreview(fullMarkdown),
            ["md", "markdown", "m"]));

        items.Add(new SelectableOutputItem(
            "3",
            "clean",
            "Clean Plain Text (no borders/markdown)",
            "Clean Plain Text outcome",
            cleanText,
            SummarizePreview(cleanText),
            ["clean", "plain", "text", "c"]));

        items.Add(new SelectableOutputItem(
            "4",
            "simple",
            "Simple Text (no format: Title / --- / Description)",
            "Simple Unformatted Text",
            simpleText,
            SummarizePreview(simpleText),
            ["simple", "noformat", "no-format", "n"]));

        var rows = BuildTableRows(markdownDocuments, supplementalUserStory, supplementalDescription);
        var nextNumber = 5;

        var titleRow = rows.FirstOrDefault(r => r.Section is "Title" or "Type01" or "Type02");
        if (titleRow is not null)
        {
            var cleanTitle = ExtractCleanTitle(titleRow.Content);
            if (!string.IsNullOrWhiteSpace(cleanTitle))
            {
                items.Add(new SelectableOutputItem(
                    (nextNumber++).ToString(),
                    "title",
                    "Title (Clean)",
                    "Title",
                    cleanTitle,
                    SummarizePreview(cleanTitle),
                    ["title", "t"]));
            }
        }

        var storyRow = rows.FirstOrDefault(r => r.Section.Equals("User Story", StringComparison.OrdinalIgnoreCase));
        if (storyRow is not null && IsMeaningfulSupplemental(storyRow.Content))
        {
            var cleanStory = StripMarkdownFormatting(storyRow.Content);
            items.Add(new SelectableOutputItem(
                (nextNumber++).ToString(),
                "story",
                "User Story (Clean)",
                "User Story",
                cleanStory,
                SummarizePreview(cleanStory),
                ["story", "user-story", "us"]));
        }

        var descRow = rows.FirstOrDefault(r => r.Section.Equals("Description", StringComparison.OrdinalIgnoreCase));
        if (descRow is not null && IsMeaningfulSupplemental(descRow.Content))
        {
            var cleanDesc = StripMarkdownFormatting(descRow.Content);
            items.Add(new SelectableOutputItem(
                (nextNumber++).ToString(),
                "desc",
                "Description (Clean)",
                "Description",
                cleanDesc,
                SummarizePreview(cleanDesc),
                ["desc", "description", "d"]));
        }

        var acRow = rows.FirstOrDefault(r => r.Section.Equals("Acceptance", StringComparison.OrdinalIgnoreCase));
        if (acRow is not null)
        {
            var cleanAc = StripMarkdownFormatting(acRow.Content);
            if (!string.IsNullOrWhiteSpace(cleanAc))
            {
                items.Add(new SelectableOutputItem(
                    (nextNumber++).ToString(),
                    "ac",
                    "Acceptance Criteria (Clean)",
                    "Acceptance Criteria",
                    cleanAc,
                    SummarizePreview(cleanAc),
                    ["ac", "acceptance", "gwt", "criteria"]));
            }
        }

        var altRow = rows.FirstOrDefault(r => r.Section.Equals("Alternatives", StringComparison.OrdinalIgnoreCase));
        if (altRow is not null)
        {
            var alternatives = ParseAlternatives(altRow.Content);
            for (var i = 0; i < alternatives.Count; i++)
            {
                var (angle, title, description) = alternatives[i];
                var altNum = i + 1;
                var value = string.IsNullOrWhiteSpace(description)
                    ? title
                    : $"{title}\n{description}";
                var label = string.IsNullOrWhiteSpace(angle)
                    ? $"Alternative #{altNum}"
                    : $"Alternative #{altNum} ({angle})";

                items.Add(new SelectableOutputItem(
                    (nextNumber++).ToString(),
                    $"alt{altNum}",
                    label,
                    $"Alternative #{altNum}",
                    value,
                    SummarizePreview(title),
                    [$"alt{altNum}", $"alternative{altNum}", $"alt-{altNum}"]));
            }
        }

        return items;
    }

    private static string ExtractCleanTitle(string rawTitleLine)
    {
        var trimmed = rawTitleLine.Trim();
        if (trimmed.StartsWith("# ", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..].Trim();
        }

        if (trimmed.StartsWith('[') )
        {
            var closeIdx = trimmed.IndexOf(']', 1);
            if (closeIdx > 0 && closeIdx + 1 < trimmed.Length)
            {
                var bracketTag = trimmed[1..closeIdx];
                if (bracketTag.Contains("Jira", StringComparison.OrdinalIgnoreCase) ||
                    bracketTag.Contains("Type01", StringComparison.OrdinalIgnoreCase) ||
                    bracketTag.Contains("Type02", StringComparison.OrdinalIgnoreCase) ||
                    bracketTag.Contains("User Story", StringComparison.OrdinalIgnoreCase))
                {
                    trimmed = trimmed[(closeIdx + 1)..].Trim();
                }
            }
        }

        return trimmed.Replace("**", string.Empty, StringComparison.Ordinal)
                      .Replace("`", string.Empty, StringComparison.Ordinal);
    }

    private static IReadOnlyList<(string Angle, string Title, string Description)> ParseAlternatives(string rawAlternatives)
    {
        var parsed = new List<(string Angle, string Title, string Description)>();
        var lines = rawAlternatives.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            var prefixLen = GetNumberedListPrefixLength(line);
            if (prefixLen == 0)
            {
                continue;
            }

            var body = line[prefixLen..].Replace("**", string.Empty, StringComparison.Ordinal).Trim();
            var angle = string.Empty;
            if (body.StartsWith('[') && body.IndexOf(']') is > 1 and var closeBracket)
            {
                angle = body[1..closeBracket].Trim();
                body = body[(closeBracket + 1)..].Trim();
            }

            string title;
            string description;
            var emDashIdx = body.IndexOf(" — ", StringComparison.Ordinal);
            if (emDashIdx >= 0)
            {
                title = body[..emDashIdx].Trim();
                description = body[(emDashIdx + 3)..].Trim();
            }
            else
            {
                var dashIdx = body.IndexOf(" - ", StringComparison.Ordinal);
                if (dashIdx >= 0)
                {
                    title = body[..dashIdx].Trim();
                    description = body[(dashIdx + 3)..].Trim();
                }
                else
                {
                    title = body;
                    description = string.Empty;
                }
            }

            if (!string.IsNullOrWhiteSpace(title))
            {
                parsed.Add((angle, title, description));
            }
        }

        return parsed;
    }

    private static string SummarizePreview(string value, int maxLength = 52)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var singleLine = string.Join(
            ' ',
            value.Replace("\r\n", "\n")
                 .Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        return singleLine.Length <= maxLength
            ? singleLine
            : singleLine[..(maxLength - 1)] + "…";
    }

    public static void WriteQuickCopyHint(
        ConsoleColorWriter color,
        IReadOnlyList<string> markdownDocuments,
        bool includeAlternatives = false)
    {
        ArgumentNullException.ThrowIfNull(color);
        ArgumentNullException.ThrowIfNull(markdownDocuments);
        if (markdownDocuments.Count == 0)
        {
            return;
        }

        var rows = BuildTableRows(markdownDocuments, includeAlternatives: includeAlternatives);
        var hasStory = rows.Any(r => r.Section.Equals("User Story", StringComparison.OrdinalIgnoreCase));
        var hasAcceptance = rows.Any(r => r.Section.Equals("Acceptance", StringComparison.OrdinalIgnoreCase));
        var altToken = includeAlternatives ? " | alt1" : string.Empty;

        var targets = hasStory || hasAcceptance
            ? $"simple | clean | title | story | desc | ac{altToken} | md"
            : $"simple | clean | title | desc{altToken} | md";
        var altHint = includeAlternatives ? string.Empty : "   │   Options: --alternatives";

        color.WriteMuted($"  Copy targets: --copy <{targets}>   │   REPL: /copy <target>   │   Picker: preview --select{altHint}");
    }

    private static string FormatSectionForTable(string section, string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return string.Empty;
        }

        if (section.Equals("Acceptance", StringComparison.OrdinalIgnoreCase))
        {
            return FormatAcceptanceForTable(content);
        }

        return StripMarkdownFormatting(content);
    }

    private static string FormatAcceptanceForTable(string content)
    {
        var lines = content.Replace("\r\n", "\n").Split('\n');
        var formatted = new List<string>(lines.Length);

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
            {
                formatted.Add(string.Empty);
                continue;
            }

            if (line.StartsWith('#'))
            {
                var idx = 0;
                while (idx < line.Length && line[idx] == '#')
                {
                    idx++;
                }

                var scenarioHeader = line[idx..].Replace("**", string.Empty, StringComparison.Ordinal).Trim();
                if (!scenarioHeader.EndsWith(':'))
                {
                    scenarioHeader += ":";
                }

                formatted.Add(scenarioHeader);
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal) ||
                line.StartsWith("* ", StringComparison.Ordinal) ||
                line.StartsWith("• ", StringComparison.Ordinal))
            {
                line = line[2..].TrimStart();
            }

            line = line.Replace("**", string.Empty, StringComparison.Ordinal)
                       .Replace("`", string.Empty, StringComparison.Ordinal);

            formatted.Add(line);
        }

        return TrimBlankLines(formatted);
    }

    private static void WriteStyledMarkdownCellLine(
        ConsoleColorWriter color,
        string line,
        ConsoleColor? overrideColor)
    {
        if (overrideColor.HasValue)
        {
            color.WriteColored(line, overrideColor.Value);
            return;
        }

        if (line.StartsWith("# ", StringComparison.Ordinal))
        {
            color.WriteColored(line, color.GetHeaderColor());
            return;
        }

        if (line.StartsWith("### ", StringComparison.Ordinal) ||
            line.StartsWith("## ", StringComparison.Ordinal) ||
            IsSuggestedActionsHeaderLine(line.Trim()) ||
            (line.StartsWith("Scenario ", StringComparison.OrdinalIgnoreCase) && line.EndsWith(':')))
        {
            color.WriteColored(line, color.GetOptionKeyColor());
            return;
        }

        foreach (var gwtKeyword in new[] { "Given ", "When ", "Then " })
        {
            if (line.StartsWith(gwtKeyword, StringComparison.Ordinal))
            {
                color.WriteColored(line[..gwtKeyword.Length], color.GetOptionKeyColor());
                color.WriteColored(line[gwtKeyword.Length..], ConsoleColor.White);
                return;
            }
        }

        foreach (var labelPrefix in new[] { "Objective:", "Suggested Actions:", "Context:", "Web Research Insights:" })
        {
            if (line.StartsWith(labelPrefix, StringComparison.OrdinalIgnoreCase))
            {
                color.WriteColored(line[..labelPrefix.Length], color.GetOptionKeyColor());
                color.WriteColored(line[labelPrefix.Length..], ConsoleColor.White);
                return;
            }
        }

        if (line.StartsWith("Objective (", StringComparison.OrdinalIgnoreCase))
        {
            var colonIdx = line.IndexOf(':');
            if (colonIdx > 0)
            {
                color.WriteColored(line[..(colonIdx + 1)], color.GetOptionKeyColor());
                color.WriteColored(line[(colonIdx + 1)..], ConsoleColor.White);
                return;
            }
        }

        if (line.StartsWith("* ", StringComparison.Ordinal) ||
            line.StartsWith("- ", StringComparison.Ordinal))
        {
            color.WriteColored(line[..2], color.GetOptionKeyColor());
            color.WriteColored(line[2..], ConsoleColor.White);
            return;
        }

        var numberedPrefixLen = GetNumberedListPrefixLength(line);
        if (numberedPrefixLen > 0)
        {
            var rest = line[numberedPrefixLen..];
            if (rest.StartsWith('[') && rest.IndexOf(']') is > 1 and var closeBracket)
            {
                var badgeLen = numberedPrefixLen + closeBracket + 1;
                color.WriteColored(line[..badgeLen], color.GetOptionKeyColor());
                color.WriteColored(line[badgeLen..], ConsoleColor.White);
                return;
            }

            color.WriteColored(line[..numberedPrefixLen], color.GetOptionKeyColor());
            color.WriteColored(rest, ConsoleColor.White);
            return;
        }

        color.WriteColored(line, ConsoleColor.White);
    }

    private static string? ExtractStageLabel(string h1Line)
    {
        const string prefix = "# [Jira - ";
        if (!h1Line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var closeBracket = h1Line.IndexOf(']', prefix.Length);
        return closeBracket > prefix.Length
            ? h1Line[prefix.Length..closeBracket].Trim()
            : null;
    }

    private static string ResolveMultiDocTitleSection(string? stageLabel, int index)
    {
        if (!string.IsNullOrWhiteSpace(stageLabel))
        {
            if (stageLabel.Contains("Type01", StringComparison.OrdinalIgnoreCase))
            {
                return "Type01";
            }

            if (stageLabel.Contains("Type02", StringComparison.OrdinalIgnoreCase))
            {
                return "Type02";
            }
        }

        return $"Item {index + 1}";
    }

    private static string MapHeadingToSectionName(string heading)
    {
        if (heading.StartsWith("Acceptance Criteria", StringComparison.OrdinalIgnoreCase) ||
            heading.StartsWith("Acceptance Scenarios", StringComparison.OrdinalIgnoreCase))
        {
            return "Acceptance";
        }

        if (heading.Equals("Title & Description Alternatives", StringComparison.OrdinalIgnoreCase))
        {
            return "Alternatives";
        }

        return heading;
    }

    private static void FlushSection(
        List<(string Section, string Content)> sections,
        string sectionName,
        List<string> lines)
    {
        if (string.IsNullOrWhiteSpace(sectionName))
        {
            return;
        }

        var content = TrimBlankLines(lines);
        if (!string.IsNullOrWhiteSpace(content))
        {
            sections.Add((sectionName, content));
        }
    }

    private static string TrimBlankLines(List<string> lines)
    {
        var start = 0;
        while (start < lines.Count && string.IsNullOrWhiteSpace(lines[start]))
        {
            start++;
        }

        var end = lines.Count - 1;
        while (end >= start && string.IsNullOrWhiteSpace(lines[end]))
        {
            end--;
        }

        if (start > end)
        {
            return string.Empty;
        }

        var cleaned = new List<string>(end - start + 1);
        var previousBlank = false;
        for (var i = start; i <= end; i++)
        {
            var isBlank = string.IsNullOrWhiteSpace(lines[i]);
            if (isBlank)
            {
                if (!previousBlank)
                {
                    cleaned.Add(string.Empty);
                }

                previousBlank = true;
            }
            else
            {
                previousBlank = false;
                cleaned.Add(lines[i]);
            }
        }

        return string.Join('\n', cleaned);
    }

    private static bool IsMeaningfulSupplemental(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        !value.Trim().Equals("Not specified in discovery notes.", StringComparison.OrdinalIgnoreCase);

    private static int ResolveColumn2Width(TextWriter writer, int col1Width)
    {
        if (ReferenceEquals(writer, Console.Out) && !Console.IsOutputRedirected)
        {
            try
            {
                if (Console.WindowWidth > 0)
                {
                    return Math.Clamp(Console.WindowWidth - col1Width - 8, 52, 92);
                }
            }
            catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or ArgumentOutOfRangeException)
            {
            }
        }

        return 74;
    }

    private static IReadOnlyList<string> WrapCellLines(string content, int maxWidth)
    {
        var rawLines = content.Replace("\r\n", "\n").Split('\n');
        var wrapped = new List<string>();

        foreach (var rawLine in rawLines)
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                if (wrapped.Count > 0 && !string.IsNullOrEmpty(wrapped[^1]))
                {
                    wrapped.Add(string.Empty);
                }

                continue;
            }

            if (IsSuggestedActionsHeaderLine(rawLine.Trim()) && wrapped.Count > 0)
            {
                if (!string.IsNullOrEmpty(wrapped[^1]))
                {
                    wrapped.Add(string.Empty);
                }

                wrapped.Add(InCellHorizontalRuleToken);
            }

            wrapped.AddRange(WrapSingleLine(rawLine, maxWidth));
        }

        while (wrapped.Count > 0 && string.IsNullOrEmpty(wrapped[^1]))
        {
            wrapped.RemoveAt(wrapped.Count - 1);
        }

        return wrapped.Count > 0 ? wrapped : [string.Empty];
    }

    private static IReadOnlyList<string> WrapSingleLine(string line, int maxWidth)
    {
        if (line.Length <= maxWidth)
        {
            return [line];
        }

        var continuationIndent = ResolveContinuationIndent(line, maxWidth);
        var leadingSpaces = line.Length - line.TrimStart(' ').Length;
        var current = new StringBuilder(leadingSpaces > 0 ? line[..leadingSpaces] : string.Empty);
        var words = line.TrimStart(' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var wrapped = new List<string>();

        foreach (var word in words)
        {
            var isLineStart = current.Length == 0 ||
                              (wrapped.Count == 0 && current.Length == leadingSpaces) ||
                              (wrapped.Count > 0 && current.Length == continuationIndent.Length);
            var candidateLength = isLineStart ? current.Length + word.Length : current.Length + 1 + word.Length;

            if (candidateLength > maxWidth && !isLineStart)
            {
                wrapped.Add(current.ToString());
                current.Clear();
                current.Append(continuationIndent);
                current.Append(word);
            }
            else
            {
                if (!isLineStart)
                {
                    current.Append(' ');
                }

                current.Append(word);
            }
        }

        if (current.Length > 0)
        {
            wrapped.Add(current.ToString());
        }

        return wrapped.Count > 0 ? wrapped : [line];
    }

    private static string ResolveContinuationIndent(string line, int maxWidth)
    {
        var indentLen = 0;
        while (indentLen < line.Length && line[indentLen] == ' ')
        {
            indentLen++;
        }

        var trimmed = line[indentLen..];
        var extraIndent = 0;

        if (trimmed.StartsWith("* ", StringComparison.Ordinal) ||
            trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            extraIndent = 2;
        }
        else
        {
            var numberedLen = GetNumberedListPrefixLength(trimmed);
            if (numberedLen > 0)
            {
                extraIndent = numberedLen;
            }
        }

        var totalIndent = indentLen + extraIndent;
        return totalIndent < maxWidth - 12 ? new string(' ', totalIndent) : string.Empty;
    }

    private static int GetNumberedListPrefixLength(string line)
    {
        var i = 0;
        while (i < line.Length && char.IsDigit(line[i]))
        {
            i++;
        }

        return i > 0 && i + 1 < line.Length && line[i] == '.' && line[i + 1] == ' '
            ? i + 2
            : 0;
    }

    private static string TruncatePad(string text, int width) =>
        text.Length > width ? text[..(width - 1)] + "…" : text.PadRight(width);
}
