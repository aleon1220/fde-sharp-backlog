using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using SmartBacklogAssistant.Domain;
using SmartBacklogAssistant.Services;

namespace SmartBacklogAssistant.Tests.Unit;

public sealed class ExternalPromptRepositoryTests : IDisposable
{
    private readonly string _tempWorkspaceRoot;

    public ExternalPromptRepositoryTests()
    {
        _tempWorkspaceRoot = Path.Combine(Path.GetTempPath(), $"sba-ext-prompts-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempWorkspaceRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempWorkspaceRoot))
        {
            Directory.Delete(_tempWorkspaceRoot, recursive: true);
        }
    }

    [Fact]
    public void Parser_ExtractsDetailsFieldsetHeadingAndBlockquote_WhileSkippingStubsAndDocs()
    {
        var parser = new ExternalPromptMarkdownParser();

        // 1. Non-prompt docs and template scaffolds are skipped cleanly.
        Assert.Empty(parser.ExtractPrompts("README.md", "# Repository Readme\nSome overview text.", out var readmeSkipped));
        Assert.True(readmeSkipped);
        Assert.Empty(parser.ExtractPrompts("meetings/README.md", "# Folder Index\nList of prompts.", out var folderReadmeSkipped));
        Assert.True(folderReadmeSkipped);
        Assert.Empty(parser.ExtractPrompts("templates/use-case-template.md", "# Use Case Template\n## Overview", out var templateSkipped));
        Assert.True(templateSkipped);
        Assert.Empty(parser.ExtractPrompts("retrospectives/weekly-retro.md", "   \n<!-- placeholder -->\n", out var emptySkipped));
        Assert.True(emptySkipped);
        Assert.Empty(parser.ExtractPrompts("policies/stub.md", "# Policy\nTBD", out var stubSkipped));
        Assert.True(stubSkipped);

        // 2. <details><summary> with tiny copy/paste placeholder fence + substantive blockquote body.
        var blockquoteDetailsMd = """
            # MS Teams Transcript Analysis

            <details>
            <summary>Teams Transcript Prompt (Click to expand)</summary>

            ```text
            copy and paste below
            ```

            > Role & Persona: You are a Senior Principal Systems Analyst reviewing an MS Teams transcript.
            > Task Instructions: Extract concrete architectural decisions, owners, and deadlines strictly from the transcript.
            > Output Format: Present concise user stories and open questions cleanly.

            </details>
            """;

        var blockquoteEntries = parser.ExtractPrompts("meetings/analyse-msteams-transcript.md", blockquoteDetailsMd, out var blockquoteSkipped);
        Assert.False(blockquoteSkipped);
        var bqEntry = Assert.Single(blockquoteEntries);
        Assert.Equal("meetings", bqEntry.Category);
        Assert.Equal("details", bqEntry.WrapperFormat);
        Assert.Equal("Teams Transcript Prompt (Click to expand)", bqEntry.Title);
        Assert.Contains("Senior Principal Systems Analyst", bqEntry.Content);
        Assert.DoesNotContain("copy and paste below", bqEntry.Content);
        Assert.False(string.IsNullOrWhiteSpace(bqEntry.ContentHash));

        // 3. <fieldset><legend> containing two fenced blocks.
        var fieldsetMd = """
            # Incident Triage Prompt Set

            <fieldset>
            <legend>Cloud Migration Readiness Prompts</legend>

            ### Phase 1 Discovery
            ```text
            You are a Cloud Migration Architect auditing existing service dependencies, SLOs, and cutover windows before scheduling Jira epics.
            ```

            ### Phase 2 Cutover Validation
            ```text
            You are an SRE Release Manager generating a rollback-safe cutover checklist with verification commands and acceptance criteria.
            ```

            </fieldset>
            """;

        var fieldsetEntries = parser.ExtractPrompts("software-development-lifecycle/service-migration.md", fieldsetMd, out var fieldsetSkipped);
        Assert.False(fieldsetSkipped);
        Assert.Equal(2, fieldsetEntries.Count);
        Assert.All(fieldsetEntries, entry =>
        {
            Assert.Equal("software-development-lifecycle", entry.Category);
            Assert.Equal("fieldset", entry.WrapperFormat);
        });
        Assert.Equal("Phase 1 Discovery", fieldsetEntries[0].Title);
        Assert.Equal(1, fieldsetEntries[0].BlockIndex);
        Assert.Equal("Phase 2 Cutover Validation", fieldsetEntries[1].Title);
        Assert.Equal(2, fieldsetEntries[1].BlockIndex);

        // 4. Heading + fenced block without HTML wrapper.
        var headingMd = """
            # PDF Operations

            ## Summarize Technical Specification PDF
            ```markdown
            Analyze the uploaded engineering PDF specification and extract security boundaries, data schemas, and testable Jira acceptance criteria.
            ```
            """;

        var headingEntries = parser.ExtractPrompts("pdfs/pdf-ops.md", headingMd, out var headingSkipped);
        Assert.False(headingSkipped);
        var headingEntry = Assert.Single(headingEntries);
        Assert.Equal("pdfs", headingEntry.Category);
        Assert.Equal("heading", headingEntry.WrapperFormat);
        Assert.Equal("Summarize Technical Specification PDF", headingEntry.Title);
    }

    [Fact]
    public void RepositoryService_SyncsCachesRevalidates304_AndFallsBackOfflineOrOnHttpFailure()
    {
        var clock = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));
        var mode = "sync";
        var requestCount = 0;
        var seenIfNoneMatch = new List<string?>();

        using var handler = new StubHttpMessageHandler(req =>
        {
            requestCount++;
            var uri = req.RequestUri!.ToString();
            if (uri.Contains("/git/trees/", StringComparison.Ordinal))
            {
                seenIfNoneMatch.Add(req.Headers.TryGetValues("If-None-Match", out var etags) ? etags.FirstOrDefault() : null);

                if (mode == "304")
                {
                    return new HttpResponseMessage(HttpStatusCode.NotModified);
                }

                if (mode == "429")
                {
                    return TestHttp.Json("""{"message":"API rate limit exceeded"}""", HttpStatusCode.TooManyRequests);
                }

                var treeJson = """
                    {
                      "sha": "tree-sha-1",
                      "tree": [
                        { "path": "README.md", "type": "blob" },
                        { "path": "retrospectives/weekly-retro.md", "type": "blob" },
                        { "path": "meetings/sprint-planning.md", "type": "blob" }
                      ]
                    }
                    """;
                var resp = TestHttp.Json(treeJson);
                resp.Headers.ETag = new EntityTagHeaderValue("\"tree-etag-v1\"", isWeak: true);
                return resp;
            }

            if (uri.EndsWith("retrospectives/weekly-retro.md", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("TBD")
                };
            }

            if (uri.EndsWith("meetings/sprint-planning.md", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        # Sprint Planning Prompt
                        <details>
                        <summary>Sprint Backlog Grooming</summary>
                        ```text
                        Review the sprint transcript, identify dependencies, risk owners, and decompose deliverables into Type01 stories.
                        ```
                        </details>
                        """)
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var policy = new AiHttpResiliencePolicy(maxRetries: 1, baseDelay: TimeSpan.Zero, maxRetryDelay: TimeSpan.Zero, sleep: _ => { });
        var service = new ExternalPromptRepositoryService(
            httpClient: http,
            resiliencePolicy: policy,
            timeProvider: clock,
            cacheTtlMinutes: 60);

        var workspace = new WorkspacePathService(_ => null).Resolve(_tempWorkspaceRoot);

        // 1. Cold sync -> RemoteSynced
        var initial = service.LoadPrompts(workspace);
        Assert.Equal(ExternalPromptLoadStatus.RemoteSynced, initial.Status);
        Assert.Single(initial.Prompts);
        Assert.True(initial.SkippedStubCount >= 2);
        Assert.True(File.Exists(initial.CacheIndexPath));
        Assert.Equal("W/\"tree-etag-v1\"", initial.TreeETag);
        var countAfterSync = requestCount;

        // 2. Within TTL -> CacheHitFresh with 0 HTTP requests
        clock.Advance(TimeSpan.FromMinutes(20));
        var freshHit = service.LoadPrompts(workspace);
        Assert.Equal(ExternalPromptLoadStatus.CacheHitFresh, freshHit.Status);
        Assert.True(freshHit.IsFromCache);
        Assert.Equal(countAfterSync, requestCount);

        // 3. Past TTL -> sends If-None-Match & receives 304 -> RemoteNotModified
        clock.Advance(TimeSpan.FromMinutes(60));
        mode = "304";
        var notModified = service.LoadPrompts(workspace);
        Assert.Equal(ExternalPromptLoadStatus.RemoteNotModified, notModified.Status);
        Assert.Equal("W/\"tree-etag-v1\"", seenIfNoneMatch[^1]);
        Assert.Single(notModified.Prompts);

        // 4. Offline mode -> OfflineCacheFallback without HTTP
        var beforeOfflineCount = requestCount;
        var offlineResult = service.LoadPrompts(workspace, offline: true);
        Assert.Equal(ExternalPromptLoadStatus.OfflineCacheFallback, offlineResult.Status);
        Assert.Equal(beforeOfflineCount, requestCount);
        Assert.Single(offlineResult.Prompts);

        // 5. Force refresh hitting HTTP 429 -> falls back safely to cached prompts
        mode = "429";
        var rateLimitedFallback = service.LoadPrompts(workspace, refresh: true);
        Assert.Equal(ExternalPromptLoadStatus.RemoteErrorCacheFallback, rateLimitedFallback.Status);
        Assert.Single(rateLimitedFallback.Prompts);

        // 6. Uncached workspace offline/error -> UnavailableFallback without throwing
        var emptyWorkspace = new WorkspacePathService(_ => null).Resolve(Path.Combine(_tempWorkspaceRoot, "uncached"));
        var uncached = service.LoadPrompts(emptyWorkspace, offline: true);
        Assert.Equal(ExternalPromptLoadStatus.UnavailableFallback, uncached.Status);
        Assert.Empty(uncached.Prompts);
    }

    [Fact]
    public void CliPromptsCommand_SupportsSyncListJsonValidationAndUncachedFailureExitCodes()
    {
        var upstreamFail = false;
        using var handler = new StubHttpMessageHandler(req =>
        {
            if (upstreamFail)
            {
                return TestHttp.Json("""{"message":"forbidden"}""", HttpStatusCode.Forbidden);
            }

            if (req.RequestUri!.ToString().Contains("/git/trees/", StringComparison.Ordinal))
            {
                return TestHttp.Json("""
                    {
                      "sha": "sha-cli-1",
                      "tree": [
                        { "path": "pdfs/pdf-ops.md", "type": "blob" }
                      ]
                    }
                    """);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    # PDF Analysis
                    ## PDF Extraction Prompt
                    ```text
                    Extract security requirements, tables, and compliance deadlines from the engineering PDF document cleanly.
                    ```
                    """)
            };
        });

        using var http = new HttpClient(handler);
        var policy = new AiHttpResiliencePolicy(maxRetries: 0, baseDelay: TimeSpan.Zero, maxRetryDelay: TimeSpan.Zero, sleep: _ => { });
        var promptService = new ExternalPromptRepositoryService(httpClient: http, resiliencePolicy: policy);

        (int Exit, string Out, string Err) Run(params string[] args)
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = Program.Execute(
                args,
                new StringReader(string.Empty),
                stdout,
                stderr,
                environmentReader: _ => null,
                externalPromptRepositoryService: promptService);
            return (exit, stdout.ToString(), stderr.ToString());
        }

        // Validation exit 2 for bad --prompt-repo
        var (badRepoExit, _, badRepoErr) = Run("-w", _tempWorkspaceRoot, "prompts", "sync", "--prompt-repo", "../evil");
        Assert.Equal(CliExitCodes.ValidationFailure, badRepoExit);
        Assert.Contains("--prompt-repo", badRepoErr);

        // Sync + table output
        var (syncExit, syncOut, _) = Run("-w", _tempWorkspaceRoot, "prompts", "sync", "--refresh-prompts");
        Assert.Equal(CliExitCodes.Success, syncExit);
        Assert.Contains("PDF Extraction Prompt", syncOut);
        Assert.Contains("pdfs/pdf-ops.md", syncOut);

        // Offline list --json
        var (jsonExit, jsonOut, _) = Run("-w", _tempWorkspaceRoot, "prompts", "list", "--offline", "--json");
        Assert.Equal(CliExitCodes.Success, jsonExit);
        using var parsed = JsonDocument.Parse(jsonOut);
        Assert.Equal("OfflineCacheFallback", parsed.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, parsed.RootElement.GetProperty("prompts").GetArrayLength());

        // Uncached online sync failure -> exit 1; list without cache -> graceful exit 0 fallback
        upstreamFail = true;
        var emptyWorkspace = Path.Combine(_tempWorkspaceRoot, "empty-cli");
        var (uncachedSyncExit, _, _) = Run("-w", emptyWorkspace, "prompts", "sync");
        Assert.Equal(CliExitCodes.RuntimeFailure, uncachedSyncExit);

        var (uncachedListExit, uncachedListOut, _) = Run("-w", emptyWorkspace, "prompts", "list");
        Assert.Equal(CliExitCodes.Success, uncachedListExit);
        Assert.Contains("No cached", uncachedListOut, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class MutableTestTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _now = startUtc;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }
}
