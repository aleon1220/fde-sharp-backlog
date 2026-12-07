using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;
using SmartBacklogAssistant.Workflow;

namespace SmartBacklogAssistant.Tests.Unit;

public sealed class RuntimeEnvironmentServiceTests
{
    private readonly RuntimeEnvironmentService _sut = new();

    [Fact]
    public void Inspect_DefaultsToGoogleGeminiAndCapturesOsAndBuildMetadata()
    {
        var info = _sut.Inspect();

        Assert.NotEmpty(info.OsPlatform);
        Assert.NotEmpty(info.OsDescription);
        Assert.NotEmpty(info.OsArchitecture);
        Assert.NotEmpty(info.ProcessArchitecture);
        Assert.Contains(".NET", info.FrameworkDescription);
        Assert.NotEmpty(info.BuildVersion);
        Assert.NotEmpty(info.BuildConfiguration);
        Assert.Equal(AiProviderType.GoogleGemini, info.EnabledProvider);
        Assert.Contains("Google Gemini", info.EnabledAiModel);
        Assert.Contains(RuntimeEnvironmentService.DefaultGeminiModel, info.EnabledAiModel);
        Assert.Equal("https://aistudio.google.com/api-keys", info.KeyPortalUrl);
    }

    [Fact]
    public void FormatRuntimeBanner_IncludesOsRunningBuildInfoEnabledAiModelAndMaskedKey()
    {
        var info = _sut.Inspect(AiProviderType.GoogleGemini, "gemini-2.5-flash");
        var secret = new GeminiSecretResolution(
            ApiKey: "AIzaSySecretKey7788",
            MaskedKey: "****7788",
            Source: SecretSource.EnvironmentVariable,
            SourceDetail: "OS Environment Variable (GEMINI_API_KEY)",
            KeyPortalUrl: GeminiSecretProvider.GeminiApiKeysUrl);

        var banner = _sut.FormatRuntimeBanner(info, secret);

        Assert.Contains("OS Running", banner);
        Assert.Contains(info.OsPlatform, banner);
        Assert.Contains("Build Info", banner);
        Assert.Contains(info.BuildVersion, banner);
        Assert.Contains(info.BuildConfiguration, banner);
        Assert.Contains(info.FrameworkDescription, banner);
        Assert.Contains("AI Model Enabled : Google Gemini (gemini-2.5-flash)", banner);
        Assert.Contains("OS Environment Variable (GEMINI_API_KEY) [****7788]", banner);
        Assert.Contains("https://aistudio.google.com/api-keys", banner);
        Assert.DoesNotContain("AIzaSySecretKey7788", banner);
    }

    [Fact]
    public void InspectAndFormatProviderCode_SupportsOpenAiGateway()
    {
        var defaultInfo = _sut.Inspect(AiProviderType.OpenAiGateway);
        Assert.Equal(AiProviderType.OpenAiGateway, defaultInfo.EnabledProvider);
        Assert.Equal($"OpenAI Gateway ({RuntimeEnvironmentService.DefaultOpenAiModel})", defaultInfo.EnabledAiModel);

        var customInfo = _sut.Inspect(AiProviderType.OpenAiGateway, "gpt-4.1-mini");
        Assert.Equal("OpenAI Gateway (gpt-4.1-mini)", customInfo.EnabledAiModel);
        Assert.Equal("openai", RuntimeEnvironmentService.FormatProviderCode(AiProviderType.OpenAiGateway));
    }

    [Fact]
    public void DefaultGeminiModel_AndCliReplHelp_MaintainMetadataAndShortcutParity()
    {
        Assert.Equal("gemini-3.8-flash", RuntimeEnvironmentService.DefaultGeminiModel);

        using var cliHelpOut = new StringWriter();
        Program.PrintHelp(cliHelpOut);
        var cliHelp = cliHelpOut.ToString();

        using var replHelpOut = new StringWriter();
        CliMenuRunner.WriteReplHelp(new ConsoleColorWriter(replHelpOut, enableColor: false));
        var replHelp = replHelpOut.ToString();

        string[] slashCommands =
        [
            "/wizard", "/generate", "/draft", "/process", "/preview", "/copy",
            "/verbosity", "/log-level", "/log-format", "/verbose", "/settings",
            "/providers", "/provider", "/keys", "/status", "/config", "/models",
            "/theme", "/json", "/live", "/help", "/clear", "/exit"
        ];

        foreach (var cmd in slashCommands)
        {
            Assert.Contains(cmd, cliHelp);
            Assert.Contains(cmd, replHelp);
        }

        Assert.Contains("[0-4]", cliHelp);
        Assert.Contains("[w/g/d/p/v/s/c/?/q]", cliHelp);
        Assert.Contains("[0] Exit", replHelp);
        Assert.Contains("[w] Orchestrator", replHelp);
        Assert.Contains("[q] Quit", replHelp);
        Assert.Contains("simple, clean, raw, md", cliHelp);
        Assert.Contains("simple|clean|raw|md", replHelp);
    }
}
