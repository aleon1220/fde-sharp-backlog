using System.Text.Json;
using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;

namespace SmartBacklogAssistant.Tests.Unit;

public sealed class CliSettingsServiceTests : IDisposable
{
    private static readonly string RepositoryRoot = TestPaths.RepositoryRoot;

    private readonly string _tempRoot;

    public CliSettingsServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"sba-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void Load_WhenSettingsFileDoesNotExist_ReturnsDefaultWithJsonFileOutFalse()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var workspace = workspaceService.Resolve(_tempRoot);
        var sut = new CliSettingsService();

        var settings = sut.Load(workspace);

        Assert.False(settings.JsonFileOut);
        Assert.Equal(CliThemeStyle.Agy, settings.Theme);
    }

    [Fact]
    public void SaveAndLoad_PersistsSettingsJsonToWorkspaceProjectRoot()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var workspace = workspaceService.Resolve(_tempRoot);
        var sut = new CliSettingsService();

        var savedPath = sut.Save(workspace, new CliSettings(JsonFileOut: true, Theme: CliThemeStyle.Uv));

        Assert.True(File.Exists(savedPath));
        Assert.EndsWith("settings.json", savedPath, StringComparison.OrdinalIgnoreCase);

        var loaded = sut.Load(workspace);
        Assert.True(loaded.JsonFileOut);
        Assert.Equal(CliThemeStyle.Uv, loaded.Theme);
    }

    [Fact]
    public void LoadFromPath_WhenFileContainsMalformedJson_ReturnsSafeDefaults()
    {
        var malformedPath = Path.Combine(_tempRoot, "settings.json");
        File.WriteAllText(malformedPath, "{ invalid-json ");
        var sut = new CliSettingsService();

        var settings = sut.LoadFromPath(malformedPath);

        Assert.False(settings.JsonFileOut);
    }

    [Fact]
    public void SaveAndLoad_PersistsLogLevelAndLogFormatAsCamelCaseStringsAndSupportsLegacyJson()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var workspace = workspaceService.Resolve(_tempRoot);
        var sut = new CliSettingsService();

        var savedPath = sut.Save(
            workspace,
            new CliSettings(
                JsonFileOut: false,
                Theme: CliThemeStyle.Kubectl,
                LogLevel: Microsoft.Extensions.Logging.LogLevel.Debug,
                LogFormat: LogOutputFormat.Json));

        var rawJson = File.ReadAllText(savedPath);
        Assert.Contains("\"logLevel\": \"debug\"", rawJson);
        Assert.Contains("\"logFormat\": \"json\"", rawJson);

        var loaded = sut.Load(workspace);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Debug, loaded.LogLevel);
        Assert.Equal(LogOutputFormat.Json, loaded.LogFormat);

        // Legacy settings.json without logLevel/logFormat continues to deserialize cleanly
        File.WriteAllText(savedPath, """{"jsonFileOut":true,"theme":"uv"}""");
        var legacy = sut.Load(workspace);
        Assert.True(legacy.JsonFileOut);
        Assert.Equal(CliThemeStyle.Uv, legacy.Theme);
        Assert.Null(legacy.LogLevel);
        Assert.Null(legacy.LogFormat);
        Assert.Null(legacy.OpenAiBaseUrl);
        Assert.Null(legacy.OpenAiWireApi);
    }

    [Fact]
    public void SaveAndLoad_PersistsOpenAiGatewaySettingsWithoutSecrets()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var workspace = workspaceService.Resolve(_tempRoot);
        var sut = new CliSettingsService();

        var savedPath = sut.Save(
            workspace,
            new CliSettings(
                PreferredProvider: AiProviderType.OpenAiGateway,
                ModelName: "gpt-4.1-mini",
                OpenAiBaseUrl: "https://gateway.internal/v1",
                OpenAiWireApi: "responses"));

        var rawJson = File.ReadAllText(savedPath);
        Assert.Contains("\"preferredProvider\": \"openAiGateway\"", rawJson);
        Assert.Contains("\"openAiBaseUrl\": \"https://gateway.internal/v1\"", rawJson);
        Assert.Contains("\"openAiWireApi\": \"responses\"", rawJson);
        Assert.DoesNotContain("apiKey", rawJson, StringComparison.OrdinalIgnoreCase);

        var loaded = sut.Load(workspace);
        Assert.Equal(AiProviderType.OpenAiGateway, loaded.PreferredProvider);
        Assert.Equal("gpt-4.1-mini", loaded.ModelName);
        Assert.Equal("https://gateway.internal/v1", loaded.OpenAiBaseUrl);
        Assert.Equal("responses", loaded.OpenAiWireApi);
    }

    [Fact]
    public void Gitignore_ExcludesWorkspaceSettingsJsonWhilePreservingVsCodeSettings()
    {
        var gitignorePath = Path.Combine(RepositoryRoot, ".gitignore");
        Assert.True(File.Exists(gitignorePath), $"Expected .gitignore at '{gitignorePath}'.");

        var lines = File.ReadAllLines(gitignorePath)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith('#'))
            .ToArray();

        Assert.Contains("settings.json", lines);
        Assert.Contains("**/smart-backlog-assistant/settings.json", lines);
        Assert.Contains("!.vscode/settings.json", lines);
    }

    [Fact]
    public void SettingsSchemaAndExampleTemplate_CoverAllCliSettingsFieldsWithoutSecrets()
    {
        var schemaPath = Path.Combine(RepositoryRoot, "schemas", "settings.schema.json");
        var examplePath = Path.Combine(RepositoryRoot, "schemas", "settings.example.json");
        Assert.True(File.Exists(schemaPath), $"Expected schema at '{schemaPath}'.");
        Assert.True(File.Exists(examplePath), $"Expected template at '{examplePath}'.");

        using var schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath));
        var root = schemaDoc.RootElement;
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", root.GetProperty("$schema").GetString());
        Assert.False(root.GetProperty("additionalProperties").GetBoolean());

        var propertiesElement = root.GetProperty("properties");
        var schemaPropNames = propertiesElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("$schema", schemaPropNames);

        foreach (var clrProp in typeof(CliSettings).GetProperties())
        {
            var camelName = JsonNamingPolicy.CamelCase.ConvertName(clrProp.Name);
            Assert.Contains(camelName, schemaPropNames);
            var propObj = propertiesElement.GetProperty(camelName);
            Assert.False(string.IsNullOrWhiteSpace(propObj.GetProperty("description").GetString()));
        }

        var providerEnum = propertiesElement.GetProperty("preferredProvider").GetProperty("enum")
            .EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.String)
            .Select(e => e.GetString()!)
            .ToArray();
        Assert.Contains("googleGemini", providerEnum);
        Assert.Contains("xaiGrok", providerEnum);
        Assert.Contains("openAiGateway", providerEnum);

        var exampleText = File.ReadAllText(examplePath);
        Assert.DoesNotContain("apiKey", exampleText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", exampleText, StringComparison.OrdinalIgnoreCase);

        var sut = new CliSettingsService();
        var loadedExample = sut.LoadFromPath(examplePath);
        Assert.False(loadedExample.JsonFileOut);
        Assert.Equal(CliThemeStyle.Agy, loadedExample.Theme);
        Assert.Equal(AiProviderType.GoogleGemini, loadedExample.PreferredProvider);
        Assert.Equal(OutcomeVerbosity.Balanced, loadedExample.DefaultVerbosity);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, loadedExample.LogLevel);
        Assert.Equal(LogOutputFormat.Text, loadedExample.LogFormat);
    }

    [Fact]
    public void WritePrettySettingsJson_FormatsDefaultsAndIndentsCompactFileOnDisk()
    {
        var workspaceService = new WorkspacePathService(environmentReader: _ => null);
        var workspace = workspaceService.Resolve(_tempRoot);
        var sut = new CliSettingsService();

        var defaultsJson = sut.FormatPrettyJson(new CliSettings(JsonFileOut: true, Theme: CliThemeStyle.Uv));
        Assert.Contains("\n", defaultsJson);
        Assert.Contains("\"jsonFileOut\": true", defaultsJson);
        Assert.Contains("\"theme\": \"uv\"", defaultsJson);

        using var unsavedOut = new StringWriter();
        sut.WritePrettySettingsJson(
            workspace,
            new CliSettings(),
            new ConsoleColorWriter(unsavedOut, enableColor: false));
        var unsavedText = unsavedOut.ToString();
        Assert.Contains("=== Settings JSON (", unsavedText);
        Assert.Contains("not written to disk yet", unsavedText);
        Assert.Contains("\"jsonFileOut\": false", unsavedText);

        var settingsPath = sut.GetSettingsFilePath(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        File.WriteAllText(settingsPath, """{"jsonFileOut":true,"theme":"kubectl"}""");

        using var savedOut = new StringWriter();
        sut.WritePrettySettingsJson(
            workspace,
            sut.Load(workspace),
            new ConsoleColorWriter(savedOut, enableColor: false));
        var savedText = savedOut.ToString();
        Assert.Contains("persisted on disk", savedText);
        Assert.Contains("\"jsonFileOut\": true", savedText);
        Assert.Contains("\"theme\": \"kubectl\"", savedText);
        Assert.DoesNotContain("not written to disk yet", savedText);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }
}

