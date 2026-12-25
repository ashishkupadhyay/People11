using System.Text.RegularExpressions;

namespace People.Core.Engine;

/// <summary>How a piece of a message's words looks (UX-CHAT-67).</summary>
[Flags]
public enum SpanStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Strike = 4,
    /// <summary>`code` and ```monospace```: a fixed-width font, and nothing inside is read as a mark or a link.</summary>
    Mono = 8,
}

/// <summary>
/// A piece of a message's words: its text, its look, the web page it opens if it is a link, and the
/// mention or phone number it is (<see cref="MessageWords"/>).
/// </summary>
public sealed record MessageSpan(string Text, SpanStyle Style = SpanStyle.None, Uri? Link = null, SpanTarget? Target = null);

/// <summary>
/// A message's words in pieces, with WhatsApp's formatting as the phone shows it (plan-09 C4 item 5):
/// *bold*, _italic_, ~strikethrough~, `code` and ```monospace``` lose their marks and change the look.
/// A mark counts only where <see cref="MessageMarks"/> counts it, so "2*3*4" stays as it is. Web links
/// (<c>http</c> and <c>https</c> only) are found first and are pieces of their own, so an underscore in
/// one isn't a mark; a link's trailing full stop, comma or closing bracket isn't part of it.
/// </summary>
public static partial class MessageSpans
{
    /// <summary>Marks inside marks ("*_both_*") go this deep; deeper ones stay as they are.</summary>
    private const int MostDepth = 3;

    /// <summary>Longer words show as they are: reading them would cost more than it gives.</summary>
    private const int MostLength = 16 * 1024;

    public static IReadOnlyList<MessageSpan> Of(string? text, MessageWords? words = null)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<MessageSpan>();
        if (text.Length > MostLength
            || (text.IndexOfAny(['*', '_', '~', '`', '@']) < 0 && !text.Contains("http", StringComparison.OrdinalIgnoreCase) && !MessageWords.MayHaveNumber(text)))
        {
            return new[] { new MessageSpan(text) };
        }
        words ??= MessageWords.None;
        var spans = new List<MessageSpan>();
        var at = 0;
        foreach (Match block in Monospace().Matches(text))
        {
            Code(spans, text[at..block.Index], words);
            spans.Add(new(block.Groups[1].Value, SpanStyle.Mono));
            at = block.Index + block.Length;
        }
        Code(spans, text[at..], words);
        return spans;
    }

    /// <summary>Only words: one piece, plain, without a link. A <c>TextBlock</c> shows them (PERF-LIST-04).</summary>
    public static bool IsPlain(IReadOnlyList<MessageSpan> spans) =>
        spans.Count <= 1 && (spans.Count == 0 || spans[0] is { Style: SpanStyle.None, Link: null, Target: null });

    private static void Code(List<MessageSpan> spans, string text, MessageWords words)
    {
        var at = 0;
        foreach (Match code in CodeMark().Matches(text))
        {
            Links(spans, text[at..code.Index], words);
            spans.Add(new(code.Groups[1].Value, SpanStyle.Mono));
            at = code.Index + code.Length;
        }
        Links(spans, text[at..], words);
    }

    private static void Links(List<MessageSpan> spans, string text, MessageWords words)
    {
        if (text.Length == 0) return;
        var at = 0;
        foreach (Match link in Url().Matches(text))
        {
            var value = link.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '"', '\'');
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) continue;
            Targets(spans, text[at..link.Index], words);
            spans.Add(new(value, SpanStyle.None, uri));
            at = link.Index + value.Length;
        }
        Targets(spans, text[at..], words);
    }

    /// <summary>Mentions, "@all" and phone numbers are pieces of their own; the words between them can have marks.</summary>
    private static void Targets(List<MessageSpan> spans, string text, MessageWords words)
    {
        var at = 0;
        foreach (var found in words.Find(text))
        {
            Marked(spans, text[at..found.Start], SpanStyle.None, 0);
            spans.Add(found.Span);
            at = found.Start + found.Length;
        }
        Marked(spans, text[at..], SpanStyle.None, 0);
    }

    private static void Marked(List<MessageSpan> spans, string text, SpanStyle style, int depth)
    {
        if (text.Length == 0) return;
        if (depth >= MostDepth)
        {
            Add(spans, text, style);
            return;
        }
        var at = 0;
        foreach (Match mark in Inline().Matches(text))
        {
            Add(spans, text[at..mark.Index], style);
            var added = mark.Groups[1].Value[0] switch
            {
                '*' => SpanStyle.Bold,
                '_' => SpanStyle.Italic,
                _ => SpanStyle.Strike,
            };
            Marked(spans, mark.Groups[2].Value, style | added, depth + 1);
            at = mark.Index + mark.Length;
        }
        Add(spans, text[at..], style);
    }

    /// <summary>Joins a plain piece to the one before it when they look the same.</summary>
    private static void Add(List<MessageSpan> spans, string text, SpanStyle style)
    {
        if (text.Length == 0) return;
        if (spans.Count > 0 && spans[^1] is { Link: null, Target: null } last && last.Style == style)
        {
            spans[^1] = last with { Text = last.Text + text };
            return;
        }
        spans.Add(new(text, style));
    }

    [GeneratedRegex(@"```(.+?)```", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Monospace();

    [GeneratedRegex(@"(?<![\p{L}\p{N}`])`(?=\S)([^`\r\n]+?)(?<=\S)`(?![\p{L}\p{N}`])", RegexOptions.CultureInvariant)]
    private static partial Regex CodeMark();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])([*_~])(?=\S)([^\r\n]+?)(?<=\S)\1(?![\p{L}\p{N}])", RegexOptions.CultureInvariant)]
    private static partial Regex Inline();

    [GeneratedRegex(@"https?://[^\s<>""]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Url();
}
