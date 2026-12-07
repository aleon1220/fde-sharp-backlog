using System.Text;
using System.Text.RegularExpressions;

namespace SmartBacklogAssistant.Services;

/// <summary>
/// Result of stripping terminal escape sequences and unsafe control characters from untrusted text.
/// </summary>
/// <param name="Text">Sanitized text (tabs, line feeds and carriage returns preserved).</param>
/// <param name="RemovedCount">Number of escape sequences and individual control characters removed.</param>
public sealed record SanitizedText(string Text, int RemovedCount)
{
    public bool WasModified => RemovedCount > 0;
}

/// <summary>
/// Strips ANSI/VT escape sequences (CSI, OSC, DCS/PM/APC strings, two-byte ESC sequences),
/// C0/C1 control characters, DEL, and Unicode bidirectional override/isolate controls
/// ("Trojan Source") from untrusted discovery inputs (#45), so downstream terminal rendering
/// (<see cref="MarkdownOutcomeRenderer"/>, REPL output) cannot be hijacked by injected escapes.
/// </summary>
public static partial class InputSanitizer
{
    /// <summary>
    /// Removes terminal escape sequences and unsafe control characters, preserving <c>\t</c>, <c>\n</c> and <c>\r</c>.
    /// </summary>
    public static SanitizedText StripUnsafeControlCharacters(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return new SanitizedText(string.Empty, 0);
        }

        var removed = 0;
        var withoutSequences = EscapeSequenceRegex().Replace(text, _ =>
        {
            removed++;
            return string.Empty;
        });

        StringBuilder? builder = null;
        for (var i = 0; i < withoutSequences.Length; i++)
        {
            var ch = withoutSequences[i];
            if (IsUnsafeControlCharacter(ch))
            {
                builder ??= new StringBuilder(withoutSequences, 0, i, withoutSequences.Length);
                removed++;
                continue;
            }

            builder?.Append(ch);
        }

        return new SanitizedText(builder?.ToString() ?? withoutSequences, removed);
    }

    /// <summary>
    /// Returns <see langword="true"/> for C0 controls (except tab, LF, CR), DEL, C1 controls,
    /// and Unicode bidirectional embedding/override/isolate controls.
    /// </summary>
    public static bool IsUnsafeControlCharacter(char ch) =>
        ch switch
        {
            '\t' or '\n' or '\r' => false,
            < '\u0020' => true,
            '\u007F' => true,
            >= '\u0080' and <= '\u009F' => true,
            >= '\u202A' and <= '\u202E' => true,
            >= '\u2066' and <= '\u2069' => true,
            _ => false
        };

    // Ordered alternation:
    //  1. OSC / DCS / SOS / PM / APC strings: ESC ] | ESC P | ESC X | ESC ^ | ESC _ ... terminated by BEL or ST (ESC \), or unterminated to end.
    //  2. CSI: ESC [ params intermediates final  (also 8-bit CSI U+009B).
    //  3. Two-byte / nF escape sequences: ESC [intermediates] final.
    [GeneratedRegex(
        @"(?:\x1B[\]PX^_]|[\u0090\u0098\u009D\u009E\u009F])[^\x07\x1B\u009C]*(?:\x07|\x1B\\|\u009C)?" +
        @"|(?:\x1B\[|\u009B)[0-?]*[ -/]*[@-~]" +
        @"|\x1B[ -/]*[0-~]",
        RegexOptions.CultureInvariant)]
    private static partial Regex EscapeSequenceRegex();
}
