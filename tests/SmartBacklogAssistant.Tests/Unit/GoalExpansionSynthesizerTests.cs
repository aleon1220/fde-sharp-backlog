using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;

namespace SmartBacklogAssistant.Tests.Unit;

public sealed class GoalExpansionSynthesizerTests
{
    [Fact]
    public void ExpandOffline_WithVerifyGoal_SynthesizesInvestUserStoryStructuredDescriptionAndThreeAlternatives()
    {
        var expansion = GoalExpansionSynthesizer.ExpandOffline("check Geocaching 2026 hiding movie theme");

        Assert.Equal("Check Geocaching 2026 hiding movie theme", expansion.EnhancedTitle);
        Assert.StartsWith("As a ", expansion.UserStory);
        Assert.Contains("so that ", expansion.UserStory);
        Assert.Contains("**Objective:**", expansion.DiscoverySummary);
        Assert.Contains("\n\n## Suggested Actions\n", expansion.DiscoverySummary);
        Assert.DoesNotContain("Suggested Actions:", expansion.DiscoverySummary);
        Assert.Contains("* Gather official rules", expansion.DiscoverySummary);
        Assert.DoesNotContain("Not specified in discovery notes", expansion.DiscoverySummary);
        Assert.True(DescriptionFormatter.CountWords(expansion.DiscoverySummary) <= DescriptionFormatter.MaxDescriptionWords);

        Assert.Equal(3, expansion.KeyChecklist.Count);
        Assert.Equal(3, expansion.Alternatives.Count);
        Assert.Equal("Action & Delivery", expansion.Alternatives[0].Angle);
        Assert.Equal("User Value / Story", expansion.Alternatives[1].Angle);
        Assert.Equal("Verification & Scope", expansion.Alternatives[2].Angle);
        Assert.Contains("Verify & Document", expansion.Alternatives[0].Title);
    }

    [Fact]
    public void ExpandOffline_WithMigrateGoal_ProducesMigrationOrientedAlternatives()
    {
        var expansion = GoalExpansionSynthesizer.ExpandOffline("Migrate Telemetry to OpenTelemetry");

        Assert.Equal("Migrate Telemetry to OpenTelemetry", expansion.EnhancedTitle);
        Assert.Contains("platform engineer", expansion.UserStory);
        Assert.Contains("Migrate & Validate", expansion.Alternatives[0].Title);
        Assert.Contains("Transition", expansion.Alternatives[1].Title);
        Assert.Contains("Cutover, Rollback", expansion.Alternatives[2].Title);
    }

    [Fact]
    public void IsBareGoalWithoutDiscoveryNotes_ExcludesAttachedFileContextAndEmptyGoals()
    {
        Assert.True(GoalExpansionSynthesizer.IsBareGoalWithoutDiscoveryNotes("Check 2026 theme", "Goal: Check 2026 theme"));
        Assert.False(GoalExpansionSynthesizer.IsBareGoalWithoutDiscoveryNotes(
            "Optimize Checkout",
            "Goal: Optimize Checkout\n\n--- Context (@discovery.txt) ---\nExisting flow takes 4 clicks."));
        Assert.False(GoalExpansionSynthesizer.IsBareGoalWithoutDiscoveryNotes(null, "Discovery Note - Test"));
    }

    [Fact]
    public void MergeExpansionIntoRawData_AppendsSynthesizedBriefAndOptionalGwt()
    {
        var expansion = GoalExpansionSynthesizer.ExpandOffline("check Geocaching 2026 hiding movie theme");

        var withGwt = GoalExpansionSynthesizer.MergeExpansionIntoRawData("Goal: check Geocaching 2026 hiding movie theme", expansion, includeSyntheticGwt: true);
        var withoutGwt = GoalExpansionSynthesizer.MergeExpansionIntoRawData("Goal: check Geocaching 2026 hiding movie theme", expansion, includeSyntheticGwt: false);

        Assert.Contains("Synthesized Goal Brief (Goal Expansion):", withGwt);
        Assert.Contains("Enhanced Title: Check Geocaching 2026 hiding movie theme", withGwt);
        Assert.Contains("Expanded Description:", withGwt);
        Assert.Contains("Precondition:", withGwt);
        Assert.DoesNotContain("Precondition:", withoutGwt);
    }

    [Theory]
    [InlineData("Simplify CLI output format", "identify friction and simplify", "Streamline & Declutter")]
    [InlineData("Harden root account IAM policy", "diagnose the root cause and harden", "Remediate & Harden")]
    public void ExpandOffline_WithSimplifyAndHardenGoals_AppliesProblemFirstIntentFraming(
        string goal,
        string expectedStoryPhrase,
        string expectedAltPrefix)
    {
        var expansion = GoalExpansionSynthesizer.ExpandOffline(goal);

        Assert.Contains(expectedStoryPhrase, expansion.UserStory);
        Assert.True(DescriptionFormatter.CountWords(expansion.DiscoverySummary) <= DescriptionFormatter.MaxDescriptionWords);
        Assert.Contains(expectedAltPrefix, expansion.Alternatives[0].Title);
    }

    private static string Words(int n) => string.Join(' ', Enumerable.Range(1, n).Select(i => $"detail{i}"));

    [Theory]
    [InlineData(OutcomeVerbosity.Balanced, 57)]
    [InlineData(OutcomeVerbosity.Detailed, 95)]
    public void ExpandOffline_WithLongDetails_KeepsWordsBeyondTwentyWithinBudget(OutcomeVerbosity verbosity, int cap)
    {
        var expansion = GoalExpansionSynthesizer.ExpandOffline("Harden login flow", Words(30), null, verbosity);

        Assert.Contains("detail25", expansion.DiscoverySummary);
        Assert.True(DescriptionFormatter.CountWords(expansion.DiscoverySummary) <= cap);
        Assert.Contains("\n\n## Suggested Actions", expansion.DiscoverySummary);
    }

    [Fact]
    public void ExpandOffline_WithMinimalisticVerbosity_StaysCompact()
    {
        var expansion = GoalExpansionSynthesizer.ExpandOffline("Harden login flow", Words(30), null, OutcomeVerbosity.Minimalistic);

        Assert.True(DescriptionFormatter.CountWords(expansion.DiscoverySummary) <= 25);
    }

    [Fact]
    public void ExpandOffline_WithBulletedDetails_UsesUserActionsAsChecklist()
    {
        var expansion = GoalExpansionSynthesizer.ExpandOffline(
            "Harden login flow", "- Enforce PKCE S256\n* Rotate refresh tokens\n1. Log audit events");

        Assert.Equal(["Enforce PKCE S256", "Rotate refresh tokens", "Log audit events"], expansion.KeyChecklist);
        Assert.Contains("* Enforce PKCE S256", expansion.DiscoverySummary);
        Assert.DoesNotContain("Isolate root cause", expansion.DiscoverySummary);
    }

    [Fact]
    public void ExpandOffline_WithSemicolonSeparatedDetails_ExtractsActions()
    {
        var expansion = GoalExpansionSynthesizer.ExpandOffline(
            "Harden login flow", "Enforce PKCE S256; rotate refresh tokens; log audit events");

        Assert.Equal(3, expansion.KeyChecklist.Count);
        Assert.Contains("rotate refresh tokens", expansion.KeyChecklist);
    }
}
