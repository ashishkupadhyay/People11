namespace People.Core.Engine;

/// <summary>What a piece of a message's words is (plan-09 C4 item 5).</summary>
public enum SpanTargetKind
{
    /// <summary>"@" and a person: their name shows, and it opens their chat when there is one.</summary>
    Mention,
    /// <summary>"@all", when the message mentions everyone: it only shows highlighted.</summary>
    Everyone,
    /// <summary>A phone number: "Chat with" when the core has a chat with it, and Copy.</summary>
    Number,
}

/// <summary>A mention or a phone number in a message's words.</summary>
/// <param name="Digits">A mention's or a number's digits, as written.</param>
/// <param name="Chat">The chat it opens; null when there is none here.</param>
/// <param name="Highlighted">
/// Someone else's message mentions the user or "@all": shown on a highlight, as the phone does (C5, UX-CHAT-76).
/// </param>
public sealed record SpanTarget(SpanTargetKind Kind, string Digits, long? Chat, bool Highlighted = false);

/// <summary>A mentioned person's name as a bubble shows it, and their chat with the user.</summary>
/// <param name="Me">The user: their own name shows, not "You" (C5 test).</param>
public sealed record MentionName(string Name, long? Chat, bool Me = false);

/// <summary>
/// What the core knows about a message's mentions and numbers (plan-09 C4 item 5), and the rules that
/// find them in its words. They are the core's rules in
/// <c>native\whatsapp-bridge\src\engine\query\mentions.rs</c>; keep the two in step. A mention is an
/// "@" not inside a word and 5 to 20 digits (a number's or a LID's, as WhatsApp writes it); only one the
/// core knows becomes a name. A number starts with "+" or a digit that nothing joins to a word, a link
/// or an amount, has 7 to 15 digits with one space or hyphen at most between them, and ends before
/// anything but a letter or a digit; dates written with hyphens aren't numbers. Only the store is
/// asked about a number, never WhatsApp (plan C4 decision 4, SEC-PRIV-02).
/// </summary>
/// <param name="incoming">Someone else's message: its mentions of the user and "@all" are highlighted.</param>
public sealed class MessageWords(IReadOnlyDictionary<string, MentionName> mentions, bool everyone, IReadOnlyDictionary<string, long> numbers, bool incoming = false)
{
    private static readonly IReadOnlyDictionary<string, MentionName> NoMentions = new Dictionary<string, MentionName>();
    private static readonly IReadOnlyDictionary<string, long> NoNumbers = new Dictionary<string, long>();

    /// <summary>Nothing known: numbers are still found, to copy.</summary>
    public static readonly MessageWords None = new(NoMentions, false, NoNumbers);

    private const int MentionLeast = 5;
    private const int MentionMost = 20;
    private const int NumberLeast = 7;
    private const int NumberMost = 15;
    private const string NotBefore = "@/:=#.+_-&?%~,";

    public static MessageWords Of(IReadOnlyDictionary<string, MentionName>? mentions, bool everyone, IReadOnlyDictionary<string, long>? numbers, bool incoming = false) =>
        mentions is null && !everyone && numbers is null ? None : new(mentions ?? NoMentions, everyone, numbers ?? NoNumbers, incoming);

    /// <summary>
    /// A row's: its mentions by the names a bubble gives senders, the user by their own name as the phone
    /// shows it (C5 test; "You" only when no name is known), "@all" when its details say so.
    /// </summary>
    public static MessageWords Of(MessageRow row, Func<string, string> text)
    {
        var mentions = row.Mentioned?.ToDictionary(pair => pair.Key, pair => MentionOf(pair.Value, text));
        var everyone = row.Details is { ValueKind: System.Text.Json.JsonValueKind.Object } details
            && details.TryGetProperty("everyone", out var all) && all.ValueKind == System.Text.Json.JsonValueKind.True;
        return Of(mentions, everyone, row.Numbers, !row.Sender.IsMe);
    }

    /// <summary>A row's mentions by their digits, with the names its bubble gives them: for words outside the bubble (a quote, Copy).</summary>
    public static IReadOnlyDictionary<string, string?>? Names(MessageRow row, Func<string, string> text) =>
        row.Mentioned?.ToDictionary(pair => pair.Key, pair => (string?)MentionOf(pair.Value, text).Name);

    /// <summary><paramref name="words"/> with the row's mentions as names: "@Ana", not "@" and digits.</summary>
    public static string? Named(MessageRow row, string? words, Func<string, string> text) => ChatRowText.Named(words, Names(row, text));

    private static MentionName MentionOf(MentionRow mentioned, Func<string, string> text) => mentioned.Person.IsMe
        ? new(ChatRowText.PlainName(mentioned.Person) ?? text(ChatRowText.You), null, Me: true)
        : new(MessageText.SenderName(mentioned.Person, text), mentioned.Chat);

    /// <summary>Enough digits for a number: only then is it worth looking.</summary>
    public static bool MayHaveNumber(string text)
    {
        var digits = 0;
        foreach (var character in text)
        {
            if (char.IsAsciiDigit(character) && ++digits >= NumberLeast) return true;
        }
        return false;
    }

    /// <summary>A piece found in words: where it starts, how long it is there, and what it shows.</summary>
    public readonly record struct Found(int Start, int Length, MessageSpan Span);

    /// <summary>The mentions, "@all" and numbers in <paramref name="text"/>, in order.</summary>
    public IEnumerable<Found> Find(string text)
    {
        var at = 0;
        while (at < text.Length)
        {
            var joined = at > 0 && char.IsLetterOrDigit(text[at - 1]);
            if (text[at] == '@' && !joined)
            {
                if (Mention(text, at) is { } mention)
                {
                    yield return mention;
                    at += mention.Length;
                    continue;
                }
            }
            else if (char.IsAsciiDigit(text[at]) || text[at] == '+' && at + 1 < text.Length && char.IsAsciiDigit(text[at + 1]))
            {
                var end = NumberEnd(text, at, out var found);
                if (found is { } number && !joined && !(at > 0 && NotBefore.Contains(text[at - 1])))
                {
                    yield return new(at, end - at, new(text[at..end], Target: new(SpanTargetKind.Number, number, numbers.TryGetValue(number, out var chat) ? chat : null)));
                }
                at = Math.Max(end, at + 1);
                continue;
            }
            at++;
        }
    }

    private Found? Mention(string text, int at)
    {
        var end = at + 1;
        while (end < text.Length && char.IsAsciiDigit(text[end])) end++;
        var length = end - at - 1;
        var after = end < text.Length && char.IsLetterOrDigit(text[end]);
        if (length is >= MentionLeast and <= MentionMost && !after && mentions.TryGetValue(text[(at + 1)..end], out var name))
        {
            return new(at, end - at, new("@" + name.Name, Target: new(SpanTargetKind.Mention, text[(at + 1)..end], name.Chat, incoming && name.Me)));
        }
        if (everyone && length == 0 && string.CompareOrdinal(text, at + 1, "all", 0, 3) == 0
            && (at + 4 >= text.Length || !char.IsLetterOrDigit(text[at + 4])))
        {
            return new(at, 4, new(text.Substring(at, 4), Target: new(SpanTargetKind.Everyone, string.Empty, null, incoming)));
        }
        return null;
    }

    /// <summary>Where a run of digits that starts at <paramref name="at"/> ends; its digits when it is a number.</summary>
    private static int NumberEnd(string text, int at, out string? number)
    {
        var plus = text[at] == '+';
        var end = plus ? at + 1 : at;
        var groups = new List<int> { 0 };
        var hyphens = false;
        while (end < text.Length)
        {
            var character = text[end];
            if (char.IsAsciiDigit(character))
            {
                groups[^1]++;
                end++;
            }
            else if (character is ' ' or '-' && end + 1 < text.Length && char.IsAsciiDigit(text[end + 1]))
            {
                hyphens |= character == '-';
                groups.Add(0);
                end++;
            }
            else
            {
                break;
            }
        }
        var digits = groups.Sum();
        var date = hyphens && !plus && groups is [4, 2, 2] or [2, 2, 4];
        var after = end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '@');
        number = !date && !after && digits is >= NumberLeast and <= NumberMost
            ? string.Concat(text.AsSpan(at, end - at).ToArray().Where(char.IsAsciiDigit))
            : null;
        return end;
    }
}
