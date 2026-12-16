using System.Net;
using System.Text.RegularExpressions;
using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;
using SmartBacklogAssistant.Workflow;

namespace SmartBacklogAssistant.Tests.Unit;

/// <summary>
/// Contract verification for Milestone #4 / Issue #49:
/// deterministic CLI exit codes (0/1/2/3/130), CLI help vs. REPL slash command parity,
/// live menu/README parity, and zero broken relative Markdown links across repository docs.
/// </summary>
public sealed class CliAndDocsParityContractTests : IDisposable
{
    private static readonly string RepositoryRoot = TestPaths.RepositoryRoot;
    private readonly string _tempWorkspaceRoot;

    public CliAndDocsParityContractTests()
    {
        _tempWorkspaceRoot = Path.Combine(Path.GetTempPath(), $"sba-parity-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempWorkspaceRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempWorkspaceRoot))
        {
            Directory.Delete(_tempWorkspaceRoot, recursive: true);
        }
    }

    private (int ExitCode, string StdOut, string StdErr) RunCli(
        string[] args,
        Func<string, string?>? envReader = null,
        GeminiApiClient? gemini = null,
        OpenAiGatewayClient? openAi = null,
        HttpClient? verifyHttp = null,
        CancellationToken cancellationToken = default)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = Program.Execute(
            args,
            new StringReader(string.Empty),
            stdout,
            stderr,
            environmentReader: envReader ?? (_ => null),
            geminiApiClient: gemini,
            openAiGatewayClient: openAi,
            verificationHttpClient: verifyHttp,
            userSecretsReader: new DotNetUserSecretsReader(Path.Combine(_tempWorkspaceRoot, "missing-secrets.json"), _ => null),
            cancellationToken: cancellationToken);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void HeadlessCli_EmitsDeterministicSemanticExitCodes_AcrossAllCategories()
    {
        // Exit 0: success
        var (statusExit, statusOut, _) = RunCli(["-w", _tempWorkspaceRoot, "status"]);
        Assert.Equal(CliExitCodes.Success, statusExit);
        Assert.Contains("Workspace", statusOut);

        var (draftOkExit, draftOkOut, _) = RunCli(["-w", _tempWorkspaceRoot, "draft", "Verify Semantic Exit Codes", "--type", "01", "--preview", "--offline", "--non-interactive"]);
        Assert.Equal(CliExitCodes.Success, draftOkExit);
        Assert.Contains("Verify Semantic Exit Codes", draftOkOut);

        // Exit 1: runtime / missing input file / upstream provider HTTP error
        var (missingFileExit, _, missingFileErr) = RunCli(["-w", _tempWorkspaceRoot, "process", "nonexistent-notes.txt", "--offline", "--non-interactive"]);
        Assert.Equal(CliExitCodes.RuntimeFailure, missingFileExit);
        Assert.Contains("error:", missingFileErr);

        using var failingOpenAiHandler = new StubHttpMessageHandler(_ => TestHttp.Json("""{"error":{"message":"upstream failure"}}""", HttpStatusCode.BadRequest));
        using var failingOpenAiHttp = new HttpClient(failingOpenAiHandler);
        var failingOpenAiClient = new OpenAiGatewayClient(failingOpenAiHttp);
        var (upstreamExit, _, _) = RunCli(
            ["-w", _tempWorkspaceRoot, "draft", "Verify Upstream Failure", "--provider", "openai", "--api-key", "sk-proj-Test1234567890", "--preview", "--non-interactive"],
            openAi: failingOpenAiClient);
        Assert.Equal(CliExitCodes.RuntimeFailure, upstreamExit);

        using var failingVerifyHandler = new StubHttpMessageHandler(_ => TestHttp.Json("""{"error":{"message":"unauthorized"}}""", HttpStatusCode.Unauthorized));
        using var failingVerifyHttp = new HttpClient(failingVerifyHandler);
        var (liveVerifyFailExit, _, _) = RunCli(
            ["-w", _tempWorkspaceRoot, "keys", "set", "claude", "--api-key", "sk-ant-testkey12345678", "--verify", "--non-interactive"],
            verifyHttp: failingVerifyHttp);
        Assert.Equal(CliExitCodes.RuntimeFailure, liveVerifyFailExit);

        // Exit 2: invalid CLI arguments, unknown flags, validation errors
        var (unknownFlagExit, _, unknownFlagErr) = RunCli(["-w", _tempWorkspaceRoot, "status", "--bogus-flag"]);
        Assert.Equal(CliExitCodes.ValidationFailure, unknownFlagExit);
        Assert.Contains("Unknown CLI flag", unknownFlagErr);

        var (missingValueExit, _, _) = RunCli(["-w", _tempWorkspaceRoot, "process", "all", "--timeout"]);
        Assert.Equal(CliExitCodes.ValidationFailure, missingValueExit);

        var (rangeTimeoutExit, _, _) = RunCli(["-w", _tempWorkspaceRoot, "process", "all", "--timeout", "9999"]);
        Assert.Equal(CliExitCodes.ValidationFailure, rangeTimeoutExit);

        var (badLogLevelExit, _, _) = RunCli(["-w", _tempWorkspaceRoot, "status", "--log-level", "bogus"]);
        Assert.Equal(CliExitCodes.ValidationFailure, badLogLevelExit);

        var (badFallbackExit, _, _) = RunCli(["-w", _tempWorkspaceRoot, "process", "all", "--fallback-provider", "bogus"]);
        Assert.Equal(CliExitCodes.ValidationFailure, badFallbackExit);

        var (missingGoalExit, _, _) = RunCli(["-w", _tempWorkspaceRoot, "draft", "--non-interactive"]);
        Assert.Equal(CliExitCodes.ValidationFailure, missingGoalExit);

        var (badKeyFormatExit, _, _) = RunCli(["-w", _tempWorkspaceRoot, "keys", "set", "openai", "--api-key", "YOUR_API_KEY", "--non-interactive"]);
        Assert.Equal(CliExitCodes.ValidationFailure, badKeyFormatExit);

        // Exit 3: missing API key/token in --non-interactive mode
        var (missingGeminiExit, _, missingGeminiErr) = RunCli(["-w", _tempWorkspaceRoot, "draft", "Goal", "--provider", "gemini", "--non-interactive"]);
        Assert.Equal(CliExitCodes.MissingCredentials, missingGeminiExit);
        Assert.Contains("GEMINI_API_KEY", missingGeminiErr);

        var (missingOpenAiExit, _, missingOpenAiErr) = RunCli(["-w", _tempWorkspaceRoot, "draft", "Goal", "--provider", "openai", "--non-interactive"]);
        Assert.Equal(CliExitCodes.MissingCredentials, missingOpenAiExit);
        Assert.Contains("OPENAI_API_KEY", missingOpenAiErr);

        var (missingGrokExit, _, missingGrokErr) = RunCli(["-w", _tempWorkspaceRoot, "draft", "Goal", "--provider", "grok", "--non-interactive"]);
        Assert.Equal(CliExitCodes.MissingCredentials, missingGrokExit);
        Assert.Contains("XAI_API_KEY", missingGrokErr);

        var (missingKeysSetExit, _, _) = RunCli(["-w", _tempWorkspaceRoot, "keys", "set", "gemini", "--non-interactive"]);
        Assert.Equal(CliExitCodes.MissingCredentials, missingKeysSetExit);

        var (missingKeysVerifyExit, _, _) = RunCli(["-w", _tempWorkspaceRoot, "keys", "verify", "gemini", "--non-interactive"]);
        Assert.Equal(CliExitCodes.MissingCredentials, missingKeysVerifyExit);

        var (missingModelsGeminiExit, _, _) = RunCli(["-w", _tempWorkspaceRoot, "models", "--provider", "gemini", "--non-interactive"]);
        Assert.Equal(CliExitCodes.MissingCredentials, missingModelsGeminiExit);

        // Exit 130: cooperative cancellation
        using var cancelledCts = new CancellationTokenSource();
        cancelledCts.Cancel();
        var (cancelledExit, _, cancelledErr) = RunCli(
            ["-w", _tempWorkspaceRoot, "status"],
            cancellationToken: cancelledCts.Token);
        Assert.Equal(CliExitCodes.Interrupted, cancelledExit);
        Assert.Contains("exit 130", cancelledErr);
    }

    [Fact]
    public void ProgramHelp_CliMenuRunnerSlashCommands_AndUsageDocs_MaintainStrictParity()
    {
        var runnerPath = Path.Combine(RepositoryRoot, "src", "SmartBacklogAssistant", "Workflow", "CliMenuRunner.cs");
        var runnerSource = File.ReadAllText(runnerPath);
        var switchStart = runnerSource.IndexOf("switch (command)", StringComparison.Ordinal);
        Assert.True(switchStart >= 0, "Could not locate slash command dispatcher in CliMenuRunner.cs.");
        var switchEnd = runnerSource.IndexOf("Unknown slash command", switchStart, StringComparison.Ordinal);
        Assert.True(switchEnd > switchStart, "Could not locate end of slash command dispatcher in CliMenuRunner.cs.");

        var switchBody = runnerSource[switchStart..switchEnd];
        var primaryCaseMatches = Regex.Matches(switchBody, @"case\s+""(/[a-z-]+)""");
        var actualSlashCommands = primaryCaseMatches
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(
            CliMenuRunner.CanonicalSlashCommands.ToHashSet(StringComparer.OrdinalIgnoreCase),
            actualSlashCommands);

        using var helpWriter = new StringWriter();
        Program.PrintHelp(helpWriter);
        var rootHelpText = helpWriter.ToString();

        using var replHelpWriter = new StringWriter();
        CliMenuRunner.WriteReplHelp(new ConsoleColorWriter(replHelpWriter));
        var replHelpText = replHelpWriter.ToString();

        var cliDoc = File.ReadAllText(Path.Combine(RepositoryRoot, "docs", "usage", "cli.md"));
        var replDoc = File.ReadAllText(Path.Combine(RepositoryRoot, "docs", "usage", "interactive-repl.md"));

        foreach (var slashCommand in CliMenuRunner.CanonicalSlashCommands)
        {
            Assert.Contains(slashCommand, rootHelpText);
            Assert.Contains(slashCommand, replHelpText);
            Assert.Contains(slashCommand, replDoc);
        }

        var combinedCliDocs = cliDoc + "\n" + replDoc;
        foreach (var subcommand in Program.CanonicalSubcommands)
        {
            Assert.Contains(subcommand, rootHelpText);
            Assert.Contains(subcommand, combinedCliDocs);
        }

        foreach (var documentedSubcommandHelp in new[] { "process", "draft", "preview", "status", "keys", "config", "models", "prompts" })
        {
            var (subHelpCode, subHelpOut, _) = RunCli([documentedSubcommandHelp, "--help"]);
            Assert.Equal(CliExitCodes.Success, subHelpCode);
            Assert.Contains("USAGE:", subHelpOut);
        }

        Assert.Contains("EXIT CODES:", rootHelpText);
        foreach (var exitCodeToken in new[] { "0", "1", "2", "3", "130" })
        {
            Assert.Contains(exitCodeToken, rootHelpText);
            Assert.Contains(exitCodeToken, cliDoc);
        }
    }

    [Fact]
    public void Readme_LiveMenuStructure_AndRepositoryMarkdownLinks_StayInSyncWithoutBrokenLinks()
    {
        var readme = File.ReadAllText(Path.Combine(RepositoryRoot, "README.md"));
        foreach (var expectedToken in new[]
        {
            "actions/workflows/ci.yml/badge.svg",
            "./scripts/setup-dev-env.sh",
            "setup-dev-env.ps1",
            "dotnet run --project src/SmartBacklogAssistant",
            "Containerfile",
            "k8s/smart-backlog-pod.yaml",
            "docs/README.md",
            "docs/usage/cli.md",
            "docs/usage/interactive-repl.md",
            "docs/operations/containers.md"
        })
        {
            Assert.Contains(expectedToken, readme);
        }

        using var replHelpWriter = new StringWriter();
        CliMenuRunner.WriteReplHelp(new ConsoleColorWriter(replHelpWriter));
        var replHelp = replHelpWriter.ToString();
        var replDoc = File.ReadAllText(Path.Combine(RepositoryRoot, "docs", "usage", "interactive-repl.md"));
        foreach (var menuLabel in new[]
        {
            "Backlog Assisted Orchestrator",
            "Create / Generate Backlog",
            "Preview",
            "Settings"
        })
        {
            Assert.Contains(menuLabel, replHelp);
            Assert.Contains(menuLabel, replDoc);
        }

        var markdownFiles = Directory.GetFiles(RepositoryRoot, "*.md", SearchOption.AllDirectories)
            .Where(path =>
            {
                var normalized = path.Replace('\\', '/');
                return !normalized.Contains("/.git/", StringComparison.OrdinalIgnoreCase) &&
                       !normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase) &&
                       !normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.NotEmpty(markdownFiles);
        var brokenLinks = new List<string>();
        var linkPattern = new Regex(@"!?\[[^\]]*\]\(([^)]+)\)", RegexOptions.Compiled);

        foreach (var mdFile in markdownFiles)
        {
            var raw = File.ReadAllText(mdFile);
            var withoutFencedBlocks = Regex.Replace(raw, @"```[\s\S]*?```", string.Empty);
            var withoutInlineCode = Regex.Replace(withoutFencedBlocks, @"`[^`\r\n]+`", string.Empty);
            var baseDir = Path.GetDirectoryName(mdFile)!;

            foreach (Match match in linkPattern.Matches(withoutInlineCode))
            {
                var rawTarget = match.Groups[1].Value.Trim();
                if (string.IsNullOrWhiteSpace(rawTarget))
                {
                    continue;
                }

                var linkTarget = rawTarget.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
                if (linkTarget.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    linkTarget.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    linkTarget.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                    linkTarget.StartsWith('#'))
                {
                    continue;
                }

                var pathWithoutFragment = linkTarget.Split('#', 2)[0];
                if (string.IsNullOrWhiteSpace(pathWithoutFragment))
                {
                    continue;
                }

                var unescaped = Uri.UnescapeDataString(pathWithoutFragment)
                    .Replace('/', Path.DirectorySeparatorChar);
                var resolved = Path.GetFullPath(Path.Combine(baseDir, unescaped));
                if (!File.Exists(resolved) && !Directory.Exists(resolved))
                {
                    var relMd = Path.GetRelativePath(RepositoryRoot, mdFile);
                    brokenLinks.Add($"{relMd} -> {rawTarget}");
                }
            }
        }

        Assert.True(brokenLinks.Count == 0, "Broken relative Markdown links:\n" + string.Join('\n', brokenLinks));
    }
}
