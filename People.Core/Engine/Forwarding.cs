namespace People.Core.Engine;

/// <summary>
/// Forwarding one message (plan-09 D5c, UX-CHAT-42, F-MSG-07), as the phone does: which messages can
/// go, to how many chats, which chats the picker lists, and what the conversation bar says after. The
/// core checks the same again (<c>engine/forward.rs</c>); these keep the menu and the dialog from
/// offering what it would refuse.
/// </summary>
public static class Forwarding
{
    /// <summary>The most chats one forward goes to: WhatsApp Web's limit (Ashish checked, 2026-12-15).</summary>
    public const int MostChats = 5;

    /// <summary>From this many forwards on a message is "Forwarded many times" and goes to one chat at a time.</summary>
    public const long ManyTimes = MessageText.ManyTimes;

    public const string Title = "EngineForwardTitle";
    public const string ForwardButton = "EngineForwardButton";
    public const string CancelButton = "EngineForwardCancel";
    public const string Search = "EngineForwardSearch";
    public const string TooMany = "EngineForwardTooMany";
    public const string OnlyOne = "EngineForwardOnlyOne";
    public const string NoMatch = "EngineForwardNoMatch";
    public const string Failed = "EngineForwardFailed";
    public const string SomeFailed = "EngineForwardSomeFailed";
    public const string Frequent = "EngineForwardFrequent";
    public const string Recent = "EngineForwardRecent";
    public const string Selected = "EngineForwardSelected";

    /// <summary>
    /// The picker's two lists, as on the phone (fix 5): "Frequently contacted", the chats in
    /// <paramref name="frequent"/> in its order (most written to first) among those listed, then
    /// "Recent chats", the rest in their order (pinned, then newest). A chat is in one of them only.
    /// A search filters both the same way, so the lists keep their places.
    /// </summary>
    public static (IReadOnlyList<T> Frequent, IReadOnlyList<T> Recent) Sections<T>(IReadOnlyList<T> chats, IReadOnlyList<long> frequent, Func<T, long> id)
    {
        var listed = chats.ToDictionary(id);
        var first = frequent.Distinct().Where(listed.ContainsKey).Select(chat => listed[chat]).ToList();
        var taken = first.Select(id).ToHashSet();
        return (first, chats.Where(chat => !taken.Contains(id(chat))).ToList());
    }

    /// <summary>
    /// A message the phone forwards and this core can send: a text or a photo, video, GIF, audio, voice
    /// note or document, not deleted, and the user's own only once it went. View-once messages,
    /// notices, and ones waiting for their copy never go; stickers, round videos, places, contacts and
    /// polls wait for this core to send them.
    /// </summary>
    public static bool CanForward(MessageRow row) =>
        row is { Revoked: false, SendError: null }
        && !row.IsDeleting
        && (!row.IsMine || row.Ack > MessageAck.Pending)
        && row.Kind switch
        {
            MessageKind.Text => !string.IsNullOrWhiteSpace(row.Text),
            MessageKind.Image or MessageKind.Video or MessageKind.Gif or MessageKind.Audio or MessageKind.Voice or MessageKind.Document =>
                row.Media is { State: not (MediaState.Expired or MediaState.Unreadable) },
            _ => false,
        };

    /// <summary>
    /// What the bar says when a file couldn't be downloaded to go up again (e4): "This photo is no
    /// longer available, so it can't be forwarded", and the same for a video or any other file.
    /// </summary>
    public static string Gone(MessageKind kind) => kind switch
    {
        MessageKind.Image => "EngineForwardGonePhoto",
        MessageKind.Video or MessageKind.Gif => "EngineForwardGoneVideo",
        _ => "EngineForwardGoneFile",
    };

    /// <summary>How many chats it may go to at once: one for a message forwarded many times, as on the phone.</summary>
    public static int MostChatsFor(MessageRow row) => row.Forwarded >= ManyTimes ? 1 : MostChats;

    /// <summary>A chat the user can write in, so the picker lists it.</summary>
    public static bool IsTarget(ChatRow row) => row.Writing == ChatWriting.Yes && row.Kind != ChatKind.Broadcast;

    /// <summary>Whether <paramref name="row"/>, shown as <paramref name="title"/>, matches what the user typed: a name, or digits of a number.</summary>
    public static bool Matches(ChatRow row, string title, string query)
    {
        var words = query.Trim();
        if (words.Length == 0) return true;
        if (title.Contains(words, StringComparison.CurrentCultureIgnoreCase)) return true;
        if (row.Person?.Name is { } name && name.Contains(words, StringComparison.CurrentCultureIgnoreCase)) return true;
        // A number as people type it: digits with spaces, +, - or brackets, at least three digits.
        if (!words.All(c => char.IsAsciiDigit(c) || c is ' ' or '+' or '-' or '(' or ')')) return false;
        var digits = new string(words.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length < 3) return false;
        // A number's digits, without the server; a hidden number (LID) never matches.
        var number = row.Person?.Jid is { } jid && jid.EndsWith("@s.whatsapp.net", StringComparison.Ordinal) ? jid[..jid.IndexOf('@')] : null;
        return number?.Contains(digits, StringComparison.Ordinal) == true;
    }

    /// <summary>
    /// What the conversation bar says once it was stored (UX-CHAT-42): "Forwarded to Ana" or "Forwarded
    /// to 3 chats". Null when the only chat it went to is the open one: the bubble shows it there.
    /// </summary>
    public static string? Notice(IReadOnlyList<(long Chat, string Title)> sent, long openChat, Func<string, string> text)
    {
        if (sent.Count == 0 || sent.Count == 1 && sent[0].Chat == openChat) return null;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        return sent.Count == 1
            ? string.Format(culture, text("EngineForwardedTo"), sent[0].Title)
            : string.Format(culture, text("EngineForwardedToChats"), sent.Count);
    }
}
