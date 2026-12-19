namespace SmartBacklogAssistant.Tests.Unit;

/// <summary>
/// Contract verification for Milestone #4 / Issue #52:
/// automated Dependabot configuration, CODEOWNERS ownership rules,
/// and release governance / CI check documentation parity.
/// </summary>
public sealed class ReleaseGovernanceContractTests
{
    private static readonly string RepositoryRoot = TestPaths.RepositoryRoot;

    [Fact]
    public void DependabotAndCodeOwners_EnforceWeeklyEcosystemUpdatesAndOwnership()
    {
        var dependabotPath = Path.Combine(RepositoryRoot, ".github", "dependabot.yml");
        Assert.True(File.Exists(dependabotPath), $"Expected Dependabot config at '{dependabotPath}'.");
        var dependabot = File.ReadAllText(dependabotPath);

        Assert.Contains("version: 2", dependabot);
        Assert.Contains("package-ecosystem: \"nuget\"", dependabot);
        Assert.Contains("package-ecosystem: \"github-actions\"", dependabot);
        Assert.Contains("interval: \"weekly\"", dependabot);
        Assert.Contains("open-pull-requests-limit: 5", dependabot);
        Assert.Contains("chore(deps)", dependabot);
        Assert.Contains("chore(ci)", dependabot);

        var codeOwnersPath = Path.Combine(RepositoryRoot, ".github", "CODEOWNERS");
        Assert.True(File.Exists(codeOwnersPath), $"Expected CODEOWNERS file at '{codeOwnersPath}'.");
        var codeOwners = File.ReadAllText(codeOwnersPath);

        foreach (var expectedRule in new[]
        {
            "* @aleon1220",
            "/.github/ @aleon1220",
            "/schemas/ @aleon1220",
            "/prompts/ @aleon1220",
            "/Containerfile @aleon1220",
            "/k8s/ @aleon1220",
            "/nuget.config @aleon1220",
            "/Directory.Build.props @aleon1220"
        })
        {
            Assert.Contains(expectedRule, codeOwners);
        }
    }

    [Fact]
    public void ReleasesDoc_MatchesLiveCiCheckNamesAndGovernancePolicies()
    {
        var releasesDoc = File.ReadAllText(Path.Combine(RepositoryRoot, "docs", "operations", "releases.md"));
        var ciYml = File.ReadAllText(Path.Combine(RepositoryRoot, ".github", "workflows", "ci.yml"));
        var uatYml = File.ReadAllText(Path.Combine(RepositoryRoot, ".github", "workflows", "preprod-nuget-uat.yml"));

        Assert.Contains("Build, Test & Smoke (${{ matrix.os }})", ciYml);
        Assert.Contains("Container Build & Smoke (ubuntu-latest)", ciYml);
        Assert.Contains("NuGet Restore & UAT (${{ matrix.os }})", uatYml);

        foreach (var expectedCheck in new[]
        {
            "Build, Test & Smoke (ubuntu-latest)",
            "Build, Test & Smoke (windows-latest)",
            "Container Build & Smoke (ubuntu-latest)",
            "NuGet Restore & UAT (ubuntu-latest)",
            "NuGet Restore & UAT (windows-latest)",
            "Analyze (csharp)",
            "Analyze (actions)",
            "GitGuardian Security Checks"
        })
        {
            Assert.Contains(expectedCheck, releasesDoc);
        }

        foreach (var expectedTopic in new[]
        {
            "Milestone Cadence",
            "v1.2.0-sre-hardening-and-batch-intelligence",
            "Branch Protection Ruleset",
            "dependabot.yml",
            "CODEOWNERS",
            "--locked-mode",
            "fde-AI-prompts",
            "--prompt-branch"
        })
        {
            Assert.Contains(expectedTopic, releasesDoc);
        }
    }
}
