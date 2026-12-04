using System.Text;
using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;

namespace SmartBacklogAssistant.Tests.Unit;

public sealed class LinuxUserMemoryKeyStoreTests : IDisposable
{
    private readonly string _tempRoot;

    public LinuxUserMemoryKeyStoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"sba-linux-mem-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void TryWrite_AndTryRead_PersistEncryptedKeyAcrossSeparateStoreInstances()
    {
        var storeDir = Path.Combine(_tempRoot, "mem-store");
        var storeA = CreateTestStore(storeDir, bootId: "boot-1111", uid: "1001");
        var storeB = CreateTestStore(storeDir, bootId: "boot-1111", uid: "1001");
        const string secret = "sk-proj-linux-memory-parity-secret-9988";

        Assert.True(storeA.IsAvailable);
        Assert.Equal(Path.GetFullPath(storeDir), storeA.StorageDirectory);
        Assert.True(storeA.TryWrite(OpenAiGatewayClient.ApiKeyEnvVar, secret));

        var encPath = Path.Combine(storeDir, LinuxUserMemoryKeyStore.EncryptedStoreFileName);
        Assert.True(File.Exists(encPath));

        // Raw file must carry the magic prefix and must never contain plaintext secrets or key names.
        var rawBytes = File.ReadAllBytes(encPath);
        Assert.StartsWith("SBAKMEM1", Encoding.ASCII.GetString(rawBytes.Take(8).ToArray()));
        var rawText = Encoding.Latin1.GetString(rawBytes);
        Assert.DoesNotContain(secret, rawText, StringComparison.Ordinal);
        Assert.DoesNotContain(OpenAiGatewayClient.ApiKeyEnvVar, rawText, StringComparison.Ordinal);

        Assert.True(storeB.TryRead(OpenAiGatewayClient.ApiKeyEnvVar, out var resolved));
        Assert.Equal(secret, resolved);
    }

    [Fact]
    public void TryWrite_EnforcesOwnerOnlyPermissions_AndTryReadRejectsLaxPermissions_OnPosix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var storeDir = Path.Combine(_tempRoot, "posix-perms");
        var store = CreateTestStore(storeDir);
        const string secret = "AIzaSyLinuxPermTestSecret1234567890";

        Assert.True(store.TryWrite(GeminiSecretProvider.PrimaryEnvVar, secret));

        var encPath = Path.Combine(storeDir, LinuxUserMemoryKeyStore.EncryptedStoreFileName);
        var lockPath = Path.Combine(storeDir, LinuxUserMemoryKeyStore.LockFileName);

        var dirMode = File.GetUnixFileMode(storeDir);
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            dirMode);

        var expectedFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.Equal(expectedFileMode, File.GetUnixFileMode(encPath));
        Assert.Equal(expectedFileMode, File.GetUnixFileMode(lockPath));

        // Simulate unsafe group/other readable permissions (0644) -> fail closed on read.
        File.SetUnixFileMode(encPath, expectedFileMode | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        Assert.False(store.TryRead(GeminiSecretProvider.PrimaryEnvVar, out var denied));
        Assert.Null(denied);
    }

    [Fact]
    public void TryWrite_AndTryRead_RejectPrePlantedSymlinks_OnPosix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // Case 1: Storage directory itself is a symlink
        var realTargetDir = Path.Combine(_tempRoot, "real-dir");
        Directory.CreateDirectory(realTargetDir);
        var linkedStoreDir = Path.Combine(_tempRoot, "symlink-dir");
        Directory.CreateSymbolicLink(linkedStoreDir, realTargetDir);

        var symlinkDirStore = CreateTestStore(linkedStoreDir);
        Assert.False(symlinkDirStore.IsAvailable);
        Assert.Null(symlinkDirStore.StorageDirectory);
        Assert.False(Directory.Exists(Path.Combine(realTargetDir, "keys.v1.enc")) ||
                     File.Exists(Path.Combine(realTargetDir, "keys.v1.enc")));

        // Case 2: Encrypted store file inside directory is a symlink
        var safeDir = Path.Combine(_tempRoot, "safe-dir");
        Directory.CreateDirectory(safeDir);
        File.SetUnixFileMode(safeDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var decoyTarget = Path.Combine(_tempRoot, "decoy-target.txt");
        File.WriteAllText(decoyTarget, "DO_NOT_OVERWRITE");
        File.CreateSymbolicLink(
            Path.Combine(safeDir, LinuxUserMemoryKeyStore.EncryptedStoreFileName),
            decoyTarget);

        var fileSymlinkStore = CreateTestStore(safeDir);
        Assert.False(fileSymlinkStore.TryWrite(OpenAiGatewayClient.ApiKeyEnvVar, "sk-symlink-attempt-1234"));
        Assert.False(fileSymlinkStore.TryRead(OpenAiGatewayClient.ApiKeyEnvVar, out _));
        Assert.Equal("DO_NOT_OVERWRITE", File.ReadAllText(decoyTarget));
    }

    [Fact]
    public void TryRead_FailsClosed_OnBootIdMismatchUidMismatchOrCiphertextTampering()
    {
        var storeDir = Path.Combine(_tempRoot, "aad-tamper");
        var original = CreateTestStore(storeDir, bootId: "boot-aaa", uid: "1001");
        Assert.True(original.TryWrite(OpenAiGatewayClient.ApiKeyEnvVar, "sk-tamper-check-12345"));

        // Different boot ID (simulates stale blob across Linux reboots)
        var wrongBoot = CreateTestStore(storeDir, bootId: "boot-bbb", uid: "1001");
        Assert.False(wrongBoot.TryRead(OpenAiGatewayClient.ApiKeyEnvVar, out _));

        // Different UID
        var wrongUid = CreateTestStore(storeDir, bootId: "boot-aaa", uid: "2002");
        Assert.False(wrongUid.TryRead(OpenAiGatewayClient.ApiKeyEnvVar, out _));

        // Flip ciphertext/tag bit -> GCM authentication fails closed for both Read and Write
        var encPath = Path.Combine(storeDir, LinuxUserMemoryKeyStore.EncryptedStoreFileName);
        var bytes = File.ReadAllBytes(encPath);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(encPath, bytes);

        Assert.False(original.TryRead(OpenAiGatewayClient.ApiKeyEnvVar, out _));
        Assert.False(original.TryWrite(GeminiSecretProvider.PrimaryEnvVar, "AIzaShouldNotOverwriteCorruptStore"));
    }

    [Fact]
    public void TryDelete_RemovesSingleKeyAndDeletesEncryptedFileWhenLastKeyCleared()
    {
        var storeDir = Path.Combine(_tempRoot, "delete-lifecycle");
        var store = CreateTestStore(storeDir);

        Assert.True(store.TryWrite(GeminiSecretProvider.PrimaryEnvVar, "AIzaKeyOne1234567890"));
        Assert.True(store.TryWrite(OpenAiGatewayClient.ApiKeyEnvVar, "sk-key-two-9876543210"));

        Assert.True(store.TryDelete(GeminiSecretProvider.PrimaryEnvVar, out var removedGemini));
        Assert.True(removedGemini);
        Assert.False(store.TryRead(GeminiSecretProvider.PrimaryEnvVar, out _));
        Assert.True(store.TryRead(OpenAiGatewayClient.ApiKeyEnvVar, out var openAiStillPresent));
        Assert.Equal("sk-key-two-9876543210", openAiStillPresent);

        // Idempotent delete for missing key
        Assert.True(store.TryDelete(GeminiSecretProvider.PrimaryEnvVar, out var removedAgain));
        Assert.False(removedAgain);

        var encPath = Path.Combine(storeDir, LinuxUserMemoryKeyStore.EncryptedStoreFileName);
        Assert.True(File.Exists(encPath));

        // Removing final key deletes keys.v1.enc completely
        Assert.True(store.TryDelete(OpenAiGatewayClient.ApiKeyEnvVar, out var removedOpenAi));
        Assert.True(removedOpenAi);
        Assert.False(File.Exists(encPath));
    }

    [Fact]
    public void StorageDirectoryResolution_UsesOwnerOnlyXdgRuntimeDir_AndHonorsDisableEnvVar()
    {
        var goodXdg = Path.Combine(_tempRoot, "xdg-good");
        Directory.CreateDirectory(goodXdg);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(goodXdg, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var xdgStore = new LinuxUserMemoryKeyStore(
            envReader: name => name == "XDG_RUNTIME_DIR" ? goodXdg : null,
            bootIdReader: () => "boot-xdg",
            userIdentifierReader: () => "1001",
            isLinuxOverride: true);

        Assert.True(xdgStore.IsAvailable);
        Assert.Equal(Path.Combine(Path.GetFullPath(goodXdg), "smart-backlog-assistant"), xdgStore.StorageDirectory);
        Assert.True(xdgStore.TryWrite(OpenAiGatewayClient.ApiKeyEnvVar, "sk-xdg-runtime-1234"));
        Assert.True(xdgStore.TryRead(OpenAiGatewayClient.ApiKeyEnvVar, out var resolved));
        Assert.Equal("sk-xdg-runtime-1234", resolved);

        if (!OperatingSystem.IsWindows())
        {
            // Unsafe group/other permissions on XDG_RUNTIME_DIR must NOT be trusted -> skips to /dev/shm fallback.
            var laxXdg = Path.Combine(_tempRoot, "xdg-lax");
            Directory.CreateDirectory(laxXdg);
            File.SetUnixFileMode(
                laxXdg,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.OtherRead);

            var fallbackStore = new LinuxUserMemoryKeyStore(
                envReader: name => name == "XDG_RUNTIME_DIR" ? laxXdg : null,
                bootIdReader: () => "boot-xdg",
                userIdentifierReader: () => "1001",
                isLinuxOverride: true);

            if (Directory.Exists("/dev/shm"))
            {
                Assert.True(fallbackStore.IsAvailable);
                Assert.DoesNotContain(laxXdg, fallbackStore.StorageDirectory, StringComparison.Ordinal);
                Assert.StartsWith("/dev/shm/sba-user-keyring-", fallbackStore.StorageDirectory);
            }
        }

        // Disabled via SBA_LINUX_KEY_STORE=off
        var disabledStore = new LinuxUserMemoryKeyStore(
            baseDirectoryOverride: goodXdg,
            envReader: name => name == LinuxUserMemoryKeyStore.StoreModeEnvVar ? "off" : null,
            bootIdReader: () => "boot-xdg",
            userIdentifierReader: () => "1001",
            isLinuxOverride: true);

        Assert.False(disabledStore.IsAvailable);
        Assert.Null(disabledStore.StorageDirectory);
        Assert.False(disabledStore.TryWrite(OpenAiGatewayClient.ApiKeyEnvVar, "sk-disabled"));
        Assert.False(disabledStore.TryRead(OpenAiGatewayClient.ApiKeyEnvVar, out _));
    }

    [Fact]
    public void ApiKeyManagementService_LinuxUserMemoryParity_MatchesWindowsUserScopeLifecycle()
    {
        var storeDir = Path.Combine(_tempRoot, "service-parity");
        var linuxStore = CreateTestStore(storeDir, bootId: "boot-parity", uid: "1001");
        var processEnv1 = new Dictionary<string, string>(StringComparer.Ordinal);
        var store1 = new SessionEnvironmentStore(
            externalReader: name => processEnv1.GetValueOrDefault(name),
            externalScopedReader: (name, target) => target == EnvironmentVariableTarget.Process ? processEnv1.GetValueOrDefault(name) : null,
            isWindowsOverride: false,
            linuxUserStore: linuxStore);

        var redactor1 = new SecretRedactor();
        var service1 = new ApiKeyManagementService(store1, secretRedactor: redactor1);

        Assert.False(store1.IsWindowsHost);
        Assert.True(store1.IsLinuxUserMemorySupported);
        Assert.True(store1.SupportsUserPersistence);
        Assert.Equal("Linux User Memory", store1.UserScopeLabel);

        const string geminiKey = "AIzaSyLinuxParityKey1234567890abcdef";
        var saveResult = service1.SetKey(AiProviderType.GoogleGemini, geminiKey, ApiKeyStorageScope.User);
        Assert.True(saveResult.Succeeded);
        Assert.True(saveResult.PersistedToOsUserEnvironment);
        Assert.Contains("Active Session + Linux User Memory", saveResult.Message);
        Assert.NotNull(saveResult.ScopeGuidanceNote);
        Assert.Contains("Linux User Memory", saveResult.ScopeGuidanceNote);
        Assert.DoesNotContain(geminiKey, saveResult.ScopeGuidanceNote);
        Assert.Equal("****cdef", redactor1.Redact(geminiKey));

        // Second clean CLI process instance (empty session overrides & empty process env) sees the key.
        var processEnv2 = new Dictionary<string, string>(StringComparer.Ordinal);
        var store2 = new SessionEnvironmentStore(
            externalReader: name => processEnv2.GetValueOrDefault(name),
            externalScopedReader: (name, target) => target == EnvironmentVariableTarget.Process ? processEnv2.GetValueOrDefault(name) : null,
            isWindowsOverride: false,
            linuxUserStore: CreateTestStore(storeDir, bootId: "boot-parity", uid: "1001"));
        var service2 = new ApiKeyManagementService(store2);

        var status2 = service2.GetAllProviderStatuses().Single(s => s.Metadata.Provider == AiProviderType.GoogleGemini);
        Assert.True(status2.IsConfigured);
        Assert.Equal("****cdef", status2.MaskedKey);
        Assert.Equal("Linux User Memory", status2.ScopeSummary);
        Assert.Equal(geminiKey, store2.Read(GeminiSecretProvider.PrimaryEnvVar));

        // Session-only clear on instance 1 keeps Linux User Memory intact with accurate guidance.
        var clearSession = service1.ClearKey(AiProviderType.GoogleGemini, ApiKeyStorageScope.Session);
        Assert.True(clearSession.Succeeded);
        Assert.False(clearSession.PersistedToOsUserEnvironment);
        Assert.NotNull(clearSession.ScopeGuidanceNote);
        Assert.Contains("Linux User Memory persistence remains", clearSession.ScopeGuidanceNote);
        Assert.Equal(geminiKey, store2.ReadFromScope(GeminiSecretProvider.PrimaryEnvVar, EnvironmentVariableTarget.User));

        // Full clear removes from Linux User Memory and deletes encrypted store file.
        var clearAll = service2.ClearKey(AiProviderType.GoogleGemini, ApiKeyStorageScope.All);
        Assert.True(clearAll.Succeeded);
        Assert.True(clearAll.PersistedToOsUserEnvironment);
        Assert.Null(store2.Read(GeminiSecretProvider.PrimaryEnvVar));
        Assert.False(File.Exists(Path.Combine(storeDir, LinuxUserMemoryKeyStore.EncryptedStoreFileName)));
    }

    [Fact]
    public void ApiKeyManagementService_GitHubCopilotClearAll_PreservesLinuxUserMemoryGitHubCliToken()
    {
        var storeDir = Path.Combine(_tempRoot, "copilot-token-parity");
        var linuxStore = CreateTestStore(storeDir);
        const string copilotToken = "ghu_CopilotDedicatedSecret123456";
        const string ghCliToken = "ghp_GhCliUserTokenPreserved654321";

        Assert.True(linuxStore.TryWrite(GitHubCopilotSdkGateway.CopilotTokenEnvVar, copilotToken));
        Assert.True(linuxStore.TryWrite(GitHubCopilotSdkGateway.GitHubTokenEnvVar, ghCliToken));

        var store = new SessionEnvironmentStore(
            externalReader: _ => null,
            isWindowsOverride: false,
            linuxUserStore: linuxStore);
        var service = new ApiKeyManagementService(store);

        var clearResult = service.ClearKey(AiProviderType.GitHubCopilot, ApiKeyStorageScope.All);
        Assert.True(clearResult.Succeeded);
        Assert.True(clearResult.PersistedToOsUserEnvironment);
        Assert.NotNull(clearResult.ScopeGuidanceNote);
        Assert.Contains("Linux User Memory GITHUB_TOKEN/GH_TOKEN was left untouched", clearResult.ScopeGuidanceNote);

        Assert.False(linuxStore.TryRead(GitHubCopilotSdkGateway.CopilotTokenEnvVar, out _));
        Assert.True(linuxStore.TryRead(GitHubCopilotSdkGateway.GitHubTokenEnvVar, out var preserved));
        Assert.Equal(ghCliToken, preserved);
    }

    [Fact]
    public void ApiKeyManagementService_WhenLinuxStoreDisabledViaEnv_FallsBackToSessionAndExportHint()
    {
        var storeDir = Path.Combine(_tempRoot, "disabled-fallback");
        var disabledStore = new LinuxUserMemoryKeyStore(
            baseDirectoryOverride: storeDir,
            envReader: name => name == LinuxUserMemoryKeyStore.StoreModeEnvVar ? "off" : null,
            bootIdReader: () => "boot-disabled",
            userIdentifierReader: () => "1001",
            isLinuxOverride: true);

        var store = new SessionEnvironmentStore(
            externalReader: _ => null,
            isWindowsOverride: false,
            linuxUserStore: disabledStore);
        var service = new ApiKeyManagementService(store);

        Assert.False(store.IsLinuxUserMemorySupported);
        Assert.False(store.SupportsUserPersistence);

        const string secret = "sk-proj-disabled-store-fallback-7788";
        var result = service.SetKey(AiProviderType.OpenAiGateway, secret, ApiKeyStorageScope.User);
        Assert.True(result.Succeeded);
        Assert.False(result.PersistedToOsUserEnvironment);
        Assert.Contains("Active Runtime Session", result.Message);
        Assert.NotNull(result.ScopeGuidanceNote);
        Assert.Contains("export OPENAI_API_KEY=", result.ScopeGuidanceNote);
        Assert.False(Directory.Exists(storeDir));
    }

    private static LinuxUserMemoryKeyStore CreateTestStore(
        string directory,
        string bootId = "boot-test-0001",
        string uid = "1001")
    {
        return new LinuxUserMemoryKeyStore(
            baseDirectoryOverride: directory,
            envReader: _ => null,
            bootIdReader: () => bootId,
            userIdentifierReader: () => uid,
            isLinuxOverride: true);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }
}
