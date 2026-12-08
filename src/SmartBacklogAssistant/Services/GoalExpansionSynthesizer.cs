using System.Text;
using SmartBacklogAssistant.Domain;

namespace SmartBacklogAssistant.Services;

public sealed record GoalExpansionResult(
    string EnhancedTitle,
    string UserStory,
    string DiscoverySummary,
    IReadOnlyList<string> KeyChecklist,
    IReadOnlyList<DraftAlternative> Alternatives);

/// <summary>
/// Synthesizes structured User Story framing, enriched Description context, Gherkin checks,
/// and 3 intuitive Title + Description alternatives when only a brief Goal is supplied
/// (both for creative deterministic offline drafting and fallback alternatives).
/// </summary>
public static class GoalExpansionSynthesizer
{
    public static bool IsBareGoalWithoutDiscoveryNotes(string? goalTitle, string rawData) =>
        !string.IsNullOrWhiteSpace(goalTitle) &&
        !rawData.Contains("--- Context (@", StringComparison.OrdinalIgnoreCase);

    public static GoalExpansionResult ExpandOffline(
        string goalTitle,
        string? userContext = null,
        string? webResearchFindings = null,
        OutcomeVerbosity verbosity = OutcomeVerbosity.Balanced)
    {
        var cleanTitle = ExtractCleanHeadline(goalTitle);
        var (verb, topicPhrase) = SplitLeadingVerb(cleanTitle);
        var intentKind = ClassifyVerb(verb);

        var (role, actionClause, benefit) = intentKind switch
        {
            IntentKind.Verify => (
                "product stakeholder or engineer",
                $"verify and document {LowerFirst(topicPhrase)}",
                "official criteria, timelines, and actionable requirements are confirmed before execution"),
            IntentKind.Migrate => (
                "platform engineer",
                $"migrate and validate {LowerFirst(topicPhrase)}",
                "systems transition smoothly without regressions or service disruption"),
            IntentKind.Simplify => (
                "CLI operator or developer",
                $"identify friction and simplify {LowerFirst(topicPhrase)}",
                "workflows stay scannable, purposeful, and enjoyable with zero visual clutter"),
            IntentKind.HardenOrFix => (
                "DevSecOps or reliability engineer",
                $"diagnose the root cause and harden {LowerFirst(topicPhrase)}",
                "security boundaries, resilience, and operational reliability are enforced"),
            _ => (
                "delivery engineer or user",
                $"{verb.ToLowerInvariant()} {topicPhrase}",
                "the target capability works reliably and delivers measurable stakeholder value")
        };

        var userStory = $"As a {role}, I want to {actionClause}, so that {benefit}.";
        var summaryBuilder = new StringBuilder();

        summaryBuilder.AppendLine(intentKind switch
        {
            IntentKind.Verify => $"**Objective:** Verify rules, dates, and criteria for {topicPhrase}.",
            IntentKind.Migrate => $"**Objective:** Plan and validate the migration of {topicPhrase}.",
            IntentKind.Simplify => $"**Objective:** Identify root friction and simplify {topicPhrase} for clarity.",
            IntentKind.HardenOrFix => $"**Objective:** Identify root cause and harden {topicPhrase} with safe guardrails.",
            _ => $"**Objective:** Deliver and validate {topicPhrase} with clear checks."
        });

        var totalWords = DescriptionFormatter.ResolveMaxWords(verbosity);
        var (extractedActions, contextProse) = ParseUserContextDetails(userContext);

        // Reserve room for objective (~11w), header (2w) and checklist bullets.
        var webCap = verbosity switch
        {
            OutcomeVerbosity.Minimalistic => 10,
            OutcomeVerbosity.Detailed => 28,
            _ => 18
        };
        var hasLongProse = DescriptionFormatter.CountWords(contextProse) > 20;
        var actionWords = extractedActions.Sum(a => a.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
        var fallbackReserve = extractedActions.Count > 0 ? actionWords : (verbosity == OutcomeVerbosity.Minimalistic ? 0 : (hasLongProse ? 12 : 18));
        var webReserve = string.IsNullOrWhiteSpace(webResearchFindings) ? 0 : Math.Min(webCap, 14) + 3;
        var contextCap = Math.Max(8, totalWords - 13 - 2 - fallbackReserve - webReserve - 4);

        if (!string.IsNullOrWhiteSpace(contextProse))
        {
            summaryBuilder.AppendLine($"**Context:** {DescriptionFormatter.Normalize(contextProse, contextCap)}");
        }

        if (!string.IsNullOrWhiteSpace(webResearchFindings))
        {
            summaryBuilder.AppendLine("**Web Research Insights:**");
            summaryBuilder.AppendLine(DescriptionFormatter.Normalize(webResearchFindings, webCap));
        }

        IReadOnlyList<string> defaultChecklist = intentKind switch
        {
            IntentKind.Verify =>
            [
                "Gather official rules, references, and dates",
                "Note open questions and dependencies",
                "Summarize findings and next steps"
            ],
            IntentKind.Migrate =>
            [
                "List impacted components and dependencies",
                "Define cutover and rollback steps",
                "Validate behavior in staging first"
            ],
            IntentKind.Simplify =>
            [
                "Pinpoint redundant noise or friction first",
                "Keep core workflow outputs crisp and consistent",
                "Verify backward compatibility with automated tests"
            ],
            IntentKind.HardenOrFix =>
            [
                "Isolate root cause and blast radius first",
                "Apply least-privilege or resilience guardrails",
                "Verify fix with regression and negative tests"
            ],
            _ =>
            [
                "Confirm scope and acceptance criteria",
                "Handle edge cases and errors",
                "Verify outcome with tests or demo"
            ]
        };

        IReadOnlyList<string> checklist = extractedActions.Count > 0
            ? extractedActions
            : (hasLongProse ? defaultChecklist.Take(2).ToList() : defaultChecklist);

        summaryBuilder.AppendLine();
        summaryBuilder.AppendLine("## Suggested Actions");
        foreach (var item in checklist)
        {
            summaryBuilder.AppendLine($"* {item}");
        }

        var discoverySummary = DescriptionFormatter.FormatWithVerbosity(summaryBuilder.ToString(), verbosity);
        var alternatives = BuildAlternatives(cleanTitle, topicPhrase, intentKind);

        return new GoalExpansionResult(
            EnhancedTitle: cleanTitle,
            UserStory: userStory,
            DiscoverySummary: discoverySummary,
            KeyChecklist: checklist,
            Alternatives: alternatives);
    }

    private static readonly System.Text.RegularExpressions.Regex BulletPrefix =
        new(@"^\s*(?:[*\-+\u2022]|\d+[.)])\s+", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Splits -d/--details into explicit action items (bullets, numbered lines, or 2+ semicolon/newline
    /// separated clauses) and remaining narrative prose.
    /// </summary>
    internal static (IReadOnlyList<string> Actions, string Prose) ParseUserContextDetails(string? userContext)
    {
        if (string.IsNullOrWhiteSpace(userContext))
        {
            return ([], string.Empty);
        }

        var actions = new List<string>();
        var prose = new List<string>();
        foreach (var raw in userContext.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.StartsWith("Context:", StringComparison.OrdinalIgnoreCase))
            {
                line = line["Context:".Length..].Trim();
            }

            if (line.Length == 0 || line.TrimStart('#', ' ').Equals("Suggested Actions", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (BulletPrefix.IsMatch(line))
            {
                var item = BulletPrefix.Replace(line, string.Empty).Trim();
                if (item.Length > 0)
                {
                    actions.Add(item);
                }
            }
            else
            {
                prose.Add(line);
            }
        }

        if (actions.Count == 0)
        {
            var clauses = prose
                .SelectMany(l => l.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Where(c => c.Length > 0)
                .ToList();
            var multiLine = prose.Count >= 2 && prose.All(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 12);
            if (clauses.Count >= 2 && (multiLine || prose.Any(l => l.Contains(';'))))
            {
                return (clauses.Select(c => c.TrimEnd('.')).ToList(), string.Empty);
            }
        }

        return (actions, string.Join(' ', prose));
    }

    public static string MergeExpansionIntoRawData(
        string rawData,
        GoalExpansionResult expansion,
        bool includeSyntheticGwt = true)
    {
        ArgumentNullException.ThrowIfNull(expansion);

        var sb = new StringBuilder();
        sb.AppendLine(rawData.TrimEnd());
        sb.AppendLine();
        sb.AppendLine("Synthesized Goal Brief (Goal Expansion):");
        sb.AppendLine($"Enhanced Title: {expansion.EnhancedTitle}");
        sb.AppendLine($"User Story: {expansion.UserStory}");
        sb.AppendLine();
        sb.AppendLine("Expanded Description:");
        sb.AppendLine(expansion.DiscoverySummary.Trim());

        if (expansion.KeyChecklist.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Expanded Checklist:");
            foreach (var item in expansion.KeyChecklist)
            {
                sb.AppendLine($"* {item}");
            }
        }

        if (includeSyntheticGwt)
        {
            var topic = ExtractTopicPhrase(expansion.EnhancedTitle);
            sb.AppendLine();
            sb.AppendLine($"Precondition: Stakeholder prepares scope and context for {topic}.");
            sb.AppendLine($"Action: The workflow executes or verifies {topic}.");
            sb.AppendLine($"Expected Outcome: Validated outcomes and criteria for {topic} are documented and verified.");
        }

        return sb.ToString().TrimEnd();
    }

    public static IReadOnlyList<DraftAlternative> BuildFallbackAlternatives(
        string title,
        string? description = null,
        string? userStory = null)
    {
        var cleanTitle = ExtractCleanHeadline(title);
        var (verb, topicPhrase) = SplitLeadingVerb(cleanTitle);
        var intentKind = ClassifyVerb(verb);
        return BuildAlternatives(cleanTitle, topicPhrase, intentKind);
    }

    private static IReadOnlyList<DraftAlternative> BuildAlternatives(
        string cleanTitle,
        string topicPhrase,
        IntentKind intentKind)
    {
        var alt1Title = intentKind switch
        {
            IntentKind.Verify => $"Verify & Document {CapitalizeWords(topicPhrase)}",
            IntentKind.Migrate => $"Migrate & Validate {CapitalizeWords(topicPhrase)}",
            IntentKind.Simplify => $"Streamline & Declutter {CapitalizeWords(topicPhrase)}",
            IntentKind.HardenOrFix => $"Remediate & Harden {CapitalizeWords(topicPhrase)}",
            _ => $"Deliver {CapitalizeWords(topicPhrase)}"
        };
        var alt1Desc = intentKind switch
        {
            IntentKind.Verify => $"Audit official rules and dates for {topicPhrase} into an actionable brief.",
            IntentKind.Migrate => $"Plan phased migration for {topicPhrase} with compatibility checks.",
            IntentKind.Simplify => $"Remove redundant noise and align {topicPhrase} across live and saved views.",
            IntentKind.HardenOrFix => $"Identify root cause and enforce security or reliability guardrails for {topicPhrase}.",
            _ => $"Implement {topicPhrase} with clear validation steps and operational handoff."
        };

        var alt2Title = intentKind switch
        {
            IntentKind.Verify => $"Align Stakeholder Criteria for {CapitalizeWords(topicPhrase)}",
            IntentKind.Migrate => $"Transition {CapitalizeWords(topicPhrase)} Without Disruption",
            IntentKind.Simplify => $"Make {CapitalizeWords(topicPhrase)} Scannable for Operators",
            IntentKind.HardenOrFix => $"Protect Users & Operators via {CapitalizeWords(topicPhrase)}",
            _ => $"Enable {CapitalizeWords(topicPhrase)} for Target Users"
        };
        var alt2Desc = intentKind switch
        {
            IntentKind.Migrate => $"Keep backwards compatibility and zero downtime while moving {topicPhrase}.",
            IntentKind.Simplify => $"Focus {topicPhrase} on fast human comprehension and frictionless copy workflows.",
            IntentKind.HardenOrFix => $"Ensure {topicPhrase} fails safely with clear actionable feedback for users.",
            _ => $"Frame {topicPhrase} around user value and clear success criteria."
        };

        var alt3Title = intentKind switch
        {
            IntentKind.Migrate => $"Confirm Cutover, Rollback & Checks for {CapitalizeWords(topicPhrase)}",
            IntentKind.HardenOrFix => $"Verify Guardrails & Regression Checks for {CapitalizeWords(topicPhrase)}",
            _ => $"Confirm Scope, Timeline & Checks for {CapitalizeWords(topicPhrase)}"
        };
        var alt3Desc = intentKind switch
        {
            IntentKind.Migrate => $"Define staging checks, telemetry signals, and rollback triggers for {topicPhrase}.",
            IntentKind.Simplify => $"Validate word-budget caps, border alignment, and zero-regression test coverage for {topicPhrase}.",
            IntentKind.HardenOrFix => $"Verify least-privilege controls, negative test cases, and audit telemetry for {topicPhrase}.",
            _ => $"Set verification checks, open questions, and readiness gates for {topicPhrase}."
        };

        if (string.Equals(alt1Title, cleanTitle, StringComparison.OrdinalIgnoreCase))
        {
            alt1Title = $"Execute Action Plan: {CapitalizeWords(topicPhrase)}";
        }

        return
        [
            new DraftAlternative("Action & Delivery", alt1Title, DescriptionFormatter.Normalize(alt1Desc)),
            new DraftAlternative("User Value / Story", alt2Title, DescriptionFormatter.Normalize(alt2Desc)),
            new DraftAlternative("Verification & Scope", alt3Title, DescriptionFormatter.Normalize(alt3Desc))
        ];
    }

    private static string ExtractCleanHeadline(string rawGoal)
    {
        var firstLine = rawGoal
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? "Backlog Goal";

        foreach (var prefix in new[] { "Goal:", "Title:", "Subject:" })
        {
            if (firstLine.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var stripped = firstLine[prefix.Length..].Trim();
                if (!string.IsNullOrWhiteSpace(stripped))
                {
                    firstLine = stripped;
                }

                break;
            }
        }

        return char.ToUpperInvariant(firstLine[0]) + firstLine[1..];
    }

    private static (string Verb, string Topic) SplitLeadingVerb(string headline)
    {
        var parts = headline.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
        {
            return ("Deliver", headline);
        }

        var firstWord = parts[0];
        if (ClassifyVerb(firstWord) != IntentKind.GeneralAction || IsCommonActionVerb(firstWord))
        {
            return (firstWord, parts[1]);
        }

        return ("Implement", headline);
    }

    private static string ExtractTopicPhrase(string headline) =>
        SplitLeadingVerb(headline).Topic;

    private static IntentKind ClassifyVerb(string verb) => verb.ToLowerInvariant() switch
    {
        "check" or "verify" or "audit" or "review" or "investigate" or "evaluate" or "assess" or "research" or "confirm" or "validate" => IntentKind.Verify,
        "migrate" or "upgrade" or "transition" or "move" or "port" => IntentKind.Migrate,
        "simplify" or "streamline" or "declutter" or "condense" or "clean" or "clarify" => IntentKind.Simplify,
        "harden" or "secure" or "fix" or "resolve" or "remediate" or "protect" or "prevent" => IntentKind.HardenOrFix,
        _ => IntentKind.GeneralAction
    };

    private static bool IsCommonActionVerb(string word) => word.ToLowerInvariant() switch
    {
        "implement" or "add" or "build" or "create" or "configure" or "enable" or "support"
            or "fix" or "optimize" or "refactor" or "draft" or "update" or "launch" or "design"
            or "simplify" or "streamline" or "harden" or "secure" or "resolve" => true,
        _ => false
    };

    private static string LowerFirst(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        if (text.Length > 1 && char.IsUpper(text[0]) && char.IsUpper(text[1]))
        {
            return text;
        }

        return char.ToLowerInvariant(text[0]) + text[1..];
    }

    private static string CapitalizeWords(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < words.Length; i++)
        {
            if (i == 0 || words[i].Length > 3)
            {
                words[i] = char.ToUpperInvariant(words[i][0]) + words[i][1..];
            }
        }

        return string.Join(' ', words);
    }

    private enum IntentKind
    {
        GeneralAction,
        Verify,
        Migrate,
        Simplify,
        HardenOrFix
    }
}
