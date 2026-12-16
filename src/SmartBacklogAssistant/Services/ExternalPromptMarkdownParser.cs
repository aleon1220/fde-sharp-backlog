using System.Security.Cryptography;
using System.Text;
using SmartBacklogAssistant.Domain;

namespace SmartBacklogAssistant.Services;

/// <summary>
/// Parses heterogeneous prompt markdown files (such as &lt;details&gt;&lt;summary&gt;,
/// &lt;fieldset&gt;&lt;legend&gt;, ## Heading fenced blocks, and blockquote templates)
/// while safely skipping non-prompt documentation and empty stubs.
/// </summary>
public sealed class ExternalPromptMarkdownParser
{
    private static readonly HashSet<string> NonPromptFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "README.md",
        "CATALOG.md",
        "STANDARDS.md",
        "LICENSE.md"
    };

    public static bool IsNonPromptPath(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return true;
        }

        var normalized = sourcePath.Replace('\\', '/').Trim().TrimStart('.', '/');
        if (!normalized.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var fileName = Path.GetFileName(normalized);
        if (NonPromptFileNames.Contains(fileName))
        {
            return true;
        }

        if (normalized.StartsWith("templates/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    public IReadOnlyList<ExternalPromptEntry> ExtractPrompts(
        string sourcePath,
        string? markdown,
        out bool skippedAsStub)
    {
        skippedAsStub = false;
        if (IsNonPromptPath(sourcePath) || string.IsNullOrWhiteSpace(markdown))
        {
            skippedAsStub = true;
            return [];
        }

        var normalizedPath = sourcePath.Replace('\\', '/').Trim().TrimStart('.', '/');
        var category = ExtractCategory(normalizedPath);
        var cleanedMarkdown = StripHtmlComments(markdown.Replace("\r\n", "\n").Replace('\r', '\n'));
        var lines = cleanedMarkdown.Split('\n');

        var documentTitle = FindDocumentTitle(lines) ?? HumanizeFileName(normalizedPath);
        var extracted = new List<(string Title, string WrapperFormat, string Content)>();
        var consumedLines = new bool[lines.Length];

        // Pass 1: Extract <details><summary>...</summary>...</details> and <fieldset><legend>...</legend>...</fieldset> blocks.
        ExtractWrapperSections(lines, documentTitle, consumedLines, extracted);

        // Pass 2: Extract ## Heading + fenced code blocks outside wrapper sections.
        ExtractHeadingFencedBlocks(lines, documentTitle, consumedLines, extracted);

        // Pass 3: Fallback substantive plain/blockquote prompt when no wrappers or fenced blocks matched.
        if (extracted.Count == 0)
        {
            var fallbackBody = ExtractFallbackProseBody(lines);
            if (!string.IsNullOrWhiteSpace(fallbackBody))
            {
                extracted.Add((documentTitle, "markdown", fallbackBody));
            }
        }

        if (extracted.Count == 0)
        {
            skippedAsStub = true;
            return [];
        }

        var total = extracted.Count;
        var results = new List<ExternalPromptEntry>(total);
        for (var i = 0; i < total; i++)
        {
            var item = extracted[i];
            var blockIndex = i + 1;
            var id = total == 1 ? normalizedPath : $"{normalizedPath}#{blockIndex}";
            var hash = ComputeSha256Hex(item.Content);
            results.Add(new ExternalPromptEntry(
                Id: id,
                SourcePath: normalizedPath,
                Category: category,
                Title: item.Title,
                WrapperFormat: item.WrapperFormat,
                BlockIndex: blockIndex,
                Content: item.Content,
                ContentHash: hash));
        }

        return results;
    }

    private static void ExtractWrapperSections(
        string[] lines,
        string documentTitle,
        bool[] consumedLines,
        List<(string Title, string WrapperFormat, string Content)> output)
    {
        var i = 0;
        while (i < lines.Length)
        {
            var trimmed = lines[i].Trim();
            string? wrapperFormat = null;
            string? closeTag = null;
            string? labelOpenTag = null;
            string? labelCloseTag = null;

            if (StartsWithTag(trimmed, "<details"))
            {
                wrapperFormat = "details";
                closeTag = "</details>";
                labelOpenTag = "<summary";
                labelCloseTag = "</summary>";
            }
            else if (StartsWithTag(trimmed, "<fieldset"))
            {
                wrapperFormat = "fieldset";
                closeTag = "</fieldset>";
                labelOpenTag = "<legend";
                labelCloseTag = "</legend>";
            }

            if (wrapperFormat is null || closeTag is null || labelOpenTag is null || labelCloseTag is null)
            {
                i++;
                continue;
            }

            var endLine = -1;
            for (var j = i + 1; j < lines.Length; j++)
            {
                if (lines[j].Contains(closeTag, StringComparison.OrdinalIgnoreCase))
                {
                    endLine = j;
                    break;
                }
            }

            if (endLine < 0)
            {
                i++;
                continue;
            }

            for (var k = i; k <= endLine; k++)
            {
                consumedLines[k] = true;
            }

            var sectionLines = lines[i..(endLine + 1)];
            var sectionTitle = ExtractWrapperLabel(sectionLines, labelOpenTag, labelCloseTag) ?? documentTitle;
            var blocksAdded = 0;

            var innerFenced = ExtractFencedBlocks(sectionLines, sectionTitle);
            foreach (var block in innerFenced)
            {
                if (!IsPlaceholderSnippet(block.Content))
                {
                    output.Add((block.Title, wrapperFormat, block.Content));
                    blocksAdded++;
                }
            }

            if (blocksAdded == 0)
            {
                var proseBody = ExtractInnerWrapperBody(sectionLines, labelOpenTag, labelCloseTag, wrapperFormat);
                if (!string.IsNullOrWhiteSpace(proseBody) && !IsStubText(proseBody))
                {
                    output.Add((sectionTitle, wrapperFormat, proseBody));
                }
            }

            i = endLine + 1;
        }
    }

    private static void ExtractHeadingFencedBlocks(
        string[] lines,
        string documentTitle,
        bool[] consumedLines,
        List<(string Title, string WrapperFormat, string Content)> output)
    {
        var currentHeading = documentTitle;
        var inFence = false;
        var fenceTitle = documentTitle;
        var fenceLines = new List<string>();

        for (var i = 0; i < lines.Length; i++)
        {
            if (consumedLines[i])
            {
                if (inFence)
                {
                    inFence = false;
                    fenceLines.Clear();
                }

                continue;
            }

            var line = lines[i];
            var trimmed = line.Trim();

            if (!inFence)
            {
                if (TryParseHeading(trimmed, out var headingText))
                {
                    currentHeading = headingText;
                    continue;
                }

                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    inFence = true;
                    fenceTitle = currentHeading;
                    fenceLines.Clear();
                }
            }
            else
            {
                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    var content = string.Join('\n', fenceLines).Trim();
                    inFence = false;
                    fenceLines.Clear();

                    if (content.Length >= 40 && !IsPlaceholderSnippet(content) && !IsStubText(content))
                    {
                        output.Add((fenceTitle, "heading", content));
                    }
                }
                else
                {
                    fenceLines.Add(line);
                }
            }
        }
    }

    private static List<(string Title, string Content)> ExtractFencedBlocks(string[] lines, string defaultTitle)
    {
        var blocks = new List<(string Title, string Content)>();
        var currentTitle = defaultTitle;
        var inFence = false;
        var fenceLines = new List<string>();

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (!inFence)
            {
                if (TryParseHeading(trimmed, out var headingText))
                {
                    currentTitle = headingText;
                    continue;
                }

                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    inFence = true;
                    fenceLines.Clear();
                }
            }
            else
            {
                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    var content = string.Join('\n', fenceLines).Trim();
                    inFence = false;
                    fenceLines.Clear();
                    if (!string.IsNullOrWhiteSpace(content))
                    {
                        blocks.Add((currentTitle, content));
                    }
                }
                else
                {
                    fenceLines.Add(line);
                }
            }
        }

        return blocks;
    }

    private static string? ExtractWrapperLabel(string[] sectionLines, string openTag, string closeTag)
    {
        var joined = string.Join('\n', sectionLines);
        var openIdx = joined.IndexOf(openTag, StringComparison.OrdinalIgnoreCase);
        if (openIdx < 0)
        {
            return null;
        }

        var gtIdx = joined.IndexOf('>', openIdx);
        if (gtIdx < 0)
        {
            return null;
        }

        var closeIdx = joined.IndexOf(closeTag, gtIdx + 1, StringComparison.OrdinalIgnoreCase);
        if (closeIdx < 0)
        {
            return null;
        }

        var rawLabel = joined[(gtIdx + 1)..closeIdx];
        var stripped = StripHtmlTags(rawLabel);
        stripped = CollapseWhitespace(stripped).Trim(':', ' ');
        return string.IsNullOrWhiteSpace(stripped) ? null : stripped;
    }

    private static string ExtractInnerWrapperBody(
        string[] sectionLines,
        string labelOpenTag,
        string labelCloseTag,
        string wrapperFormat)
    {
        var openTag = $"<{wrapperFormat}";
        var closeTag = $"</{wrapperFormat}>";
        var inLabel = false;
        var inPlaceholderFence = false;
        var kept = new List<string>();

        foreach (var rawLine in sectionLines)
        {
            var trimmed = rawLine.Trim();
            if (StartsWithTag(trimmed, openTag) || trimmed.StartsWith(closeTag, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (StartsWithTag(trimmed, labelOpenTag))
            {
                if (!trimmed.Contains(labelCloseTag, StringComparison.OrdinalIgnoreCase))
                {
                    inLabel = true;
                }

                continue;
            }

            if (inLabel)
            {
                if (trimmed.Contains(labelCloseTag, StringComparison.OrdinalIgnoreCase))
                {
                    inLabel = false;
                }

                continue;
            }

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inPlaceholderFence = !inPlaceholderFence;
                continue;
            }

            if (inPlaceholderFence && IsPlaceholderSnippet(trimmed))
            {
                continue;
            }

            var unwrapped = UnwrapBlockquoteLine(rawLine);
            if (unwrapped.Trim() == "---")
            {
                continue;
            }

            kept.Add(unwrapped);
        }

        return CollapseBlankLines(kept);
    }

    private static string? ExtractFallbackProseBody(string[] lines)
    {
        var bodyLines = new List<string>();
        var skippedHeaderBanner = false;

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (!skippedHeaderBanner)
            {
                if (string.IsNullOrWhiteSpace(trimmed) ||
                    trimmed.StartsWith("# ", StringComparison.Ordinal) ||
                    trimmed == "---" ||
                    trimmed.StartsWith("> **Domain:**", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("> **Use When:**", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("> **Input:**", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("> **Target", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                skippedHeaderBanner = true;
            }

            bodyLines.Add(UnwrapBlockquoteLine(rawLine));
        }

        var body = CollapseBlankLines(bodyLines);
        if (body.Length < 80 || IsStubText(body))
        {
            return null;
        }

        return body;
    }

    private static string? FindDocumentTitle(string[] lines)
    {
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                var cleaned = CollapseWhitespace(StripHtmlTags(trimmed[2..])).Trim();
                if (!string.IsNullOrWhiteSpace(cleaned))
                {
                    return cleaned;
                }
            }
        }

        return null;
    }

    private static bool TryParseHeading(string trimmedLine, out string title)
    {
        title = string.Empty;
        if (!trimmedLine.StartsWith('#'))
        {
            return false;
        }

        var hashes = 0;
        while (hashes < trimmedLine.Length && trimmedLine[hashes] == '#')
        {
            hashes++;
        }

        if (hashes is < 1 or > 4 || hashes >= trimmedLine.Length || trimmedLine[hashes] != ' ')
        {
            return false;
        }

        var text = CollapseWhitespace(StripHtmlTags(trimmedLine[(hashes + 1)..])).Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        title = text;
        return true;
    }

    private static string UnwrapBlockquoteLine(string line)
    {
        var trimmedStart = line.TrimStart();
        if (trimmedStart.StartsWith("> ", StringComparison.Ordinal))
        {
            return trimmedStart[2..];
        }

        if (trimmedStart == ">")
        {
            return string.Empty;
        }

        return line;
    }

    private static bool StartsWithTag(string trimmedLine, string tagPrefix)
    {
        if (!trimmedLine.StartsWith(tagPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (trimmedLine.Length == tagPrefix.Length)
        {
            return true;
        }

        var next = trimmedLine[tagPrefix.Length];
        return next is '>' or ' ' or '\t';
    }

    private static bool IsPlaceholderSnippet(string content)
    {
        var trimmed = content.Trim();
        if (trimmed.Length < 40 &&
            trimmed.Contains("copy and paste", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return trimmed.Length < 25;
    }

    private static bool IsStubText(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length < 40)
        {
            return true;
        }

        var lower = trimmed.ToLowerInvariant();
        return lower is "tbd" or "todo" or "coming soon" or "placeholder";
    }

    private static string ExtractCategory(string normalizedPath)
    {
        var slashIndex = normalizedPath.IndexOf('/');
        return slashIndex > 0
            ? normalizedPath[..slashIndex].Trim().ToLowerInvariant()
            : "root";
    }

    private static string HumanizeFileName(string normalizedPath)
    {
        var name = Path.GetFileNameWithoutExtension(normalizedPath);
        return string.Join(
            ' ',
            name.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries)
                .Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
    }

    private static string StripHtmlComments(string input)
    {
        if (!input.Contains("<!--", StringComparison.Ordinal))
        {
            return input;
        }

        var sb = new StringBuilder(input.Length);
        var index = 0;
        while (index < input.Length)
        {
            var start = input.IndexOf("<!--", index, StringComparison.Ordinal);
            if (start < 0)
            {
                sb.Append(input, index, input.Length - index);
                break;
            }

            sb.Append(input, index, start - index);
            var end = input.IndexOf("-->", start + 4, StringComparison.Ordinal);
            if (end < 0)
            {
                break;
            }

            index = end + 3;
        }

        return sb.ToString();
    }

    private static string StripHtmlTags(string input)
    {
        if (!input.Contains('<'))
        {
            return input;
        }

        var sb = new StringBuilder(input.Length);
        var insideTag = false;
        foreach (var ch in input)
        {
            if (ch == '<')
            {
                insideTag = true;
                continue;
            }

            if (ch == '>' && insideTag)
            {
                insideTag = false;
                continue;
            }

            if (!insideTag)
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private static string CollapseWhitespace(string input)
    {
        var sb = new StringBuilder(input.Length);
        var lastWasSpace = true;
        foreach (var ch in input)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                lastWasSpace = false;
            }
        }

        return sb.ToString().Trim();
    }

    private static string CollapseBlankLines(IReadOnlyList<string> lines)
    {
        var trimmed = new List<string>(lines.Count);
        var blankRun = 0;
        foreach (var line in lines)
        {
            var endTrimmed = line.TrimEnd();
            if (endTrimmed.Length == 0)
            {
                blankRun++;
                if (blankRun <= 1 && trimmed.Count > 0)
                {
                    trimmed.Add(string.Empty);
                }
            }
            else
            {
                blankRun = 0;
                trimmed.Add(endTrimmed);
            }
        }

        while (trimmed.Count > 0 && string.IsNullOrEmpty(trimmed[^1]))
        {
            trimmed.RemoveAt(trimmed.Count - 1);
        }

        return string.Join('\n', trimmed);
    }

    private static string ComputeSha256Hex(string content)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
