using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SmartBacklogAssistant.Services;

/// <summary>
/// Volatile, per-UID AES-256-GCM encrypted RAM (<c>tmpfs</c>) store for Linux
/// <see cref="ApiKeyStorageScope.User"/> secrets so keys persist across CLI invocations
/// without ever touching persistent disk or <c>settings.json</c>.
/// </summary>
public sealed class LinuxUserMemoryKeyStore
{
    public const string StoreModeEnvVar = "SBA_LINUX_KEY_STORE";
    public const string EncryptedStoreFileName = "keys.v1.enc";
    public const string LockFileName = "keys.v1.lock";

    private const string BootIdProcPath = "/proc/sys/kernel/random/boot_id";
    private const string ProcSelfStatusPath = "/proc/self/status";
    private const string RuntimeDirEnvVar = "XDG_RUNTIME_DIR";
    private const string DevShmPath = "/dev/shm";
    private const string PayloadMagic = "SBAKMEM1";
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;

    private static readonly byte[] MagicBytes = Encoding.ASCII.GetBytes(PayloadMagic);

    private static readonly UnixFileMode OwnerOnlyDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private static readonly UnixFileMode OwnerOnlyFileMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly UnixFileMode UnsafeGroupOtherMask =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private readonly string? _baseDirectoryOverride;
    private readonly Func<string, string?> _envReader;
    private readonly Func<string?> _bootIdReader;
    private readonly Func<string?> _userIdentifierReader;
    private readonly bool _isLinux;
    private readonly object _processGate = new();

    public static LinuxUserMemoryKeyStore Shared { get; } = new();

    public LinuxUserMemoryKeyStore(
        string? baseDirectoryOverride = null,
        Func<string, string?>? envReader = null,
        Func<string?>? bootIdReader = null,
        Func<string?>? userIdentifierReader = null,
        bool? isLinuxOverride = null)
    {
        _baseDirectoryOverride = string.IsNullOrWhiteSpace(baseDirectoryOverride)
            ? null
            : baseDirectoryOverride.Trim();
        _envReader = envReader ?? Environment.GetEnvironmentVariable;
        _bootIdReader = bootIdReader ?? DefaultBootIdReader;
        _userIdentifierReader = userIdentifierReader ?? DefaultUserIdentifierReader;
        _isLinux = isLinuxOverride ?? OperatingSystem.IsLinux();
    }

    public bool IsAvailable => ResolveStorageDirectory() is not null;

    public string? StorageDirectory => ResolveStorageDirectory();

    public string CurrentUserIdentifier => SanitizeToken(_userIdentifierReader(), "user");

    public bool TryRead(string variableName, out string? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(variableName))
        {
            return false;
        }

        var dirPath = ResolveStorageDirectory();
        if (dirPath is null)
        {
            return false;
        }

        lock (_processGate)
        {
            try
            {
                if (!Directory.Exists(dirPath) || IsSymlink(dirPath))
                {
                    return false;
                }

                if (!TryVerifyDirectorySecurity(dirPath, createIfMissing: false))
                {
                    return false;
                }

                using var lockStream = AcquireFileLock(dirPath);
                if (lockStream is null)
                {
                    return false;
                }

                var entries = ReadEntriesUnderLock(dirPath, out var readSucceeded);
                if (!readSucceeded || entries is null)
                {
                    return false;
                }

                if (entries.TryGetValue(variableName, out var storedValue) &&
                    !string.IsNullOrWhiteSpace(storedValue))
                {
                    value = storedValue;
                    return true;
                }

                return false;
            }
            catch (Exception ex) when (IsExpectedStoreFailure(ex))
            {
                value = null;
                return false;
            }
        }
    }

    public bool TryWrite(string variableName, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(variableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        var dirPath = ResolveStorageDirectory();
        if (dirPath is null)
        {
            return false;
        }

        lock (_processGate)
        {
            try
            {
                if (!TryVerifyDirectorySecurity(dirPath, createIfMissing: true))
                {
                    return false;
                }

                using var lockStream = AcquireFileLock(dirPath);
                if (lockStream is null)
                {
                    return false;
                }

                var entries = ReadEntriesUnderLock(dirPath, out var readSucceeded)
                              ?? new Dictionary<string, string>(StringComparer.Ordinal);
                if (!readSucceeded)
                {
                    return false;
                }

                entries[variableName] = value;
                return WriteEntriesUnderLock(dirPath, entries);
            }
            catch (Exception ex) when (IsExpectedStoreFailure(ex))
            {
                return false;
            }
        }
    }

    public bool TryDelete(string variableName) => TryDelete(variableName, out _);

    public bool TryDelete(string variableName, out bool removed)
    {
        removed = false;
        if (string.IsNullOrWhiteSpace(variableName))
        {
            return false;
        }

        var dirPath = ResolveStorageDirectory();
        if (dirPath is null)
        {
            return false;
        }

        lock (_processGate)
        {
            try
            {
                if (!Directory.Exists(dirPath))
                {
                    return true;
                }

                if (!TryVerifyDirectorySecurity(dirPath, createIfMissing: false))
                {
                    return false;
                }

                using var lockStream = AcquireFileLock(dirPath);
                if (lockStream is null)
                {
                    return false;
                }

                var filePath = Path.Combine(dirPath, EncryptedStoreFileName);
                if (!File.Exists(filePath))
                {
                    return !IsSymlink(filePath);
                }

                var entries = ReadEntriesUnderLock(dirPath, out var readSucceeded);
                if (!readSucceeded || entries is null)
                {
                    return false;
                }

                removed = entries.Remove(variableName);
                if (!removed)
                {
                    return true;
                }

                if (entries.Count == 0)
                {
                    if (!IsSymlink(filePath) && File.Exists(filePath))
                    {
                        File.Delete(filePath);
                    }

                    return true;
                }

                return WriteEntriesUnderLock(dirPath, entries);
            }
            catch (Exception ex) when (IsExpectedStoreFailure(ex))
            {
                removed = false;
                return false;
            }
        }
    }

    private string? ResolveStorageDirectory()
    {
        if (!_isLinux || IsDisabledByEnv())
        {
            return null;
        }

        if (_baseDirectoryOverride is not null)
        {
            var fullOverride = Path.GetFullPath(_baseDirectoryOverride);
            return IsSymlink(fullOverride) || File.Exists(fullOverride)
                ? null
                : fullOverride;
        }

        var xdgRuntimeDir = _envReader(RuntimeDirEnvVar);
        if (!string.IsNullOrWhiteSpace(xdgRuntimeDir) &&
            Path.IsPathFullyQualified(xdgRuntimeDir))
        {
            var fullXdg = Path.GetFullPath(xdgRuntimeDir.Trim());
            if (Directory.Exists(fullXdg) &&
                !IsSymlink(fullXdg) &&
                HasOwnerOnlyPermissions(fullXdg))
            {
                var candidate = Path.Combine(fullXdg, "smart-backlog-assistant");
                if (!IsSymlink(candidate) && !File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        if (Directory.Exists(DevShmPath) && !IsSymlink(DevShmPath))
        {
            var uidToken = CurrentUserIdentifier;
            var candidate = Path.Combine(DevShmPath, $"sba-user-keyring-{uidToken}");
            if (!IsSymlink(candidate) && !File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private bool IsDisabledByEnv()
    {
        var rawMode = _envReader(StoreModeEnvVar);
        if (string.IsNullOrWhiteSpace(rawMode))
        {
            return false;
        }

        var normalized = rawMode.Trim().ToLowerInvariant();
        return normalized is "off" or "false" or "0" or "disabled" or "none";
    }

    private static bool TryVerifyDirectorySecurity(string dirPath, bool createIfMissing)
    {
        if (File.Exists(dirPath) || IsSymlink(dirPath))
        {
            return false;
        }

        if (!Directory.Exists(dirPath))
        {
            if (!createIfMissing)
            {
                return false;
            }

            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(dirPath, OwnerOnlyDirectoryMode);
            }
            else
            {
                Directory.CreateDirectory(dirPath);
            }
        }

        if (IsSymlink(dirPath) || !Directory.Exists(dirPath))
        {
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            // chmod(2) requires current effective UID to own the directory (or root) and tightens mode to 0700.
            File.SetUnixFileMode(dirPath, OwnerOnlyDirectoryMode);
            var actualMode = File.GetUnixFileMode(dirPath);
            if ((actualMode & UnsafeGroupOtherMask) != UnixFileMode.None)
            {
                return false;
            }
        }

        return true;
    }

    private static FileStream? AcquireFileLock(string dirPath)
    {
        var lockPath = Path.Combine(dirPath, LockFileName);
        if (Directory.Exists(lockPath) || IsSymlink(lockPath))
        {
            return null;
        }

        var options = new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None
        };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerOnlyFileMode;
        }

        const int maxAttempts = 50;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            if (IsSymlink(lockPath))
            {
                return null;
            }

            try
            {
                var stream = new FileStream(lockPath, options);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(lockPath, OwnerOnlyFileMode);
                }

                return stream;
            }
            catch (IOException) when (attempt + 1 < maxAttempts)
            {
                Thread.Sleep(20);
            }
        }

        return null;
    }

    private Dictionary<string, string>? ReadEntriesUnderLock(string dirPath, out bool readSucceeded)
    {
        readSucceeded = false;
        var filePath = Path.Combine(dirPath, EncryptedStoreFileName);
        if (Directory.Exists(filePath) || IsSymlink(filePath))
        {
            return null;
        }

        if (!File.Exists(filePath))
        {
            readSucceeded = true;
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(filePath);
            if ((mode & UnsafeGroupOtherMask) != UnixFileMode.None)
            {
                return null;
            }
        }

        var envelope = File.ReadAllBytes(filePath);
        var minLength = MagicBytes.Length + NonceSizeBytes + TagSizeBytes;
        if (envelope.Length < minLength ||
            !envelope.AsSpan(0, MagicBytes.Length).SequenceEqual(MagicBytes))
        {
            return null;
        }

        var nonceOffset = MagicBytes.Length;
        var tagOffset = nonceOffset + NonceSizeBytes;
        var cipherOffset = tagOffset + TagSizeBytes;
        var cipherLength = envelope.Length - cipherOffset;

        var key = DeriveEncryptionKey(dirPath);
        var aad = BuildAssociatedData();
        var plaintext = new byte[cipherLength];

        try
        {
            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Decrypt(
                envelope.AsSpan(nonceOffset, NonceSizeBytes),
                envelope.AsSpan(cipherOffset, cipherLength),
                envelope.AsSpan(tagOffset, TagSizeBytes),
                plaintext,
                aad);

            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(plaintext);
            if (parsed is null)
            {
                return null;
            }

            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (entryKey, entryValue) in parsed)
            {
                if (!string.IsNullOrWhiteSpace(entryKey) && !string.IsNullOrWhiteSpace(entryValue))
                {
                    result[entryKey] = entryValue;
                }
            }

            readSucceeded = true;
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private bool WriteEntriesUnderLock(string dirPath, Dictionary<string, string> entries)
    {
        var filePath = Path.Combine(dirPath, EncryptedStoreFileName);
        if (Directory.Exists(filePath) || IsSymlink(filePath))
        {
            return false;
        }

        var sanitized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (entryKey, entryValue) in entries)
        {
            if (!string.IsNullOrWhiteSpace(entryKey) && !string.IsNullOrWhiteSpace(entryValue))
            {
                sanitized[entryKey] = entryValue;
            }
        }

        var plaintext = JsonSerializer.SerializeToUtf8Bytes(sanitized);
        var key = DeriveEncryptionKey(dirPath);
        var aad = BuildAssociatedData();
        var nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
        var tag = new byte[TagSizeBytes];
        var ciphertext = new byte[plaintext.Length];
        var tempPath = Path.Combine(dirPath, $".{EncryptedStoreFileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);

            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };

            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = OwnerOnlyFileMode;
            }

            using (var tempStream = new FileStream(tempPath, options))
            {
                tempStream.Write(MagicBytes);
                tempStream.Write(nonce);
                tempStream.Write(tag);
                tempStream.Write(ciphertext);
                tempStream.Flush();
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(tempPath, OwnerOnlyFileMode);
            }

            File.Move(tempPath, filePath, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(filePath, OwnerOnlyFileMode);
            }

            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup of temp file in memory store directory.
            }
        }
    }

    private byte[] DeriveEncryptionKey(string dirPath)
    {
        var uid = CurrentUserIdentifier;
        var bootId = ResolveBootId();
        var material = $"SmartBacklogAssistant.LinuxUserMemoryKeyStore.v1.Key|{uid}|{bootId}|{Path.GetFullPath(dirPath)}";
        var materialBytes = Encoding.UTF8.GetBytes(material);
        try
        {
            return SHA256.HashData(materialBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(materialBytes);
        }
    }

    private byte[] BuildAssociatedData()
    {
        var uid = CurrentUserIdentifier;
        var bootId = ResolveBootId();
        return Encoding.UTF8.GetBytes($"SmartBacklogAssistant.LinuxUserMemoryKeyStore.v1.AAD|{uid}|{bootId}");
    }

    private string ResolveBootId()
    {
        var bootId = _bootIdReader();
        return string.IsNullOrWhiteSpace(bootId) ? "no-boot-id" : bootId.Trim();
    }

    private static bool HasOwnerOnlyPermissions(string dirPath)
    {
        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            var mode = File.GetUnixFileMode(dirPath);
            return (mode & UnsafeGroupOtherMask) == UnixFileMode.None;
        }
        catch (Exception ex) when (IsExpectedStoreFailure(ex))
        {
            return false;
        }
    }

    private static bool IsSymlink(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                return new DirectoryInfo(path).LinkTarget is not null;
            }

            if (File.Exists(path))
            {
                return new FileInfo(path).LinkTarget is not null;
            }

            // Catch broken symlinks where File.Exists/Directory.Exists both return false.
            var info = new FileInfo(path);
            return info.LinkTarget is not null;
        }
        catch (Exception ex) when (IsExpectedStoreFailure(ex))
        {
            return true;
        }
    }

    private static string? DefaultBootIdReader()
    {
        try
        {
            return File.Exists(BootIdProcPath)
                ? File.ReadAllText(BootIdProcPath).Trim()
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? DefaultUserIdentifierReader()
    {
        try
        {
            if (File.Exists(ProcSelfStatusPath))
            {
                foreach (var line in File.ReadLines(ProcSelfStatusPath))
                {
                    if (!line.StartsWith("Uid:", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var tokens = line[4..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length > 0 && tokens[0].All(char.IsAsciiDigit))
                    {
                        return tokens[0];
                    }
                }
            }
        }
        catch
        {
            // Fall through to username fallback when /proc is unavailable.
        }

        return Environment.UserName;
    }

    private static string SanitizeToken(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        Span<char> buffer = stackalloc char[Math.Min(raw.Trim().Length, 64)];
        var count = 0;
        foreach (var ch in raw.Trim())
        {
            if (count >= buffer.Length)
            {
                break;
            }

            buffer[count++] = char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'
                ? ch
                : '_';
        }

        return count > 0 ? new string(buffer[..count]) : fallback;
    }

    private static bool IsExpectedStoreFailure(Exception ex)
        => ex is IOException
            or UnauthorizedAccessException
            or CryptographicException
            or JsonException
            or NotSupportedException;
}
