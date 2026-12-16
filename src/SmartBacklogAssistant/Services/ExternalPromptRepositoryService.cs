using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SmartBacklogAssistant.Domain;

namespace SmartBacklogAssistant.Services;

/// <summary>
/// Fetches and caches curated prompt templates from a GitHub repository
/// (default: aleon1220/fde-AI-prompts @ main) using pooled HTTP + AiHttpResiliencePolicy,
/// HTTP ETag conditional requests (304 Not Modified), workspace TTL caching, and --offline fallback.
/// </summary>
public sealed class ExternalPromptRepositoryService
{
    public const string DefaultPromptRepository = "aleon1220/fde-AI-prompts";
    public const string DefaultPromptBranch = "main";
    public const int DefaultCacheTtlMinutes = 60;
    public const int MaxBlobCount = 80;

    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly HttpClient _httpClient;
    private readonly AiHttpResiliencePolicy _resiliencePolicy;
    private readonly TimeProvider _timeProvider;
    private readonly SecretRedactor _secretRedactor;
    private readonly ExternalPromptMarkdownParser _parser;
    private readonly ILogger<ExternalPromptRepositoryService> _logger;
    private readonly int _cacheTtlMinutes;

    public ExternalPromptRepositoryService(
        HttpClient? httpClient = null,
        AiHttpResiliencePolicy? resiliencePolicy = null,
        TimeProvider? timeProvider = null,
        SecretRedactor? secretRedactor = null,
        ExternalPromptMarkdownParser? parser = null,
        ILogger<ExternalPromptRepositoryService>? logger = null,
        int cacheTtlMinutes = DefaultCacheTtlMinutes)
    {
        _httpClient = httpClient ?? AiHttpClientFactory.SharedClient;
        _resiliencePolicy = resiliencePolicy ?? AiHttpResiliencePolicy.Default;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _secretRedactor = secretRedactor ?? new SecretRedactor();
        _parser = parser ?? new ExternalPromptMarkdownParser();
        _logger = logger ?? NullLogger<ExternalPromptRepositoryService>.Instance;
        _cacheTtlMinutes = cacheTtlMinutes > 0 ? cacheTtlMinutes : DefaultCacheTtlMinutes;
    }

    public static string ValidateRepositorySlug(string? repository)
    {
        if (string.IsNullOrWhiteSpace(repository))
        {
            return DefaultPromptRepository;
        }

        var trimmed = repository.Trim();
        if (trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('\\', StringComparison.Ordinal) ||
            trimmed.Contains('?', StringComparison.Ordinal) ||
            trimmed.Contains('#', StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Invalid '--prompt-repo' value '{trimmed}'. Expected '<owner>/<repo>' (e.g. '{DefaultPromptRepository}').");
        }

        var parts = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 ||
            !parts.All(IsValidRepoSegment))
        {
            throw new ArgumentException(
                $"Invalid '--prompt-repo' value '{trimmed}'. Expected '<owner>/<repo>' (e.g. '{DefaultPromptRepository}').");
        }

        return $"{parts[0]}/{parts[1]}";
    }

    public static string ValidateBranchName(string? branch)
    {
        if (string.IsNullOrWhiteSpace(branch))
        {
            return DefaultPromptBranch;
        }

        var trimmed = branch.Trim();
        if (trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('\\', StringComparison.Ordinal) ||
            trimmed.Contains('?', StringComparison.Ordinal) ||
            trimmed.Contains('#', StringComparison.Ordinal) ||
            trimmed.Any(char.IsWhiteSpace) ||
            trimmed.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"Invalid '--prompt-branch' value '{trimmed}'. Branch or tag ref must not contain whitespace or path traversal characters.");
        }

        return trimmed;
    }

    public ExternalPromptLoadResult LoadPrompts(
        WorkspaceDirectories workspace,
        string? repository = null,
        string? branch = null,
        bool refresh = false,
        bool offline = false,
        string? githubToken = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        cancellationToken.ThrowIfCancellationRequested();

        var repo = ValidateRepositorySlug(repository);
        var refName = ValidateBranchName(branch);
        _secretRedactor.RegisterSecret(githubToken);

        var cacheDir = GetCacheDirectory(workspace, repo, refName);
        var cacheIndexPath = Path.Combine(cacheDir, "cache-index.json");
        var cachedIndex = TryReadCacheIndex(cacheIndexPath);
        var nowUtc = _timeProvider.GetUtcNow();

        if (offline)
        {
            if (cachedIndex is not null)
            {
                LogEvents.ExternalPromptCacheHit(_logger, repo, refName, cachedIndex.Prompts.Count, "offline-cache-fallback");
                return BuildResult(repo, refName, ExternalPromptLoadStatus.OfflineCacheFallback, cacheDir, cacheIndexPath, cachedIndex,
                    "Offline mode active; serving cached upstream prompts.");
            }

            return new ExternalPromptLoadResult(
                repo,
                refName,
                ExternalPromptLoadStatus.UnavailableFallback,
                cacheDir,
                cacheIndexPath,
                FetchedAtUtc: null,
                TreeETag: null,
                Prompts: [],
                SkippedStubCount: 0,
                DiagnosticMessage: "Offline mode active and no local prompt cache exists yet.");
        }

        if (!refresh &&
            cachedIndex is not null &&
            (nowUtc - cachedIndex.FetchedAtUtc) < TimeSpan.FromMinutes(_cacheTtlMinutes))
        {
            LogEvents.ExternalPromptCacheHit(_logger, repo, refName, cachedIndex.Prompts.Count, "ttl-fresh");
            return BuildResult(repo, refName, ExternalPromptLoadStatus.CacheHitFresh, cacheDir, cacheIndexPath, cachedIndex,
                $"Fresh workspace cache hit (TTL {_cacheTtlMinutes}m).");
        }

        try
        {
            var treeUrl = $"https://api.github.com/repos/{repo}/git/trees/{Uri.EscapeDataString(refName)}?recursive=1";
            var treeResponse = _resiliencePolicy.SendWithRetry(
                _httpClient,
                () =>
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, treeUrl);
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                    req.Headers.UserAgent.ParseAdd("SmartBacklogAssistant/1.2");
                    req.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
                    if (!string.IsNullOrWhiteSpace(cachedIndex?.TreeETag))
                    {
                        req.Headers.TryAddWithoutValidation("If-None-Match", cachedIndex.TreeETag);
                    }

                    if (!string.IsNullOrWhiteSpace(githubToken))
                    {
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", githubToken.Trim());
                    }

                    return req;
                },
                "github-prompts-tree",
                _logger,
                cancellationToken: cancellationToken);

            if (treeResponse.StatusCode == HttpStatusCode.NotModified && cachedIndex is not null)
            {
                var refreshedIndex = cachedIndex with { FetchedAtUtc = nowUtc };
                TryWriteCacheIndex(cacheDir, cacheIndexPath, refreshedIndex);
                LogEvents.ExternalPromptCacheHit(_logger, repo, refName, refreshedIndex.Prompts.Count, "etag-304-not-modified");
                return BuildResult(repo, refName, ExternalPromptLoadStatus.RemoteNotModified, cacheDir, cacheIndexPath, refreshedIndex,
                    "Upstream unchanged (HTTP 304 Not Modified); renewed local cache TTL.");
            }

            if (!treeResponse.IsSuccessStatusCode)
            {
                var reason = $"GitHub API returned HTTP {treeResponse.StatusCodeValue} {treeResponse.ReasonPhrase}".Trim();
                return HandleRemoteFailure(repo, refName, cacheDir, cacheIndexPath, cachedIndex, reason);
            }

            var (treeSha, markdownPaths) = ParseTreePayload(treeResponse.Body);
            var entries = new List<ExternalPromptEntry>();
            var skippedStubs = 0;

            foreach (var path in markdownPaths.Take(MaxBlobCount))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ExternalPromptMarkdownParser.IsNonPromptPath(path))
                {
                    skippedStubs++;
                    continue;
                }

                var rawUrl = BuildRawGitHubUrl(repo, refName, path);
                var blobResponse = _resiliencePolicy.SendWithRetry(
                    _httpClient,
                    () =>
                    {
                        var req = new HttpRequestMessage(HttpMethod.Get, rawUrl);
                        req.Headers.UserAgent.ParseAdd("SmartBacklogAssistant/1.2");
                        return req;
                    },
                    "github-prompts-raw",
                    _logger,
                    cancellationToken: cancellationToken);

                if (!blobResponse.IsSuccessStatusCode)
                {
                    skippedStubs++;
                    continue;
                }

                var parsed = _parser.ExtractPrompts(path, blobResponse.Body, out var wasStub);
                if (wasStub || parsed.Count == 0)
                {
                    skippedStubs++;
                    continue;
                }

                entries.AddRange(parsed);
            }

            var updatedIndex = new ExternalPromptCacheIndex(
                Repository: repo,
                Branch: refName,
                TreeETag: treeResponse.ETag ?? cachedIndex?.TreeETag,
                TreeSha: treeSha,
                FetchedAtUtc: nowUtc,
                TtlMinutes: _cacheTtlMinutes,
                Prompts: entries,
                SkippedStubCount: skippedStubs);

            TryWriteCacheIndex(cacheDir, cacheIndexPath, updatedIndex);
            LogEvents.ExternalPromptSynced(_logger, repo, refName, entries.Count, skippedStubs);
            return BuildResult(repo, refName, ExternalPromptLoadStatus.RemoteSynced, cacheDir, cacheIndexPath, updatedIndex,
                $"Synced {entries.Count} prompt block(s) from {repo}@{refName}.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return HandleRemoteFailure(
                repo,
                refName,
                cacheDir,
                cacheIndexPath,
                cachedIndex,
                $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    public static string GetCacheDirectory(WorkspaceDirectories workspace, string repository, string branch)
    {
        var safeKey = SanitizeSegment(repository) + "__" + SanitizeSegment(branch);
        return Path.Combine(workspace.ProjectRoot, "prompt-cache", safeKey);
    }

    private ExternalPromptLoadResult HandleRemoteFailure(
        string repo,
        string refName,
        string cacheDir,
        string cacheIndexPath,
        ExternalPromptCacheIndex? cachedIndex,
        string rawReason)
    {
        var redacted = _secretRedactor.Redact(rawReason);
        if (cachedIndex is not null)
        {
            LogEvents.ExternalPromptCacheHit(_logger, repo, refName, cachedIndex.Prompts.Count, "remote-error-stale-cache-fallback");
            return BuildResult(repo, refName, ExternalPromptLoadStatus.RemoteErrorCacheFallback, cacheDir, cacheIndexPath, cachedIndex,
                $"Remote sync unavailable ({redacted}); serving stale cached prompts.");
        }

        return new ExternalPromptLoadResult(
            repo,
            refName,
            ExternalPromptLoadStatus.UnavailableFallback,
            cacheDir,
            cacheIndexPath,
            FetchedAtUtc: null,
            TreeETag: null,
            Prompts: [],
            SkippedStubCount: 0,
            DiagnosticMessage: $"Remote sync unavailable ({redacted}) and no cached prompts exist yet.");
    }

    private static (string? TreeSha, List<string> MarkdownPaths) ParseTreePayload(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var treeSha = root.TryGetProperty("sha", out var shaProp) && shaProp.ValueKind == JsonValueKind.String
            ? shaProp.GetString()
            : null;

        var paths = new List<string>();
        if (root.TryGetProperty("tree", out var treeProp) && treeProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in treeProp.EnumerateArray())
            {
                var type = item.TryGetProperty("type", out var typeProp) ? typeProp.GetString() : null;
                var path = item.TryGetProperty("path", out var pathProp) ? pathProp.GetString() : null;
                if (string.Equals(type, "blob", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(path) &&
                    path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                {
                    paths.Add(path.Replace('\\', '/'));
                }
            }
        }

        return (treeSha, paths);
    }

    private static ExternalPromptLoadResult BuildResult(
        string repo,
        string refName,
        ExternalPromptLoadStatus status,
        string cacheDir,
        string cacheIndexPath,
        ExternalPromptCacheIndex index,
        string diagnostic) =>
        new(
            Repository: repo,
            Branch: refName,
            Status: status,
            CacheDirectory: cacheDir,
            CacheIndexPath: cacheIndexPath,
            FetchedAtUtc: index.FetchedAtUtc,
            TreeETag: index.TreeETag,
            Prompts: index.Prompts,
            SkippedStubCount: index.SkippedStubCount,
            DiagnosticMessage: diagnostic);

    private static ExternalPromptCacheIndex? TryReadCacheIndex(string cacheIndexPath)
    {
        try
        {
            if (!File.Exists(cacheIndexPath))
            {
                return null;
            }

            var json = File.ReadAllText(cacheIndexPath);
            return JsonSerializer.Deserialize<ExternalPromptCacheIndex>(json, CacheJsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static void TryWriteCacheIndex(string cacheDir, string cacheIndexPath, ExternalPromptCacheIndex index)
    {
        Directory.CreateDirectory(cacheDir);
        var tempPath = cacheIndexPath + ".tmp";
        var json = JsonSerializer.Serialize(index, CacheJsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, cacheIndexPath, overwrite: true);
    }

    private static string BuildRawGitHubUrl(string repo, string branch, string relativePath)
    {
        var escapedSegments = relativePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString);
        return $"https://raw.githubusercontent.com/{repo}/{Uri.EscapeDataString(branch)}/{string.Join('/', escapedSegments)}";
    }

    private static bool IsValidRepoSegment(string segment) =>
        !string.IsNullOrWhiteSpace(segment) &&
        segment.All(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_');

    private static string SanitizeSegment(string value)
    {
        var chars = value.Trim().Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_').ToArray();
        return new string(chars);
    }
}
