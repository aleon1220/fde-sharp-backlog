namespace SmartBacklogAssistant.Domain;

public enum ExternalPromptLoadStatus
{
    CacheHitFresh = 0,
    RemoteSynced = 1,
    RemoteNotModified = 2,
    OfflineCacheFallback = 3,
    RemoteErrorCacheFallback = 4,
    UnavailableFallback = 5
}

public sealed record ExternalPromptEntry(
    string Id,
    string SourcePath,
    string Category,
    string Title,
    string WrapperFormat,
    int BlockIndex,
    string Content,
    string ContentHash);

public sealed record ExternalPromptCacheIndex(
    string Repository,
    string Branch,
    string? TreeETag,
    string? TreeSha,
    DateTimeOffset FetchedAtUtc,
    int TtlMinutes,
    IReadOnlyList<ExternalPromptEntry> Prompts,
    int SkippedStubCount = 0);

public sealed record ExternalPromptLoadResult(
    string Repository,
    string Branch,
    ExternalPromptLoadStatus Status,
    string CacheDirectory,
    string CacheIndexPath,
    DateTimeOffset? FetchedAtUtc,
    string? TreeETag,
    IReadOnlyList<ExternalPromptEntry> Prompts,
    int SkippedStubCount,
    string? DiagnosticMessage = null)
{
    public bool IsFromCache => Status is
        ExternalPromptLoadStatus.CacheHitFresh or
        ExternalPromptLoadStatus.RemoteNotModified or
        ExternalPromptLoadStatus.OfflineCacheFallback or
        ExternalPromptLoadStatus.RemoteErrorCacheFallback;
}
