using System.Text.RegularExpressions;

namespace People.Core.Engine;

/// <summary>
/// WhatsApp's formatting marks, taken off where a line of text shows without them, such as the chat
/// list's preview (C3c retest, 2026-12-23): *bold*, _italic_, ~strikethrough~, `code` and ```monospace```.
/// A mark counts only as the phone counts it: the opening one at a word's start with no space after
/// it, the closing one at a word's end with no space before it, on one line; "2*3*4" and
/// "file_name_here" stay as they are.
/// </summary>
public static partial class MessageMarks
{
    /// <summary>Nested marks ("*_both_*") come off one pair at a time.</summary>
    private const int MostPasses = 3;

    public static string? Strip(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOfAny(['*', '_', '~', '`']) < 0) return text;
        var plain = Monospace().Replace(text, "$1");
        plain = Code().Replace(plain, "$1");
        for (var pass = 0; pass < MostPasses; pass++)
        {
            var next = Inline().Replace(plain, "$2");
            if (next == plain) break;
            plain = next;
        }
        return plain;
    }

    [GeneratedRegex(@"```(.+?)```", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Monospace();

    [GeneratedRegex(@"(?<![\p{L}\p{N}`])`(?=\S)([^`\r\n]+?)(?<=\S)`(?![\p{L}\p{N}`])", RegexOptions.CultureInvariant)]
    private static partial Regex Code();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])([*_~])(?=\S)([^\r\n]+?)(?<=\S)\1(?![\p{L}\p{N}])", RegexOptions.CultureInvariant)]
    private static partial Regex Inline();
}