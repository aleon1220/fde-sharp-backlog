using System.Text;
using System.Text.Json;
using SmartBacklogAssistant.Domain;

namespace SmartBacklogAssistant.Services;

/// <summary>
/// Represents a selectable menu row with an optional colourful value/status badge.
/// </summary>
public sealed record HighlightedMenuOption(
    string Key,
    string Label,
    string? BadgeText = null,
    ConsoleColor? BadgeForeground = null,
    ConsoleColor? BadgeBackground = null,
    string? Description = null,
    bool IsSelectedValue = false)
{
    internal int EstimateLength()
    {
        var len = 2 + Key.Length + 3 + Label.Length;
        if (!string.IsNullOrWhiteSpace(BadgeText))
        {
            len += BadgeText.Length + 3;
        }

        if (!string.IsNullOrWhiteSpace(Description))
        {
            len += Description.Length + 3;
        }

        return len;
    }
}

/// <summary>
/// Provides safe, cross-platform basic CLI coloring using <see cref="ConsoleColor"/>
/// with selectable CLI theme palettes (<c>agy</c> default, <c>uv</c>, <c>kubectl</c>)
/// that work across Windows Console, Windows Terminal, and WSL/Linux terminals
/// while degrading gracefully when output is redirected or in unit tests.
/// </summary>
public sealed class ConsoleColorWriter
{
    private readonly TextWriter _output;
    private readonly bool _useConsoleColor;
    private readonly bool _isRealConsoleOut;
    private readonly bool _canUseAnsiBuffer;
    private readonly bool _defaultSupportsUnicode;
    private StringBuilder? _batchBuffer;
    private List<(string Text, ConsoleColor? Fg, ConsoleColor? Bg)>? _winBatchSegments;
    private int _batchDepth;
    private ConsoleColor? _activeFg;
    private ConsoleColor? _activeBg;
    private int? _cachedWindowWidth;

    public ConsoleColorWriter(
        TextWriter output,
        bool? enableColor = null,
        CliThemeStyle theme = CliThemeStyle.Agy)
    {
        _output = output ?? throw new ArgumentNullException(nameof(output));
        Theme = theme;

        var noColorEnv = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NO_COLOR"));
        _isRealConsoleOut = ReferenceEquals(output, Console.Out) && !Console.IsOutputRedirected;
        _useConsoleColor = enableColor ?? (!noColorEnv && _isRealConsoleOut);
        _canUseAnsiBuffer = _useConsoleColor && _isRealConsoleOut && !OperatingSystem.IsWindows();
        _defaultSupportsUnicode = DetectUnicodeSupport(_isRealConsoleOut);
    }

    public TextWriter InnerWriter => _output;

    public bool IsColorEnabled => _useConsoleColor;

    public bool UseColor => _useConsoleColor;

    public CliThemeStyle Theme { get; set; }

    internal bool CanUseAnsiBuffer => _canUseAnsiBuffer;

    internal IDisposable BeginBatch()
    {
        if (_batchDepth == 0)
        {
            if (_isRealConsoleOut)
            {
                _cachedWindowWidth = ReadWindowWidthUncached();
            }

            if (_canUseAnsiBuffer || !_useConsoleColor || !_isRealConsoleOut)
            {
                _batchBuffer ??= new StringBuilder(1024);
                _batchBuffer.Clear();
                _activeFg = null;
                _activeBg = null;
            }
            else
            {
                _winBatchSegments ??= new List<(string, ConsoleColor?, ConsoleColor?)>(64);
                _winBatchSegments.Clear();
            }
        }

        _batchDepth++;
        return new BatchScope(this);
    }

    internal int GetCachedOrCurrentWindowWidth() => _cachedWindowWidth ?? ReadWindowWidthUncached();

    private void EndBatch()
    {
        if (_batchDepth <= 0)
        {
            return;
        }

        _batchDepth--;
        if (_batchDepth > 0)
        {
            return;
        }

        try
        {
            if (_canUseAnsiBuffer || !_useConsoleColor || !_isRealConsoleOut)
            {
                if (_batchBuffer is { Length: > 0 } sb)
                {
                    if (_canUseAnsiBuffer && (_activeFg.HasValue || _activeBg.HasValue))
                    {
                        sb.Append("\x1b[0m");
                    }

                    _output.Write(sb.ToString());
                    sb.Clear();
                }

                _activeFg = null;
                _activeBg = null;
            }
            else if (_winBatchSegments is { Count: > 0 } segments)
            {
                FlushWindowsSegments(segments);
                segments.Clear();
            }
        }
        finally
        {
            _cachedWindowWidth = null;
        }
    }

    private void AppendBatched(string text, ConsoleColor? fg, ConsoleColor? bg)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (_canUseAnsiBuffer)
        {
            var sb = _batchBuffer ??= new StringBuilder(1024);
            AppendAnsiTransition(sb, fg, bg);
            sb.Append(text);
            return;
        }

        if (!_useConsoleColor || !_isRealConsoleOut)
        {
            (_batchBuffer ??= new StringBuilder(1024)).Append(text);
            return;
        }

        var list = _winBatchSegments ??= new List<(string, ConsoleColor?, ConsoleColor?)>(64);
        if (list.Count > 0 && list[^1].Fg == fg && list[^1].Bg == bg)
        {
            var prev = list[^1];
            list[^1] = (prev.Text + text, fg, bg);
        }
        else
        {
            list.Add((text, fg, bg));
        }
    }

    private void AppendAnsiTransition(StringBuilder sb, ConsoleColor? fg, ConsoleColor? bg)
    {
        if (_activeFg == fg && _activeBg == bg)
        {
            return;
        }

        if (!fg.HasValue && !bg.HasValue)
        {
            sb.Append("\x1b[0m");
            _activeFg = null;
            _activeBg = null;
            return;
        }

        var needReset = (_activeFg.HasValue && (!fg.HasValue || _activeFg != fg)) ||
                        (_activeBg.HasValue && (!bg.HasValue || _activeBg != bg));

        sb.Append("\x1b[");
        var hasCode = false;
        if (needReset)
        {
            sb.Append('0');
            hasCode = true;
        }

        if (fg.HasValue && (needReset || _activeFg != fg))
        {
            if (hasCode)
            {
                sb.Append(';');
            }

            sb.Append(GetAnsiForegroundCode(fg.Value));
            hasCode = true;
        }

        if (bg.HasValue && (needReset || _activeBg != bg))
        {
            if (hasCode)
            {
                sb.Append(';');
            }

            sb.Append(GetAnsiBackgroundCode(bg.Value));
        }

        sb.Append('m');
        _activeFg = fg;
        _activeBg = bg;
    }

    private void FlushWindowsSegments(List<(string Text, ConsoleColor? Fg, ConsoleColor? Bg)> segments)
    {
        try
        {
            var defaultFg = Console.ForegroundColor;
            var defaultBg = Console.BackgroundColor;
            var curFg = defaultFg;
            var curBg = defaultBg;
            try
            {
                foreach (var (text, fg, bg) in segments)
                {
                    var targetFg = fg ?? defaultFg;
                    var targetBg = bg ?? defaultBg;
                    if (curFg != targetFg)
                    {
                        Console.ForegroundColor = targetFg;
                        curFg = targetFg;
                    }

                    if (curBg != targetBg)
                    {
                        Console.BackgroundColor = targetBg;
                        curBg = targetBg;
                    }

                    _output.Write(text);
                }
            }
            finally
            {
                if (curFg != defaultFg)
                {
                    Console.ForegroundColor = defaultFg;
                }

                if (curBg != defaultBg)
                {
                    Console.BackgroundColor = defaultBg;
                }
            }
        }
        catch (IOException)
        {
            foreach (var (text, _, _) in segments)
            {
                _output.Write(text);
            }
        }
    }

    internal static int GetAnsiForegroundCode(ConsoleColor color) => color switch
    {
        ConsoleColor.Black => 30,
        ConsoleColor.DarkRed => 31,
        ConsoleColor.DarkGreen => 32,
        ConsoleColor.DarkYellow => 33,
        ConsoleColor.DarkBlue => 34,
        ConsoleColor.DarkMagenta => 35,
        ConsoleColor.DarkCyan => 36,
        ConsoleColor.Gray => 37,
        ConsoleColor.DarkGray => 90,
        ConsoleColor.Red => 91,
        ConsoleColor.Green => 92,
        ConsoleColor.Yellow => 93,
        ConsoleColor.Blue => 94,
        ConsoleColor.Magenta => 95,
        ConsoleColor.Cyan => 96,
        ConsoleColor.White => 97,
        _ => 37
    };

    internal static int GetAnsiBackgroundCode(ConsoleColor color) => color switch
    {
        ConsoleColor.Black => 40,
        ConsoleColor.DarkRed => 41,
        ConsoleColor.DarkGreen => 42,
        ConsoleColor.DarkYellow => 43,
        ConsoleColor.DarkBlue => 44,
        ConsoleColor.DarkMagenta => 45,
        ConsoleColor.DarkCyan => 46,
        ConsoleColor.Gray => 47,
        ConsoleColor.DarkGray => 100,
        ConsoleColor.Red => 101,
        ConsoleColor.Green => 102,
        ConsoleColor.Yellow => 103,
        ConsoleColor.Blue => 104,
        ConsoleColor.Magenta => 105,
        ConsoleColor.Cyan => 106,
        ConsoleColor.White => 107,
        _ => 40
    };

    private static int ReadWindowWidthUncached()
    {
        try
        {
            return Console.WindowWidth;
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or ArgumentOutOfRangeException)
        {
            return 0;
        }
    }

    private static bool DetectUnicodeSupport(bool isRealConsoleOut)
    {
        if (string.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (isRealConsoleOut)
        {
            try
            {
                return Console.OutputEncoding.CodePage == Encoding.UTF8.CodePage || !OperatingSystem.IsWindows();
            }
            catch (IOException)
            {
                return !OperatingSystem.IsWindows();
            }
        }

        return true;
    }

    private sealed class BatchScope(ConsoleColorWriter owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            owner.EndBatch();
        }
    }

    public static CliThemeStyle ResolveTheme(string? themeInput, CliThemeStyle fallback = CliThemeStyle.Agy)
    {
        if (string.IsNullOrWhiteSpace(themeInput))
        {
            return fallback;
        }

        return themeInput.Trim().ToLowerInvariant() switch
        {
            "1" or "agy" or "gemini" or "gemini-agy" or "default" => CliThemeStyle.Agy,
            "2" or "uv" or "astral" or "astral-uv" => CliThemeStyle.Uv,
            "3" or "kubectl" or "k8s" or "kube" => CliThemeStyle.Kubectl,
            _ => fallback
        };
    }

    public static string GetThemeCode(CliThemeStyle theme) => theme switch
    {
        CliThemeStyle.Uv => "uv",
        CliThemeStyle.Kubectl => "kubectl",
        _ => "agy"
    };

    public static string FormatThemeDisplay(CliThemeStyle theme) => theme switch
    {
        CliThemeStyle.Uv => "uv (Astral uv Style)",
        CliThemeStyle.Kubectl => "kubectl (Kubernetes CLI Style)",
        _ => "agy (Gemini Agy Style — Default)"
    };

    public void WriteLine()
    {
        if (_batchDepth > 0)
        {
            AppendBatched(Environment.NewLine, null, null);
            return;
        }

        _output.WriteLine();
    }

    public void WriteLine(string message)
    {
        if (_batchDepth > 0)
        {
            AppendBatched(message + Environment.NewLine, null, null);
            return;
        }

        _output.WriteLine(message);
    }

    public void Write(string message)
    {
        if (_batchDepth > 0)
        {
            AppendBatched(message, null, null);
            return;
        }

        _output.Write(message);
    }

    public void WriteColored(string message, ConsoleColor color)
    {
        if (_batchDepth > 0)
        {
            AppendBatched(message, _useConsoleColor ? color : null, null);
            return;
        }

        if (!_useConsoleColor)
        {
            _output.Write(message);
            return;
        }

        if (_canUseAnsiBuffer)
        {
            _output.Write($"\x1b[{GetAnsiForegroundCode(color)}m{message}\x1b[0m");
            return;
        }

        try
        {
            var previous = Console.ForegroundColor;
            Console.ForegroundColor = color;
            try
            {
                _output.Write(message);
            }
            finally
            {
                Console.ForegroundColor = previous;
            }
        }
        catch (IOException)
        {
            _output.Write(message);
        }
    }

    public void WriteLineColored(string message, ConsoleColor color)
    {
        if (_batchDepth > 0)
        {
            AppendBatched(message, _useConsoleColor ? color : null, null);
            AppendBatched(Environment.NewLine, null, null);
            return;
        }

        if (_canUseAnsiBuffer)
        {
            _output.Write($"\x1b[{GetAnsiForegroundCode(color)}m{message}\x1b[0m{Environment.NewLine}");
            return;
        }

        WriteColored(message, color);
        _output.WriteLine();
    }

    public void WriteHighlighted(string message, ConsoleColor foreground, ConsoleColor background)
    {
        if (_batchDepth > 0)
        {
            AppendBatched(
                message,
                _useConsoleColor ? foreground : null,
                _useConsoleColor ? background : null);
            return;
        }

        if (!_useConsoleColor)
        {
            _output.Write(message);
            return;
        }

        if (_canUseAnsiBuffer)
        {
            _output.Write($"\x1b[{GetAnsiForegroundCode(foreground)};{GetAnsiBackgroundCode(background)}m{message}\x1b[0m");
            return;
        }

        try
        {
            var previousFg = Console.ForegroundColor;
            var previousBg = Console.BackgroundColor;
            Console.ForegroundColor = foreground;
            Console.BackgroundColor = background;
            try
            {
                _output.Write(message);
            }
            finally
            {
                Console.ForegroundColor = previousFg;
                Console.BackgroundColor = previousBg;
            }
        }
        catch (IOException)
        {
            _output.Write(message);
        }
    }

    public void WriteSelectableMenuRow(
        HighlightedMenuOption option,
        bool isCursorHighlighted,
        int minRowWidth = 0,
        int maxRowWidth = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(option);
        using var _ = BeginBatch();

        var prefix = isCursorHighlighted ? "❯ " : "  ";
        var keyPart = $"[{option.Key}] ";
        var labelPart = option.Label;
        var hasBadge = !string.IsNullOrWhiteSpace(option.BadgeText);
        var badgeBody = hasBadge ? $"[{option.BadgeText}]" : string.Empty;
        var badgePart = hasBadge ? $" {badgeBody}" : string.Empty;
        var descPart = string.IsNullOrWhiteSpace(option.Description) ? string.Empty : $" — {option.Description}";

        var baseLen = prefix.Length + keyPart.Length + labelPart.Length + badgePart.Length;
        if (maxRowWidth < int.MaxValue && baseLen > maxRowWidth)
        {
            var availableLabel = Math.Max(4, maxRowWidth - prefix.Length - keyPart.Length - badgePart.Length - 1);
            if (labelPart.Length > availableLabel)
            {
                labelPart = labelPart[..availableLabel] + "…";
            }

            baseLen = prefix.Length + keyPart.Length + labelPart.Length + badgePart.Length;
        }

        if (maxRowWidth < int.MaxValue && !string.IsNullOrEmpty(descPart) && baseLen + descPart.Length > maxRowWidth)
        {
            var availableDesc = maxRowWidth - baseLen;
            descPart = availableDesc >= 8
                ? descPart[..(availableDesc - 1)] + "…"
                : string.Empty;
        }

        var renderedLen = baseLen + descPart.Length;
        var trailingPad = minRowWidth > renderedLen
            ? new string(' ', minRowWidth - renderedLen)
            : string.Empty;

        var (defaultBadgeFg, defaultBadgeBg) = GetValueBadgeColors();
        var badgeFg = option.BadgeForeground ?? defaultBadgeFg;
        var badgeBg = option.BadgeBackground ?? defaultBadgeBg;

        if (isCursorHighlighted)
        {
            var (hlFg, hlBg) = GetHighlightColors();
            WriteHighlighted($"{prefix}{keyPart}{labelPart}", hlFg, hlBg);
            if (hasBadge)
            {
                WriteHighlighted(" ", hlFg, hlBg);
                WriteHighlighted(badgeBody, badgeFg, badgeBg);
            }

            if (!string.IsNullOrEmpty(descPart) || !string.IsNullOrEmpty(trailingPad))
            {
                WriteHighlighted($"{descPart}{trailingPad}", hlFg, hlBg);
            }

            WriteLine();
            return;
        }

        WriteColored(prefix, ConsoleColor.DarkGray);
        WriteColored(keyPart, GetOptionKeyColor());
        WriteColored(labelPart, option.IsSelectedValue ? GetHeaderColor() : ConsoleColor.White);
        if (hasBadge)
        {
            Write(" ");
            WriteHighlighted(badgeBody, badgeFg, badgeBg);
        }

        if (!string.IsNullOrEmpty(descPart))
        {
            WriteColored(descPart, option.IsSelectedValue ? GetSubHeaderColor() : ConsoleColor.DarkGray);
        }

        if (!string.IsNullOrEmpty(trailingPad))
        {
            Write(trailingPad);
        }

        WriteLine();
    }

    public void WriteHeader(string title) => WriteLineColored(title, GetHeaderColor());

    public void WriteSubHeader(string title) => WriteLineColored(title, GetSubHeaderColor());

    public void WriteSuccess(string message) => WriteLineColored(message, ConsoleColor.Green);

    public void WriteWarning(string message) => WriteLineColored(message, ConsoleColor.Yellow);

    public void WriteError(string message) => WriteLineColored(message, ConsoleColor.Red);

    public void WriteMuted(string message) => WriteLineColored(message, ConsoleColor.DarkGray);

    public int ResolveRuleWidth(int preferredWidth = 76, int minWidth = 56, int maxWidth = 104)
    {
        var width = preferredWidth;
        var effectiveMin = minWidth;
        var effectiveMax = maxWidth;
        if (_isRealConsoleOut)
        {
            var windowWidth = GetCachedOrCurrentWindowWidth();
            if (windowWidth > 20)
            {
                var maxFit = Math.Max(20, windowWidth - 2);
                width = Math.Max(preferredWidth, maxFit);
                effectiveMin = Math.Min(minWidth, maxFit);
                effectiveMax = Math.Min(maxWidth, maxFit);
            }
        }

        return Math.Clamp(width, effectiveMin, Math.Max(effectiveMin, effectiveMax));
    }

    public bool SupportsUnicodeRules(bool? preferUnicode = null) =>
        preferUnicode ?? _defaultSupportsUnicode;

    public string CreateHorizontalRule(int width = 0, bool? preferUnicode = null)
    {
        var effectiveWidth = width > 0 ? width : ResolveRuleWidth();
        var ruleChar = SupportsUnicodeRules(preferUnicode) ? '─' : '-';
        return new string(ruleChar, effectiveWidth);
    }

    public void WriteHorizontalRule(int width = 0, ConsoleColor? color = null, bool? preferUnicode = null) =>
        WriteLineColored(CreateHorizontalRule(width, preferUnicode), color ?? GetRuleColor());

    public void WriteEmphasizedSection(string title, Action? writeBody = null, int width = 0, bool? preferUnicode = null)
    {
        using var _ = BeginBatch();
        var effectiveWidth = width > 0 ? width : ResolveRuleWidth(Math.Max(76, title.Length + 4));
        WriteHorizontalRule(effectiveWidth, preferUnicode: preferUnicode);
        WriteHeader(title);
        writeBody?.Invoke();
        WriteHorizontalRule(effectiveWidth, preferUnicode: preferUnicode);
    }

    public void WriteEmphasizedBlock(string title, IEnumerable<string> lines, int width = 0, bool? preferUnicode = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        WriteEmphasizedSection(
            title,
            () =>
            {
                foreach (var line in lines)
                {
                    WriteMuted($"  {line}");
                }
            },
            width,
            preferUnicode);
    }

    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Re-indents JSON text for human review. Invalid JSON is returned unchanged (trimmed)
    /// so previews never fail just because a file is malformed.
    /// </summary>
    public static string FormatPrettyJson(string jsonText)
    {
        if (string.IsNullOrWhiteSpace(jsonText))
        {
            return string.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(jsonText);
            return JsonSerializer.Serialize(document.RootElement, PrettyJsonOptions);
        }
        catch (JsonException)
        {
            return jsonText.TrimEnd();
        }
    }

    /// <summary>
    /// Splits formatted JSON into colored segments. Concatenating every segment's text
    /// reproduces the input exactly, so redirected output stays byte-identical.
    /// </summary>
    internal static IReadOnlyList<(string Text, ConsoleColor? Color)> TokenizeJsonForColor(
        string formattedJson,
        ConsoleColor keyColor)
    {
        var tokens = new List<(string Text, ConsoleColor? Color)>();
        var text = formattedJson ?? string.Empty;
        var index = 0;
        while (index < text.Length)
        {
            var current = text[index];
            var start = index;
            if (char.IsWhiteSpace(current))
            {
                while (index < text.Length && char.IsWhiteSpace(text[index]))
                {
                    index++;
                }

                tokens.Add((text[start..index], null));
            }
            else if (current is '{' or '}' or '[' or ']' or ':' or ',')
            {
                index++;
                tokens.Add((text[start..index], ConsoleColor.DarkGray));
            }
            else if (current == '"')
            {
                index++;
                while (index < text.Length && text[index] != '"')
                {
                    index += text[index] == '\\' ? 2 : 1;
                }

                index = Math.Min(index + 1, text.Length);
                var lookahead = index;
                while (lookahead < text.Length && text[lookahead] is ' ' or '\t')
                {
                    lookahead++;
                }

                var isKey = lookahead < text.Length && text[lookahead] == ':';
                tokens.Add((text[start..index], isKey ? keyColor : ConsoleColor.Green));
            }
            else
            {
                while (index < text.Length
                       && !char.IsWhiteSpace(text[index])
                       && text[index] is not ('{' or '}' or '[' or ']' or ':' or ',' or '"'))
                {
                    index++;
                }

                var literal = text[start..index];
                ConsoleColor color = literal switch
                {
                    "true" => ConsoleColor.Green,
                    "false" => ConsoleColor.Yellow,
                    "null" => ConsoleColor.DarkGray,
                    _ when char.IsDigit(literal[0]) || literal[0] == '-' => ConsoleColor.Magenta,
                    _ => ConsoleColor.White
                };
                tokens.Add((literal, color));
            }
        }

        return tokens;
    }

    /// <summary>
    /// Writes indented JSON with syntax colors (keys, strings, booleans, numbers, nulls).
    /// Degrades to plain formatted JSON when output is redirected or colors are disabled.
    /// </summary>
    public void WritePrettyJson(string jsonText)
    {
        var formatted = FormatPrettyJson(jsonText);
        using var _ = BeginBatch();
        foreach (var (segment, segmentColor) in TokenizeJsonForColor(formatted, GetSubHeaderColor()))
        {
            if (segmentColor is { } tokenColor)
            {
                WriteColored(segment, tokenColor);
            }
            else
            {
                Write(segment);
            }
        }

        WriteLine();
    }

    public void WriteMenuOption(string key, string label, string? description = null)
    {
        using var _ = BeginBatch();
        WriteColored($"  [{key}] ", GetOptionKeyColor());
        WriteColored(label, ConsoleColor.White);
        if (!string.IsNullOrWhiteSpace(description))
        {
            WriteColored($" — {description}", ConsoleColor.DarkGray);
        }

        WriteLine();
    }

    public void WriteMenuOptionWithSlash(
        string key,
        string label,
        string? description,
        string slashCommand,
        int labelWidth = 22,
        int descWidth = 36)
    {
        using var _ = BeginBatch();
        WriteColored($"  [{key}] ", GetOptionKeyColor());
        WriteColored(label.PadRight(labelWidth), ConsoleColor.White);
        if (!string.IsNullOrWhiteSpace(description))
        {
            WriteColored($"— {description}".PadRight(descWidth), ConsoleColor.DarkGray);
        }
        else
        {
            WriteColored(string.Empty.PadRight(descWidth), ConsoleColor.DarkGray);
        }

        WriteColored($" ({slashCommand})", GetSubHeaderColor());
        WriteLine();
    }

    public ConsoleColor GetHeaderColor() => Theme switch
    {
        CliThemeStyle.Uv => ConsoleColor.Magenta,
        CliThemeStyle.Kubectl => ConsoleColor.Blue,
        _ => ConsoleColor.Cyan
    };

    public ConsoleColor GetSubHeaderColor() => Theme switch
    {
        CliThemeStyle.Uv => ConsoleColor.Cyan,
        CliThemeStyle.Kubectl => ConsoleColor.DarkCyan,
        _ => ConsoleColor.Blue
    };

    public ConsoleColor GetRuleColor() => Theme switch
    {
        CliThemeStyle.Uv => ConsoleColor.DarkMagenta,
        CliThemeStyle.Kubectl => ConsoleColor.DarkGray,
        _ => ConsoleColor.DarkCyan
    };

    public ConsoleColor GetOptionKeyColor() => Theme switch
    {
        CliThemeStyle.Uv => ConsoleColor.Green,
        CliThemeStyle.Kubectl => ConsoleColor.Cyan,
        _ => ConsoleColor.Yellow
    };

    public (ConsoleColor Foreground, ConsoleColor Background) GetHighlightColors() => Theme switch
    {
        CliThemeStyle.Uv => (ConsoleColor.Black, ConsoleColor.Green),
        CliThemeStyle.Kubectl => (ConsoleColor.White, ConsoleColor.DarkCyan),
        _ => (ConsoleColor.Black, ConsoleColor.Cyan)
    };

    public (ConsoleColor Foreground, ConsoleColor Background) GetValueBadgeColors() => Theme switch
    {
        CliThemeStyle.Uv => (ConsoleColor.Black, ConsoleColor.Cyan),
        _ => (ConsoleColor.Black, ConsoleColor.Yellow)
    };

    public static (ConsoleColor Foreground, ConsoleColor Background) GetToggleBadgeColors(bool isEnabled) =>
        isEnabled
            ? (ConsoleColor.Black, ConsoleColor.Green)
            : (ConsoleColor.White, ConsoleColor.DarkRed);
}
