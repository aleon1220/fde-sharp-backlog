using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;

namespace SmartBacklogAssistant.Tests.Unit;

/// <summary>
/// Verifies repository-level NuGet restore hardening deliverables for Milestone #1 / Issue #57:
/// isolated nuget.config, lockfile determinism, caching proxy &amp; fallback feed MSBuild wiring,
/// container locked restore, pre-production restore scripts, CI workflow, and Markdown docs parity.
/// </summary>
public sealed class NuGetHardeningContractTests
{
    private static readonly string RepositoryRoot =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));

    [Fact]
    public void NuGetConfig_IsolatesPackageSourcesAndPinsOfficialNuGetV3Feed()
    {
        var nugetConfigPath = Path.Combine(RepositoryRoot, "nuget.config");
        Assert.True(File.Exists(nugetConfigPath), $"Expected nuget.config at '{nugetConfigPath}'.");

        var doc = XDocument.Load(nugetConfigPath);
        var root = doc.Root;
        Assert.NotNull(root);
        Assert.Equal("configuration", root.Name.LocalName);

        var packageSources = root.Element("packageSources");
        Assert.NotNull(packageSources);
        Assert.Contains(packageSources.Elements(), e => e.Name.LocalName == "clear");

        var nugetOrg = packageSources.Elements("add")
            .FirstOrDefault(e => string.Equals((string?)e.Attribute("key"), "nuget.org", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(nugetOrg);
        Assert.Equal("https://api.nuget.org/v3/index.json", (string?)nugetOrg.Attribute("value"));
        Assert.Equal("3", (string?)nugetOrg.Attribute("protocolVersion"));

        var disabledSources = root.Element("disabledPackageSources");
        Assert.NotNull(disabledSources);
        Assert.Contains(disabledSources.Elements(), e => e.Name.LocalName == "clear");
    }

    [Fact]
    public void DirectoryBuildProps_EnablesLockfilesAndConditionalProxyAndFallbackFeeds()
    {
        var propsPath = Path.Combine(RepositoryRoot, "Directory.Build.props");
        Assert.True(File.Exists(propsPath), $"Expected Directory.Build.props at '{propsPath}'.");

        var doc = XDocument.Load(propsPath);
        var content = File.ReadAllText(propsPath);

        var restoreWithLockFile = doc.Descendants("RestorePackagesWithLockFile").FirstOrDefault();
        Assert.NotNull(restoreWithLockFile);
        Assert.Equal("true", restoreWithLockFile.Value.Trim(), ignoreCase: true);

        var lockedMode = doc.Descendants("RestoreLockedMode").FirstOrDefault();
        Assert.NotNull(lockedMode);
        Assert.Contains("ContinuousIntegrationBuild", (string?)lockedMode.Attribute("Condition") ?? string.Empty);

        Assert.Contains("NUGET_PROXY_FEED_URL", content);
        Assert.Contains("NUGET_PROXY_ONLY", content);
        Assert.Contains("NUGET_FALLBACK_FEED_DIR", content);
        Assert.Contains("NUGET_FALLBACK_PACKAGES_DIR", content);
        Assert.Contains(".nuget/fallback", content);
    }

    [Theory]
    [InlineData("src/SmartBacklogAssistant/packages.lock.json", "Microsoft.Copilot.SDK")]
    [InlineData("tests/SmartBacklogAssistant.Tests/packages.lock.json", "xunit")]
    public void PackagesLockJson_ExistsAndContainsDeterministicNet10Dependencies(string relativePath, string expectedPackage)
    {
        var lockPath = Path.Combine(RepositoryRoot, relativePath);
        Assert.True(File.Exists(lockPath), $"Expected lockfile at '{lockPath}'.");

        using var json = JsonDocument.Parse(File.ReadAllText(lockPath));
        Assert.Equal(1, json.RootElement.GetProperty("version").GetInt32());

        var net10 = json.RootElement.GetProperty("dependencies").GetProperty("net10.0");
        Assert.True(net10.TryGetProperty(expectedPackage, out var pkg), $"Expected '{expectedPackage}' inside '{relativePath}'.");
        Assert.False(string.IsNullOrWhiteSpace(pkg.GetProperty("contentHash").GetString()));
    }

    [Fact]
    public void Containerfile_Scripts_Workflow_AndDocs_EnforceLockedRestoreRetryAndTokenScopedAuth()
    {
        var containerfile = File.ReadAllText(Path.Combine(RepositoryRoot, "Containerfile"));
        Assert.Contains("Directory.Build.props", containerfile);
        Assert.Contains("packages.lock.json", containerfile);
        Assert.Contains("NUGET_ENABLE_ENHANCED_HTTP_RETRY=true", containerfile);
        Assert.Contains("--locked-mode", containerfile);
        Assert.Contains("--no-restore", containerfile);

        var bashScript = File.ReadAllText(Path.Combine(RepositoryRoot, "scripts", "restore-nuget.sh"));
        Assert.Contains("NUGET_ENABLE_ENHANCED_HTTP_RETRY", bashScript);
        Assert.Contains("NUGET_AUTH_TOKEN", bashScript);
        Assert.Contains("NuGetPackageSourceCredentials_upstream_proxy", bashScript);
        Assert.Contains("--locked-mode", bashScript);

        var psScript = File.ReadAllText(Path.Combine(RepositoryRoot, "scripts", "restore-nuget.ps1"));
        Assert.Contains("NUGET_ENABLE_ENHANCED_HTTP_RETRY", psScript);
        Assert.Contains("NUGET_AUTH_TOKEN", psScript);
        Assert.Contains("NuGetPackageSourceCredentials_upstream_proxy", psScript);
        Assert.Contains("--locked-mode", psScript);

        var workflow = File.ReadAllText(Path.Combine(RepositoryRoot, ".github", "workflows", "preprod-nuget-uat.yml"));
        Assert.Contains("NUGET_ENABLE_ENHANCED_HTTP_RETRY: \"true\"", workflow);
        Assert.Contains("NUGET_AUTH_TOKEN: ${{ secrets.GITHUB_TOKEN }}", workflow);
        Assert.Contains("id-token: write", workflow);
        Assert.Contains("--locked-mode", workflow);

        var buildDoc = File.ReadAllText(Path.Combine(RepositoryRoot, "docs", "getting-started", "build-from-source.md"));
        Assert.Contains("packages.lock.json", buildDoc);
        Assert.Contains("NUGET_PROXY_FEED_URL", buildDoc);
        Assert.Contains("NUGET_AUTH_TOKEN", buildDoc);
        Assert.Contains("NUGET_ENABLE_ENHANCED_HTTP_RETRY", buildDoc);
        Assert.Contains("scripts/restore-nuget.sh", buildDoc);

        var backlog = File.ReadAllText(Path.Combine(RepositoryRoot, "docs", "project", "BACKLOG.md"));
        Assert.Contains("SBA-109", backlog);
        Assert.Contains("packages.lock.json", backlog);
        Assert.Contains("Directory.Build.props", backlog);
    }

    [Fact]
    public void CiWorkflow_AndDevBootstrapScripts_EnforceCrossPlatformVerificationAndMaskSecrets()
    {
        var ciWorkflowPath = Path.Combine(RepositoryRoot, ".github", "workflows", "ci.yml");
        Assert.True(File.Exists(ciWorkflowPath), $"Expected CI workflow at '{ciWorkflowPath}'.");
        var ciWorkflow = File.ReadAllText(ciWorkflowPath);

        Assert.Contains("ubuntu-latest", ciWorkflow);
        Assert.Contains("windows-latest", ciWorkflow);
        Assert.Contains("dotnet-version: \"10.0.x\"", ciWorkflow);
        Assert.Contains("./scripts/restore-nuget.sh --locked-mode", ciWorkflow);
        Assert.Contains("./scripts/restore-nuget.ps1 -LockedMode:$true", ciWorkflow);
        Assert.Contains("-p:TreatWarningsAsErrors=true", ciWorkflow);
        Assert.Contains("./scripts/test.sh -c Release --no-build", ciWorkflow);
        Assert.Contains("./scripts/test.ps1 -Configuration Release -NoBuild", ciWorkflow);
        Assert.Contains("./scripts/setup-dev-env.sh", ciWorkflow);
        Assert.Contains("./scripts/setup-dev-env.ps1", ciWorkflow);

        var bashBootstrapPath = Path.Combine(RepositoryRoot, "scripts", "setup-dev-env.sh");
        var psBootstrapPath = Path.Combine(RepositoryRoot, "scripts", "setup-dev-env.ps1");
        Assert.True(File.Exists(bashBootstrapPath), $"Expected bash bootstrap script at '{bashBootstrapPath}'.");
        Assert.True(File.Exists(psBootstrapPath), $"Expected PowerShell bootstrap script at '{psBootstrapPath}'.");

        var psBytes = File.ReadAllBytes(psBootstrapPath);
        Assert.False(psBytes.Length >= 3 && psBytes[0] == 0xEF && psBytes[1] == 0xBB && psBytes[2] == 0xBF,
            $"Unexpected UTF-8 BOM in '{psBootstrapPath}'.");
        Assert.All(psBytes, b => Assert.True(b <= 0x7F, $"Non-ASCII byte 0x{b:X2} in '{psBootstrapPath}' breaks Windows PowerShell 5.1."));

        var readme = File.ReadAllText(Path.Combine(RepositoryRoot, "README.md"));
        Assert.Contains("actions/workflows/ci.yml/badge.svg", readme);
        var buildDoc = File.ReadAllText(Path.Combine(RepositoryRoot, "docs", "getting-started", "build-from-source.md"));
        Assert.Contains("scripts/setup-dev-env.sh", buildDoc);
        Assert.Contains("scripts/setup-dev-env.ps1", buildDoc);
        Assert.Contains(".github/workflows/ci.yml", buildDoc);

        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        const string fakeSecret = "AIzaSyContractTestBootstrapSecret9876";
        var psi = new ProcessStartInfo("bash", $"\"{bashBootstrapPath}\"")
        {
            WorkingDirectory = RepositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        psi.Environment.Remove("NO_COLOR");
        psi.Environment["TERM"] = "xterm-256color";
        psi.Environment["GEMINI_API_KEY"] = fakeSecret;
        psi.Environment.Remove("ANTHROPIC_API_KEY");

        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();

        Assert.Equal(0, proc.ExitCode);
        Assert.Contains(".NET SDK", stdout);
        Assert.Contains("10.", stdout);
        Assert.Contains("****9876", stdout);
        Assert.Contains("\x1b[", stdout);
        Assert.Contains("✅", stdout);
        Assert.Contains("⚠️", stdout);
        Assert.Contains("❌", stdout);
        Assert.DoesNotContain(fakeSecret, stdout);
        Assert.DoesNotContain(fakeSecret, stderr);
    }
}
