namespace SmartBacklogAssistant.Tests.Unit;

/// <summary>
/// Verifies container, Kubernetes/Podman, CI container-smoke, and documentation hardening invariants
/// for Milestone #4 / Issue #48.
/// </summary>
public sealed class ContainerHardeningContractTests
{
    private static readonly string RepositoryRoot = TestPaths.RepositoryRoot;

    [Fact]
    public void Dockerignore_ExcludesBuildArtifactsTestsDocsAndSecrets_WithoutExcludingBuildInputs()
    {
        var dockerignorePath = Path.Combine(RepositoryRoot, ".dockerignore");
        Assert.True(File.Exists(dockerignorePath), $"Expected .dockerignore at '{dockerignorePath}'.");

        var entries = File.ReadAllLines(dockerignorePath)
            .Select(line => line.Trim())
            .Where(line => !string.IsNullOrWhiteSpace(line) && !line.StartsWith('#'))
            .ToArray();

        foreach (var expectedExclusion in new[]
        {
            ".git",
            ".github",
            "docs",
            "k8s",
            "tests",
            "**/bin",
            "**/obj",
            "TestResults",
            ".env",
            "settings.json"
        })
        {
            Assert.Contains(expectedExclusion, entries);
        }

        foreach (var requiredBuildInput in new[]
        {
            "src",
            "src/SmartBacklogAssistant",
            "prompts",
            "samples",
            "assets",
            "Directory.Build.props",
            "nuget.config",
            "packages.lock.json"
        })
        {
            Assert.DoesNotContain(entries, entry => string.Equals(entry, requiredBuildInput, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void Containerfile_EnforcesHardenedPublishCopilotArgNonRootWorkspaceAndOciLabels()
    {
        var containerfile = File.ReadAllText(Path.Combine(RepositoryRoot, "Containerfile"));

        foreach (var requiredToken in new[]
        {
            "ARG COPILOT_SKIP_CLI_DOWNLOAD=\"true\"",
            "-p:CopilotSkipCliDownload=\"${COPILOT_SKIP_CLI_DOWNLOAD}\"",
            "-p:TreatWarningsAsErrors=true",
            "SBA_WORKSPACE_ROOT=/workspace",
            "mkdir -p /workspace/smart-backlog-assistant/in /workspace/smart-backlog-assistant/out",
            "chown -R app:app /workspace",
            "USER $APP_UID",
            "org.opencontainers.image.title",
            "org.opencontainers.image.source",
            "org.opencontainers.image.licenses",
            "CMD [\"process\", \"all\", \"--offline\", \"--non-interactive\"]"
        })
        {
            Assert.Contains(requiredToken, containerfile);
        }

        Assert.DoesNotContain("# syntax=", containerfile, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\nVOLUME ", containerfile, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void KubernetesPodManifest_EnforcesConfigMapSecretKeyRefSecurityContextResourcesAndVolumes()
    {
        var podPath = Path.Combine(RepositoryRoot, "k8s", "smart-backlog-pod.yaml");
        var yaml = File.ReadAllText(podPath);

        foreach (var requiredToken in new[]
        {
            "kind: ConfigMap",
            "name: smart-backlog-config",
            "kind: Pod",
            "automountServiceAccountToken: false",
            "runAsNonRoot: true",
            "runAsUser: 1654",
            "runAsGroup: 1654",
            "fsGroup: 1654",
            "allowPrivilegeEscalation: false",
            "readOnlyRootFilesystem: true",
            "capabilities:",
            "drop:",
            "- ALL",
            "seccompProfile:",
            "type: RuntimeDefault",
            "requests:",
            "limits:",
            "configMapKeyRef:",
            "secretKeyRef:",
            "mountPath: /workspace/smart-backlog-assistant/in",
            "mountPath: /workspace/smart-backlog-assistant/out",
            "mountPath: /tmp"
        })
        {
            Assert.Contains(requiredToken, yaml);
        }

        Assert.DoesNotContain("value: \"\"", yaml);
    }

    [Fact]
    public void CiWorkflow_AndContainerDocs_EnforceHardenedContainerSmokeVerification()
    {
        var ciWorkflow = File.ReadAllText(Path.Combine(RepositoryRoot, ".github", "workflows", "ci.yml"));
        foreach (var requiredCiToken in new[]
        {
            "container-smoke:",
            "Container Build & Smoke (ubuntu-latest)",
            "docker build",
            "-f Containerfile",
            "COPILOT_SKIP_CLI_DOWNLOAD=true",
            "SBA_WORKSPACE_ROOT=/workspace",
            "\"1654\"",
            "--read-only",
            "--cap-drop ALL",
            "no-new-privileges:true",
            "--offline --non-interactive"
        })
        {
            Assert.Contains(requiredCiToken, ciWorkflow);
        }

        var readme = File.ReadAllText(Path.Combine(RepositoryRoot, "README.md"));
        Assert.Contains("docs/operations/containers.md", readme);
        Assert.Contains("k8s/smart-backlog-pod.yaml", readme);
        Assert.Contains("podman build", readme);

        var containersDoc = File.ReadAllText(Path.Combine(RepositoryRoot, "docs", "operations", "containers.md"));
        foreach (var requiredDocToken in new[]
        {
            ".dockerignore",
            "COPILOT_SKIP_CLI_DOWNLOAD",
            "SBA_WORKSPACE_ROOT=/workspace",
            "smart-backlog-config",
            "readOnlyRootFilesystem",
            "container-smoke"
        })
        {
            Assert.Contains(requiredDocToken, containersDoc);
        }
    }
}
