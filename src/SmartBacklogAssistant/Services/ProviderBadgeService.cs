using System.Reflection;
using System.Text;
using SmartBacklogAssistant.Domain;

namespace SmartBacklogAssistant.Services;

public sealed record ProviderBadgeDescriptor(
    AiProviderType Provider,
    string Code,
    string DisplayName,
    string AsciiTag,
    string UnicodeGlyph,
    ConsoleColor BrandColor,
    string SvgFileName,
    string SvgResourceName,
    string AccessibleLabel,
    string BrandOwner,
    string LicenseNotice);

public sealed record OfficialSvgBadge(
    AiProviderType Provider,
    string Code,
    string DisplayName,
    string AccessibleLabel,
    string SvgFileName,
    string SvgMarkup,
    string BrandOwner,
    string LicenseNotice);

/// <summary>
/// Registry and CLI/TUI renderer for AI provider brand badges.
/// Bundles accessible official SVGs from <c>assets/badges/</c> with licensing attribution
/// alongside ANSI-colored Unicode and plain ASCII-fallback terminal badges.
/// </summary>
public static class ProviderBadgeService
{
    private const string EmbeddedResourcePrefix = "SmartBacklogAssistant.assets.badges.";

    private static readonly IReadOnlyDictionary<AiProviderType, ProviderBadgeDescriptor> Registry =
        new Dictionary<AiProviderType, ProviderBadgeDescriptor>
        {
            [AiProviderType.GoogleGemini] = new(
                Provider: AiProviderType.GoogleGemini,
                Code: "gemini",
                DisplayName: "Google Gemini",
                AsciiTag: "[Gemini]",
                UnicodeGlyph: "\u2726",
                BrandColor: ConsoleColor.Cyan,
                SvgFileName: "google-gemini.svg",
                SvgResourceName: $"{EmbeddedResourcePrefix}google-gemini.svg",
                AccessibleLabel: "Google Gemini AI provider logo",
                BrandOwner: "Google LLC",
                LicenseNotice: "MIT distribution via thesvg.org (gemini.google.com brand guidelines)"),

            [AiProviderType.XaiGrok] = new(
                Provider: AiProviderType.XaiGrok,
                Code: "grok",
                DisplayName: "xAI Grok",
                AsciiTag: "[Grok]",
                UnicodeGlyph: "\U0001D54F",
                BrandColor: ConsoleColor.Magenta,
                SvgFileName: "xai-grok.svg",
                SvgResourceName: $"{EmbeddedResourcePrefix}xai-grok.svg",
                AccessibleLabel: "xAI Grok AI provider logo",
                BrandOwner: "xAI Corp.",
                LicenseNotice: "MIT distribution via thesvg.org (x.ai brand guidelines)"),

            [AiProviderType.OpenAiGateway] = new(
                Provider: AiProviderType.OpenAiGateway,
                Code: "openai",
                DisplayName: "OpenAI Gateway",
                AsciiTag: "[OpenAI]",
                UnicodeGlyph: "\u25CE",
                BrandColor: ConsoleColor.Green,
                SvgFileName: "openai.svg",
                SvgResourceName: $"{EmbeddedResourcePrefix}openai.svg",
                AccessibleLabel: "OpenAI AI provider logo",
                BrandOwner: "OpenAI, L.L.C.",
                LicenseNotice: "MIT distribution via thesvg.org (openai.com/brand guidelines)"),

            [AiProviderType.GitHubCopilot] = new(
                Provider: AiProviderType.GitHubCopilot,
                Code: "copilot-sdk",
                DisplayName: "GitHub Copilot",
                AsciiTag: "[Copilot]",
                UnicodeGlyph: "\u2B21",
                BrandColor: ConsoleColor.White,
                SvgFileName: "github-copilot.svg",
                SvgResourceName: $"{EmbeddedResourcePrefix}github-copilot.svg",
                AccessibleLabel: "GitHub Copilot AI provider logo",
                BrandOwner: "GitHub, Inc.",
                LicenseNotice: "MIT distribution via thesvg.org (github.com/logos guidelines)"),

            [AiProviderType.AzureOpenAi] = new(
                Provider: AiProviderType.AzureOpenAi,
                Code: "azure",
                DisplayName: "Azure OpenAI",
                AsciiTag: "[Azure]",
                UnicodeGlyph: "\u25C6",
                BrandColor: ConsoleColor.Blue,
                SvgFileName: "azure-openai.svg",
                SvgResourceName: $"{EmbeddedResourcePrefix}azure-openai.svg",
                AccessibleLabel: "Azure OpenAI provider logo",
                BrandOwner: "Microsoft Corporation",
                LicenseNotice: "MIT distribution via thesvg.org (Microsoft Azure icon terms)"),

            [AiProviderType.AnthropicClaude] = new(
                Provider: AiProviderType.AnthropicClaude,
                Code: "claude",
                DisplayName: "Anthropic Claude",
                AsciiTag: "[Claude]",
                UnicodeGlyph: "\u273B",
                BrandColor: ConsoleColor.DarkYellow,
                SvgFileName: "anthropic-claude.svg",
                SvgResourceName: $"{EmbeddedResourcePrefix}anthropic-claude.svg",
                AccessibleLabel: "Anthropic Claude AI provider logo",
                BrandOwner: "Anthropic PBC",
                LicenseNotice: "MIT distribution via thesvg.org (anthropic.com brand guidelines)"),

            [AiProviderType.ManualPrompt] = new(
                Provider: AiProviderType.ManualPrompt,
                Code: "manual",
                DisplayName: "Manual Prompt",
                AsciiTag: "[Manual]",
                UnicodeGlyph: "\u25A4",
                BrandColor: ConsoleColor.Gray,
                SvgFileName: "manual-prompt.svg",
                SvgResourceName: $"{EmbeddedResourcePrefix}manual-prompt.svg",
                AccessibleLabel: "Manual Prompt Markdown workflow icon",
                BrandOwner: "SmartBacklogAssistant",
                LicenseNotice: "Repository MIT LICENSE")
        };

    public static IReadOnlyList<ProviderBadgeDescriptor> GetAllBadges() =>
    [
        Registry[AiProviderType.GoogleGemini],
        Registry[AiProviderType.GitHubCopilot],
        Registry[AiProviderType.OpenAiGateway],
        Registry[AiProviderType.XaiGrok],
        Registry[AiProviderType.AzureOpenAi],
        Registry[AiProviderType.AnthropicClaude],
        Registry[AiProviderType.ManualPrompt]
    ];

    public static ProviderBadgeDescriptor GetBadge(AiProviderType provider) =>
        Registry.TryGetValue(provider, out var descriptor)
            ? descriptor
            : Registry[AiProviderType.ManualPrompt];

    public static OfficialSvgBadge? TryGetOfficialSvgBadge(AiProviderType provider)
    {
        var badge = GetBadge(provider);
        var markup = TryLoadSvgMarkup(badge);
        if (string.IsNullOrWhiteSpace(markup))
        {
            return null;
        }

        return new OfficialSvgBadge(
            Provider: badge.Provider,
            Code: badge.Code,
            DisplayName: badge.DisplayName,
            AccessibleLabel: badge.AccessibleLabel,
            SvgFileName: badge.SvgFileName,
            SvgMarkup: markup,
            BrandOwner: badge.BrandOwner,
            LicenseNotice: badge.LicenseNotice);
    }

    public static string FormatCliBadge(
        AiProviderType provider,
        bool includeDisplayName = true,
        bool? preferUnicode = null)
    {
        var badge = GetBadge(provider);
        var useUnicode = preferUnicode ?? SupportsInteractiveUnicode();
        var symbol = useUnicode ? badge.UnicodeGlyph : badge.AsciiTag;
        return includeDisplayName ? $"{symbol} {badge.DisplayName}" : symbol;
    }

    public static void WriteBadge(
        ConsoleColorWriter color,
        AiProviderType provider,
        bool includeDisplayName = true,
        bool? preferUnicode = null)
    {
        ArgumentNullException.ThrowIfNull(color);

        var badge = GetBadge(provider);
        var useUnicode = preferUnicode ?? (color.UseColor && SupportsInteractiveUnicode());
        if (useUnicode)
        {
            color.WriteColored(badge.UnicodeGlyph, badge.BrandColor);
            if (includeDisplayName)
            {
                color.Write(" ");
                color.Write(badge.DisplayName);
            }
        }
        else
        {
            color.Write(badge.AsciiTag);
            if (includeDisplayName)
            {
                color.Write(" ");
                color.Write(badge.DisplayName);
            }
        }
    }

    public static bool SupportsInteractiveUnicode(Func<string, string?>? environmentReader = null)
    {
        var readEnv = environmentReader ?? Environment.GetEnvironmentVariable;
        var noColor = readEnv("NO_COLOR");
        if (!string.IsNullOrEmpty(noColor))
        {
            return false;
        }

        if (Console.IsOutputRedirected)
        {
            return false;
        }

        var term = readEnv("TERM");
        if (string.Equals(term, "dumb", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var encoding = Console.OutputEncoding;
        if (encoding.CodePage == Encoding.UTF8.CodePage ||
            encoding.WebName.Contains("utf", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(readEnv("WT_SESSION")) ||
               !string.IsNullOrWhiteSpace(readEnv("TERM_PROGRAM"));
    }

    private static string? TryLoadSvgMarkup(ProviderBadgeDescriptor descriptor)
    {
        var assembly = typeof(ProviderBadgeService).Assembly;
        using var stream = assembly.GetManifestResourceStream(descriptor.SvgResourceName);
        if (stream is not null)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd().Trim();
        }

        foreach (var candidateRoot in new[]
        {
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory()
        })
        {
            var diskPath = Path.Combine(candidateRoot, "assets", "badges", descriptor.SvgFileName);
            if (File.Exists(diskPath))
            {
                return File.ReadAllText(diskPath, Encoding.UTF8).Trim();
            }
        }

        return null;
    }
}
