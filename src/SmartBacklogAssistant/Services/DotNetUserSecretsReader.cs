using System.Text.Json;

namespace SmartBacklogAssistant.Services;

/// <summary>
/// Zero-dependency reader for standard <c>.NET User Secrets</c> (<c>secrets.json</c>)
/// managed via <c>dotnet user-secrets</c>. Supports top-level keys, nested JSON objects
/// flattened with <c>:</c> (plus <c>__</c> lookup normalization), symlink rejection,
/// <c>SBA_USER_SECRETS_ID</c> override, and <c>SBA_USER_SECRETS=off</c> opt-out.
/// </summary>
public sealed class DotNetUserSecretsReader
{
    public const string DefaultUserSecretsId = "smart-backlog-assistant-fde-sba-v1";
    public const string DisableEnvVar = "SBA_USER_SECRETS";
    public const string UserSecretsIdEnvVar = "SBA_USER_SECRETS_ID";

    public static DotNetUserSecretsReader Shared { get; } = new();

    private readonly string? _secretsFilePathOverride;
    private readonly Func<string, string?> _environmentReader;

    public DotNetUserSecretsReader(
        string? secretsFilePathOverride = null,
        Func<string, string?>? environmentReader = null)
    {
        _secretsFilePathOverride = string.IsNullOrWhiteSpace(secretsFilePathOverride)
            ? null
            : secretsFilePathOverride.Trim();
        _environmentReader = environmentReader ?? Environment.GetEnvironmentVariable;
    }

    public bool IsEnabled
    {
        get
        {
            var raw = _environmentReader(DisableEnvVar)?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return true;
            }

            return !raw.Equals("off", StringComparison.OrdinalIgnoreCase) &&
                   !raw.Equals("false", StringComparison.OrdinalIgnoreCase) &&
                   !raw.Equals("0", StringComparison.OrdinalIgnoreCase) &&
                   !raw.Equals("disabled", StringComparison.OrdinalIgnoreCase);
        }
    }

    public string? ResolveSecretsFilePath()
    {
        if (!IsEnabled)
        {
            return null;
        }

        if (_secretsFilePathOverride is not null)
        {
            return _secretsFilePathOverride;
        }

        var rawId = _environmentReader(UserSecretsIdEnvVar)?.Trim();
        var secretsId = string.IsNullOrWhiteSpace(rawId) ? DefaultUserSecretsId : rawId;
        if (secretsId.Contains('/') ||
            secretsId.Contains('\\') ||
            secretsId.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(appData))
            {
                appData = _environmentReader("APPDATA");
            }

            return string.IsNullOrWhiteSpace(appData)
                ? null
                : Path.Combine(appData, "Microsoft", "UserSecrets", secretsId, "secrets.json");
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(userProfile))
        {
            userProfile = _environmentReader("HOME");
        }

        return string.IsNullOrWhiteSpace(userProfile)
            ? null
            : Path.Combine(userProfile, ".microsoft", "usersecrets", secretsId, "secrets.json");
    }

    public bool TryRead(string key, out string? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var all = ReadAll();
        if (all.Count == 0)
        {
            return false;
        }

        var trimmedKey = key.Trim();
        if (all.TryGetValue(trimmedKey, out var direct) && !string.IsNullOrWhiteSpace(direct))
        {
            value = direct;
            return true;
        }

        if (trimmedKey.Contains("__", StringComparison.Ordinal))
        {
            var colonKey = trimmedKey.Replace("__", ":", StringComparison.Ordinal);
            if (all.TryGetValue(colonKey, out var normalized) && !string.IsNullOrWhiteSpace(normalized))
            {
                value = normalized;
                return true;
            }
        }
        else if (trimmedKey.Contains(':', StringComparison.Ordinal))
        {
            var underscoreKey = trimmedKey.Replace(":", "__", StringComparison.Ordinal);
            if (all.TryGetValue(underscoreKey, out var normalized) && !string.IsNullOrWhiteSpace(normalized))
            {
                value = normalized;
                return true;
            }
        }

        return false;
    }

    public IReadOnlyDictionary<string, string> ReadAll()
    {
        var path = ResolveSecretsFilePath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return EmptySecrets;
        }

        try
        {
            var fileInfo = new FileInfo(path);
            if (fileInfo.LinkTarget is not null || fileInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return EmptySecrets;
            }

            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
            {
                return EmptySecrets;
            }

            using var doc = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });

            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return EmptySecrets;
            }

            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            FlattenObject(doc.RootElement, prefix: string.Empty, result);
            return result;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return EmptySecrets;
        }
    }

    private static void FlattenObject(
        JsonElement element,
        string prefix,
        IDictionary<string, string> target)
    {
        foreach (var property in element.EnumerateObject())
        {
            var key = string.IsNullOrEmpty(prefix)
                ? property.Name
                : $"{prefix}:{property.Name}";

            switch (property.Value.ValueKind)
            {
                case JsonValueKind.Object:
                    FlattenObject(property.Value, key, target);
                    break;
                case JsonValueKind.String:
                {
                    var text = property.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        target[key] = text.Trim();
                    }

                    break;
                }
                case JsonValueKind.Number:
                case JsonValueKind.True:
                case JsonValueKind.False:
                {
                    var raw = property.Value.ToString();
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        target[key] = raw.Trim();
                    }

                    break;
                }
            }
        }
    }

    private static readonly IReadOnlyDictionary<string, string> EmptySecrets =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}
