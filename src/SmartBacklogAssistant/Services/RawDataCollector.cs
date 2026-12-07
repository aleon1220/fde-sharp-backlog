using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace SmartBacklogAssistant.Services;

/// <summary>
/// Summary of the most recent ingestion: byte budget enforcement and control-character sanitization (#45).
/// </summary>
/// <param name="Source">File path or <c>text</c> for inline/goal input.</param>
/// <param name="OriginalBytes">Size of the untrusted input in bytes before truncation.</param>
/// <param name="RetainedBytes">UTF-8 size of the normalized content handed to the workflow.</param>
/// <param name="MaxInputBytes">Effective byte budget (<see cref="RawDataCollector.MaxInputBytesEnvVar"/>).</param>
/// <param name="WasTruncated">Whether the input exceeded the budget and was cut to fit.</param>
/// <param name="RemovedControlSequences">Escape sequences / control characters stripped by <see cref="InputSanitizer"/>.</param>
public sealed record IngestionReport(
    string Source,
    long OriginalBytes,
    long RetainedBytes,
    int MaxInputBytes,
    bool WasTruncated,
    int RemovedControlSequences);

/// <summary>
/// Step 1 (Local -&gt; Collect raw data): Reads and validates raw unstructured notes.
/// </summary>
public sealed class RawDataCollector
{
    /// <summary>Environment variable overriding the per-input byte budget (plain bytes or <c>KB</c>/<c>MB</c> suffix).</summary>
    public const string MaxInputBytesEnvVar = "SBA_MAX_INPUT_BYTES";

    /// <summary>Default per-input byte budget (256 KB).</summary>
    public const int DefaultMaxInputBytes = 256 * 1024;

    /// <summary>Smallest accepted byte budget; lower values fall back to <see cref="DefaultMaxInputBytes"/>.</summary>
    public const int MinimumMaxInputBytes = 1024;

    private readonly ILogger<RawDataCollector> _logger;
    private bool _pendingAttachmentTruncated;
    private long _pendingAttachmentExtraOriginalBytes;
    private int _pendingAttachmentRemovedControlSequences;

    public RawDataCollector(
        ILogger<RawDataCollector>? logger = null,
        Func<string, string?>? environmentReader = null,
        int? maxInputBytes = null)
    {
        _logger = logger ?? NullLogger<RawDataCollector>.Instance;
        MaxInputBytes = maxInputBytes is >= MinimumMaxInputBytes
            ? maxInputBytes.Value
            : ResolveMaxInputBytes((environmentReader ?? Environment.GetEnvironmentVariable)(MaxInputBytesEnvVar));
    }

    /// <summary>Effective per-input byte budget.</summary>
    public int MaxInputBytes { get; }

    /// <summary>Report for the most recent <see cref="CollectFromFile"/> / <see cref="CollectFromText"/> call.</summary>
    public IngestionReport? LastIngestionReport { get; private set; }

    /// <summary>
    /// Preserves cumulative truncation and sanitization counts from attached <c>@file</c> reads
    /// so the immediately following goal collection call does not lose file-level guardrail telemetry (#45).
    /// </summary>
    public void PreservePendingAttachmentMetrics(bool wasTruncated, long extraOriginalBytes, int removedControlSequences)
    {
        _pendingAttachmentTruncated = wasTruncated;
        _pendingAttachmentExtraOriginalBytes = Math.Max(0, extraOriginalBytes);
        _pendingAttachmentRemovedControlSequences = Math.Max(0, removedControlSequences);
    }

    /// <summary>
    /// Parses <see cref="MaxInputBytesEnvVar"/> values such as <c>262144</c>, <c>512KB</c>, <c>2mb</c>.
    /// Missing, malformed, or too-small values resolve to <see cref="DefaultMaxInputBytes"/>.
    /// </summary>
    public static int ResolveMaxInputBytes(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return DefaultMaxInputBytes;
        }

        var token = rawValue.Trim().ToUpperInvariant();
        long multiplier = 1;
        if (token.EndsWith("KB", StringComparison.Ordinal) || token.EndsWith('K'))
        {
            multiplier = 1024;
            token = token.TrimEnd('B').TrimEnd('K');
        }
        else if (token.EndsWith("MB", StringComparison.Ordinal) || token.EndsWith('M'))
        {
            multiplier = 1024 * 1024;
            token = token.TrimEnd('B').TrimEnd('M');
        }
        else if (token.EndsWith('B'))
        {
            token = token.TrimEnd('B');
        }

        if (!long.TryParse(token.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return DefaultMaxInputBytes;
        }

        var bytes = number > int.MaxValue ? int.MaxValue : number * multiplier;
        if (bytes < MinimumMaxInputBytes)
        {
            return DefaultMaxInputBytes;
        }

        return bytes > int.MaxValue ? int.MaxValue : (int)bytes;
    }

    public string CollectFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Input file path cannot be empty.", nameof(filePath));
        }

        if (Directory.Exists(filePath))
        {
            var firstFile = Directory
                .EnumerateFiles(filePath)
                .Where(f => f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();

            if (firstFile is null)
            {
                throw new FileNotFoundException($"No raw input files (.txt or .md) found in directory '{filePath}'.", filePath);
            }

            filePath = firstFile;
        }
        else if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"Raw input file not found at '{filePath}'.", filePath);
        }

        LogEvents.CollectingFromFile(_logger, filePath);
        var originalBytes = new FileInfo(filePath).Length;
        var content = originalBytes > MaxInputBytes
            ? ReadBoundedText(filePath, MaxInputBytes)
            : File.ReadAllText(filePath);
        return CollectCore(content, filePath, originalBytes, originalBytes > MaxInputBytes);
    }

    public string CollectFromGoal(string goalOrTitle) =>
        CollectFromText(FormatGoalHeader(goalOrTitle));

    private static string FormatGoalHeader(string goalOrTitle)
    {
        if (string.IsNullOrWhiteSpace(goalOrTitle))
        {
            throw new ArgumentException("Goal or title cannot be empty.", nameof(goalOrTitle));
        }

        var cleanedGoal = goalOrTitle.Trim();
        if (cleanedGoal.StartsWith("Goal:", StringComparison.OrdinalIgnoreCase) ||
            cleanedGoal.StartsWith("Title:", StringComparison.OrdinalIgnoreCase))
        {
            return cleanedGoal;
        }

        return $"Goal: {cleanedGoal}";
    }

    public sealed record InlineGoalInput(
        string GoalExpression,
        string? InlineDetails,
        bool EnableWebSearch);

    /// <summary>
    /// Parses compact interactive draft inputs such as
    /// <c>Check Geocaching 2026 hiding movie theme | Include rules and dates --search</c>.
    /// Plain single-line goals without <c>|</c> or <c>--search</c>/<c>--web</c> pass through unchanged.
    /// </summary>
    public static InlineGoalInput ParseInlineGoalModifiers(string rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return new InlineGoalInput(string.Empty, null, false);
        }

        var enableSearch = false;
        var withoutSearchFlags = StripStandaloneSearchFlags(rawInput, ref enableSearch);

        var pipeIndex = FindUnquotedPipeIndex(withoutSearchFlags);
        if (pipeIndex < 0)
        {
            return new InlineGoalInput(withoutSearchFlags.Trim(), null, enableSearch);
        }

        var goalPart = withoutSearchFlags[..pipeIndex].Trim();
        var detailsPart = withoutSearchFlags[(pipeIndex + 1)..].Trim();

        return new InlineGoalInput(
            GoalExpression: goalPart,
            InlineDetails: string.IsNullOrWhiteSpace(detailsPart) ? null : detailsPart,
            EnableWebSearch: enableSearch);
    }

    public string CollectFromGoalWithContext(
        string goalOrTitle,
        string? details = null,
        string? webResearchFindings = null,
        string? previousDraftSummary = null,
        string? refinementInstructions = null)
    {
        var baseGoal = FormatGoalHeader(goalOrTitle);
        var hasDetails = !string.IsNullOrWhiteSpace(details);
        var hasWeb = !string.IsNullOrWhiteSpace(webResearchFindings);
        var hasPrevious = !string.IsNullOrWhiteSpace(previousDraftSummary);
        var hasRefinement = !string.IsNullOrWhiteSpace(refinementInstructions);

        if (!hasDetails && !hasWeb && !hasPrevious && !hasRefinement)
        {
            return CollectFromText(baseGoal);
        }

        var parts = new List<string> { baseGoal };

        if (hasDetails)
        {
            var normalizedDetails = details!.Trim().Replace("\r\n", "\n");
            if (normalizedDetails.StartsWith("Context:", StringComparison.OrdinalIgnoreCase))
            {
                parts.Add(normalizedDetails);
            }
            else if (normalizedDetails.Contains('\n'))
            {
                parts.Add($"Context:\n{normalizedDetails}");
            }
            else
            {
                parts.Add($"Context: {normalizedDetails}");
            }
        }

        if (hasWeb)
        {
            parts.Add($"Web Research Findings:\n{webResearchFindings!.Trim().Replace("\r\n", "\n")}");
        }

        if (hasPrevious)
        {
            parts.Add($"Previous Draft:\n{previousDraftSummary!.Trim().Replace("\r\n", "\n")}");
        }

        if (hasRefinement)
        {
            parts.Add($"Refinement Instructions:\n{refinementInstructions!.Trim().Replace("\r\n", "\n")}");
        }

        return CollectFromText(string.Join("\n\n", parts));
    }

    public IReadOnlyList<string> GetInputFilesFromDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return [];
        }

        var files = Directory
            .EnumerateFiles(directoryPath)
            .Where(f => f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        LogEvents.EnumeratedInputFiles(_logger, files.Length, directoryPath);
        return files;
    }

    public string CollectFromText(string rawText) =>
        CollectCore(rawText, "text", originalBytes: null, alreadyTruncated: false);

    private string CollectCore(string rawText, string source, long? originalBytes, bool alreadyTruncated)
    {
        var consumePending = string.Equals(source, "text", StringComparison.Ordinal);
        var pendingTruncated = consumePending && _pendingAttachmentTruncated;
        var pendingExtraOriginalBytes = consumePending ? _pendingAttachmentExtraOriginalBytes : 0L;
        var pendingRemovedSequences = consumePending ? _pendingAttachmentRemovedControlSequences : 0;

        _pendingAttachmentTruncated = false;
        _pendingAttachmentExtraOriginalBytes = 0;
        _pendingAttachmentRemovedControlSequences = 0;

        if (string.IsNullOrWhiteSpace(rawText))
        {
            throw new InvalidOperationException("Collected raw data cannot be empty or whitespace.");
        }

        var sanitized = InputSanitizer.StripUnsafeControlCharacters(rawText);
        if (sanitized.WasModified)
        {
            LogEvents.RawInputSanitized(_logger, sanitized.RemovedCount, source);
        }

        var normalized = sanitized.Text.Trim().Replace("\r\n", "\n");
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new InvalidOperationException("Collected raw data cannot be empty or whitespace.");
        }

        var effectiveOriginalBytes = (originalBytes ?? Encoding.UTF8.GetByteCount(rawText)) + pendingExtraOriginalBytes;
        var truncated = alreadyTruncated || pendingTruncated;
        if (Encoding.UTF8.GetByteCount(normalized) > MaxInputBytes)
        {
            normalized = TruncateUtf8(normalized, MaxInputBytes).TrimEnd();
            truncated = true;
        }

        var retainedBytes = Encoding.UTF8.GetByteCount(normalized);
        if (truncated)
        {
            LogEvents.RawInputTruncated(_logger, source, retainedBytes, effectiveOriginalBytes, MaxInputBytes);
        }

        LastIngestionReport = new IngestionReport(
            Source: source,
            OriginalBytes: effectiveOriginalBytes,
            RetainedBytes: retainedBytes,
            MaxInputBytes: MaxInputBytes,
            WasTruncated: truncated,
            RemovedControlSequences: sanitized.RemovedCount + pendingRemovedSequences);

        LogEvents.RawTextCollected(_logger, normalized.Length);
        return normalized;
    }

    /// <summary>
    /// Reads at most <paramref name="maxBytes"/> bytes from <paramref name="filePath"/> (honouring BOMs) instead of
    /// loading unbounded content into memory, dropping any trailing partial multi-byte character.
    /// </summary>
    private static string ReadBoundedText(string filePath, int maxBytes)
    {
        var buffer = new byte[maxBytes];
        int read;
        using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            read = stream.ReadAtLeast(buffer, maxBytes, throwOnEndOfStream: false);
        }

        using var reader = new StreamReader(new MemoryStream(buffer, 0, read), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd().TrimEnd('\uFFFD');
    }

    private static string TruncateUtf8(string text, int maxBytes)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= maxBytes)
        {
            return text;
        }

        return Encoding.UTF8.GetString(bytes, 0, maxBytes).TrimEnd('\uFFFD');
    }

    private static string StripStandaloneSearchFlags(string text, ref bool enableSearch)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        char? quote = null;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote.HasValue)
            {
                current.Append(ch);
                if (ch == quote.Value)
                {
                    quote = null;
                }
            }
            else if (ch is '"' or '\'')
            {
                quote = ch;
                current.Append(ch);
            }
            else if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0)
                {
                    FlushToken(tokens, current, ref enableSearch);
                }
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
        {
            FlushToken(tokens, current, ref enableSearch);
        }

        return string.Join(' ', tokens);
    }

    private static void FlushToken(List<string> tokens, System.Text.StringBuilder current, ref bool enableSearch)
    {
        var token = current.ToString();
        current.Clear();

        if (token.Equals("--search", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("--web", StringComparison.OrdinalIgnoreCase))
        {
            enableSearch = true;
            return;
        }

        tokens.Add(token);
    }

    private static int FindUnquotedPipeIndex(string text)
    {
        char? quote = null;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote.HasValue)
            {
                if (ch == quote.Value)
                {
                    quote = null;
                }
            }
            else if (ch is '"' or '\'')
            {
                quote = ch;
            }
            else if (ch == '|')
            {
                return i;
            }
        }

        return -1;
    }
}
