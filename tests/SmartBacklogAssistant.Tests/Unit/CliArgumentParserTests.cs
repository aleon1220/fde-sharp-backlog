namespace SmartBacklogAssistant.Tests.Unit;

public sealed class CliArgumentParserTests
{
    [Fact]
    public void ParseArgs_WithNoArguments_ReturnsDefaultOptions()
    {
        var options = Program.ParseArgs([]);

        Assert.Equal("samples/raw-notes.txt", options.InputFilePath);
        Assert.Equal("prompts/ai-user-story-work-item-prompt.md", options.PromptFilePath);
        Assert.Null(options.ProviderInput);
        Assert.Null(options.BacklogTypeInput);
        Assert.Equal("output", options.OutputDirectory);
        Assert.False(options.NonInteractive);
        Assert.Null(options.JsonFileOut);
        Assert.Null(options.GeminiLive);
    }

    [Fact]
    public void ParseArgs_WithLiveAndOfflineFlags_ParsesGeminiLiveSetting()
    {
        Assert.True(Program.ParseArgs(["--gemini-live"]).GeminiLive);
        Assert.False(Program.ParseArgs(["--offline"]).GeminiLive);
    }

    [Theory]
    [InlineData(new[] { "--json-out" }, true)]
    [InlineData(new[] { "--json-out", "true" }, true)]
    [InlineData(new[] { "--json-out", "false" }, false)]
    [InlineData(new[] { "--no-json-out" }, false)]
    public void ParseArgs_WithJsonOutFlags_ParsesExpectedJsonFileOutSetting(string[] args, bool expected)
    {
        var options = Program.ParseArgs(args);

        Assert.Equal(expected, options.JsonFileOut);
    }

    [Fact]
    public void ParseArgs_WithExplicitArguments_ParsesAllFlags()
    {
        string[] args =
        [
            "--input", "custom/notes.txt",
            "--prompt", "custom/prompt.md",
            "--provider", "gemini",
            "--api-key", "gem-12345",
            "--model", "gemini-3.8-flash",
            "--gemini-live",
            "--type", "Type02",
            "--output-dir", "artifacts",
            "--non-interactive"
        ];

        var options = Program.ParseArgs(args);

        Assert.Equal("custom/notes.txt", options.InputFilePath);
        Assert.Equal("custom/prompt.md", options.PromptFilePath);
        Assert.Equal("gemini", options.ProviderInput);
        Assert.Equal("gem-12345", options.ApiKey);
        Assert.Equal("gemini-3.8-flash", options.ModelName);
        Assert.True(options.GeminiLive);
        Assert.Equal("Type02", options.BacklogTypeInput);
        Assert.Equal("artifacts", options.OutputDirectory);
        Assert.True(options.NonInteractive);
    }

    [Fact]
    public void ParseArgs_WithWorkspaceAndGoalArguments_ParsesWorkspaceAndGoalAndMenuFlags()
    {
        string[] args =
        [
            "--workspace", "/mnt/c/workspace",
            "--goal", "Add Redis Distributed Cache",
            "--type", "02",
            "--menu"
        ];

        var options = Program.ParseArgs(args);

        Assert.Equal("/mnt/c/workspace", options.WorkspaceRoot);
        Assert.Equal("Add Redis Distributed Cache", options.GoalTitle);
        Assert.Equal("02", options.BacklogTypeInput);
        Assert.True(options.ForceMenu);
    }

    [Fact]
    public void ParseArgs_WithListModelsFlag_EnablesGeminiModelListing()
    {
        var options = Program.ParseArgs(["--list-models", "--non-interactive"]);

        Assert.True(options.ListGeminiModels);
        Assert.True(options.NonInteractive);
    }

    [Fact]
    public void ShouldLaunchMenu_WhenDefaultInteractiveRun_ReturnsTrue()
    {
        string[] args = [];
        var options = Program.ParseArgs(args);

        Assert.True(Program.ShouldLaunchMenu(args, options));
    }

    [Fact]
    public void ShouldLaunchMenu_WhenNonInteractiveOrDirectFlagsProvided_ReturnsFalse()
    {
        string[] args = ["--type", "Type01", "--non-interactive"];
        var options = Program.ParseArgs(args);

        Assert.False(Program.ShouldLaunchMenu(args, options));
    }

    [Fact]
    public void ParseArgs_WithDraftSubcommandAndShortFlags_ParsesGoalTypeOutputAndDryRun()
    {
        string[] args = ["draft", "Implement Ergonomic CLI", "-t", "both", "-o", "json", "--dry-run"];

        var options = Program.ParseArgs(args);

        Assert.Equal("draft", options.Subcommand);
        Assert.Equal("Implement Ergonomic CLI", options.GoalTitle);
        Assert.Equal("both", options.BacklogTypeInput);
        Assert.True(options.CombinedOutput);
        Assert.True(options.JsonFileOut);
        Assert.True(options.DryRun);
        Assert.False(Program.ShouldLaunchMenu(args, options));
    }

    [Theory]
    [InlineData("doctor")]
    [InlineData("status")]
    [InlineData("--doctor")]
    public void ParseArgs_WithDoctorOrStatus_EnablesShowDoctorStatusAndSkipsMenu(string arg)
    {
        string[] args = [arg];

        var options = Program.ParseArgs(args);

        Assert.True(options.ShowDoctorStatus);
        Assert.False(Program.ShouldLaunchMenu(args, options));
    }

    [Fact]
    public void ParseArgs_WithRunSubcommandAndPositionalFile_UsesPositionalInputFilePath()
    {
        string[] args = ["run", "samples/custom-notes.md", "-t", "02"];

        var options = Program.ParseArgs(args);

        Assert.Equal("run", options.Subcommand);
        Assert.Equal("samples/custom-notes.md", options.InputFilePath);
        Assert.Equal("02", options.BacklogTypeInput);
        Assert.False(Program.ShouldLaunchMenu(args, options));
    }

    [Fact]
    public void ParseArgs_WithProcessSubcommandAndFlagsBeforeOrAfterPositional_ParsesTargetDryRunAndJson()
    {
        string[] args = ["process", "--dry-run", "all", "--json"];

        var options = Program.ParseArgs(args);

        Assert.Equal("run", options.Subcommand);
        Assert.Equal("all", options.InputFilePath);
        Assert.True(options.DryRun);
        Assert.True(options.JsonFileOut);
        Assert.False(Program.ShouldLaunchMenu(args, options));
    }

    [Fact]
    public void ParseArgs_WithDraftFlagsBeforeGoalAndPreviewFlag_ParsesGoalAndPreview()
    {
        string[] args = ["draft", "--type", "02", "Add Redis Cache", "--preview"];

        var options = Program.ParseArgs(args);

        Assert.Equal("draft", options.Subcommand);
        Assert.Equal("Add Redis Cache", options.GoalTitle);
        Assert.Equal("02", options.BacklogTypeInput);
        Assert.True(options.DryRun);
        Assert.False(Program.ShouldLaunchMenu(args, options));
    }

    [Fact]
    public void ParseArgs_WithConfigSubcommand_SkipsInteractiveMenu()
    {
        string[] args = ["config", "--json", "on", "--in", "./in", "--out", "./out"];

        var options = Program.ParseArgs(args);

        Assert.Equal("config", options.Subcommand);
        Assert.True(options.JsonFileOut);
        Assert.False(Program.ShouldLaunchMenu(args, options));
    }

    [Fact]
    public void ParseArgs_WithGlobalFlagsBeforeSubcommand_ParsesSubcommandCorrectly()
    {
        string[] args = ["--workspace", "/tmp/ws", "--theme", "uv", "status"];

        var options = Program.ParseArgs(args);

        Assert.Equal("doctor", options.Subcommand);
        Assert.Equal("/tmp/ws", options.WorkspaceRoot);
        Assert.Equal("uv", options.CliTheme);
        Assert.True(options.ShowDoctorStatus);
        Assert.False(Program.ShouldLaunchMenu(args, options));
    }

    [Fact]
    public void ParseArgs_WithModelsSubcommandAndCopilotProvider_EnablesModelListing()
    {
        string[] args = ["models", "--provider", "copilot-sdk"];

        var options = Program.ParseArgs(args);

        Assert.Equal("models", options.Subcommand);
        Assert.True(options.ListGeminiModels);
        Assert.Equal("copilot-sdk", options.ProviderInput);
        Assert.False(Program.ShouldLaunchMenu(args, options));
    }

    [Fact]
    public void ParseArgs_WithDraftDetailsAndSearchFlags_ParsesContextAndWebSearchGrounding()
    {
        string[] args =
        [
            "draft",
            "Check Geocaching 2026 hiding movie theme",
            "-t", "02",
            "-d", "Include hiding rules and dates",
            "--search",
            "--preview"
        ];

        var options = Program.ParseArgs(args);

        Assert.Equal("draft", options.Subcommand);
        Assert.Equal("Check Geocaching 2026 hiding movie theme", options.GoalTitle);
        Assert.Equal("02", options.BacklogTypeInput);
        Assert.Equal("Include hiding rules and dates", options.GoalContext);
        Assert.True(options.WebSearchGrounding);
        Assert.True(options.DryRun);
        Assert.False(Program.ShouldLaunchMenu(args, options));
    }

    [Fact]
    public void ParseArgs_WithContextAndWebAliases_ParsesGoalContextAndSearch()
    {
        string[] args = ["draft", "Verify release dates", "-c", "Focus on Q3 deadlines", "--web"];

        var options = Program.ParseArgs(args);

        Assert.Equal("Verify release dates", options.GoalTitle);
        Assert.Equal("Focus on Q3 deadlines", options.GoalContext);
        Assert.True(options.WebSearchGrounding);
        Assert.False(Program.ShouldLaunchMenu(args, options));
    }

    [Fact]
    public void ParseArgs_WithLogLevelLogFormatVerboseAndQuietFlags_ParsesExpectedOptions()
    {
        var separated = Program.ParseArgs(["draft", "Goal", "--log-level", "debug", "--log-format", "json"]);
        Assert.Equal("debug", separated.LogLevelInput);
        Assert.Equal("json", separated.LogFormatInput);
        Assert.False(separated.Verbose);
        Assert.False(separated.Quiet);

        var inlineEquals = Program.ParseArgs(["status", "--log-level=trace", "--log-format=text"]);
        Assert.Equal("trace", inlineEquals.LogLevelInput);
        Assert.Equal("text", inlineEquals.LogFormatInput);
        Assert.True(inlineEquals.ShowDoctorStatus);

        var verboseShort = Program.ParseArgs(["-V", "status"]);
        Assert.True(verboseShort.Verbose);
        Assert.False(verboseShort.ShowVersion);

        var versionShort = Program.ParseArgs(["-v"]);
        Assert.True(versionShort.ShowVersion);
        Assert.False(versionShort.Verbose);

        var quietShort = Program.ParseArgs(["-q", "draft", "Goal"]);
        Assert.True(quietShort.Quiet);
        Assert.False(quietShort.Verbose);
    }

    [Theory]
    [InlineData("status", "--log-level")]
    [InlineData("status", "--log-level=")]
    [InlineData("status", "--log-format")]
    [InlineData("status", "--log-format=")]
    public void ParseArgs_WithMissingLoggingFlagValue_ThrowsArgumentException(string subcommand, string flag)
    {
        Assert.Throws<ArgumentException>(() => Program.ParseArgs([subcommand, flag]));
    }

    [Fact]
    public void ParseArgs_WithOpenAiGatewayFlagsAndAliases_ParsesGatewayUrlAndWireApi()
    {
        var primary = Program.ParseArgs([
            "draft", "Support SSO gateway",
            "--provider", "openai",
            "--gateway-url", "https://proxy.corp.internal/v1",
            "--wire-api", "responses",
            "-m", "gpt-4.1-mini"
        ]);

        Assert.Equal("draft", primary.Subcommand);
        Assert.Equal("openai", primary.ProviderInput);
        Assert.Equal("https://proxy.corp.internal/v1", primary.OpenAiBaseUrl);
        Assert.Equal("responses", primary.OpenAiWireApi);
        Assert.Equal("gpt-4.1-mini", primary.ModelName);

        var aliases = Program.ParseArgs([
            "config",
            "--provider", "openai-gateway",
            "--base-url", "http://localhost:11434/v1",
            "--gateway-api", "chat"
        ]);

        Assert.Equal("config", aliases.Subcommand);
        Assert.Equal("openai-gateway", aliases.ProviderInput);
        Assert.Equal("http://localhost:11434/v1", aliases.OpenAiBaseUrl);
        Assert.Equal("chat", aliases.OpenAiWireApi);
    }

    [Theory]
    [InlineData(new object[] { new string[] { "keys" } })]
    [InlineData(new object[] { new string[] { "keys", "status" } })]
    [InlineData(new object[] { new string[] { "keys", "status", "--json" } })]
    [InlineData(new object[] { new string[] { "keys", "set", "gemini", "--scope", "session" } })]
    [InlineData(new object[] { new string[] { "keys", "set", "openai", "--scope", "user", "--verify", "--api-key", "sk-proj-Test1234567890" } })]
    [InlineData(new object[] { new string[] { "keys", "validate", "claude", "--api-key", "sk-ant-Test1234567890" } })]
    [InlineData(new object[] { new string[] { "keys", "verify", "azure", "--gateway-url", "https://contoso.openai.azure.com" } })]
    [InlineData(new object[] { new string[] { "keys", "clear", "all", "--scope", "all" } })]
    public void ParseArgs_WithKeysSubcommand_NeverLaunchesInteractiveMenu(string[] args)
    {
        var parsed = Program.ParseArgs(args);

        Assert.Equal("keys", parsed.Subcommand);
        Assert.False(Program.ShouldLaunchMenu(args, parsed));
    }

    [Fact]
    public void ParseArgs_KeysSetWithScopeVerifyAndGatewayUrl_PreservesApiKeyAndGatewayUrl()
    {
        var parsed = Program.ParseArgs([
            "keys", "set", "openai",
            "--api-key", "gw-token-1234567890",
            "--gateway-url", "https://proxy.corp.local/v1",
            "--scope", "user",
            "--verify"
        ]);

        Assert.Equal("keys", parsed.Subcommand);
        Assert.Equal("gw-token-1234567890", parsed.ApiKey);
        Assert.Equal("https://proxy.corp.local/v1", parsed.OpenAiBaseUrl);
        Assert.False(Program.ShouldLaunchMenu(["keys", "set", "openai", "--verify"], parsed));
    }

    [Fact]
    public void ParseArgs_WithTimeoutAndFallbackProviderFlags_ParsesAndValidatesTokens()
    {
        var parsed = Program.ParseArgs([
            "process", "all",
            "--provider", "gemini",
            "--timeout", "45",
            "--fallback-provider", "offline",
            "--non-interactive"
        ]);

        Assert.Equal("run", parsed.Subcommand);
        Assert.Equal(45, parsed.TimeoutSeconds);
        Assert.Equal("offline", parsed.FallbackProviderInput);

        var openaiFallback = Program.ParseArgs(["process", "all", "--fallback-provider", "openai", "--timeout=90"]);
        Assert.Equal(90, openaiFallback.TimeoutSeconds);
        Assert.Equal("openai", openaiFallback.FallbackProviderInput);

        var configResetTimeout = Program.ParseArgs(["config", "--timeout", "default"]);
        Assert.Equal("config", configResetTimeout.Subcommand);
        Assert.Null(configResetTimeout.TimeoutSeconds);

        Assert.Throws<ArgumentException>(() => Program.ParseArgs(["process", "all", "--timeout", "0"]));
        Assert.Throws<ArgumentException>(() => Program.ParseArgs(["process", "all", "--timeout", "3601"]));
        Assert.Throws<ArgumentException>(() => Program.ParseArgs(["process", "all", "--timeout"]));
        Assert.Throws<ArgumentException>(() => Program.ParseArgs(["process", "all", "--fallback-provider", "bogus"]));
        Assert.Throws<ArgumentException>(() => Program.ParseArgs(["process", "all", "--fallback-provider"]));
    }
}
