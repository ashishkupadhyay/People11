using System.Globalization;
using People.Core.Helpers;

namespace People.Core.Engine;

/// <summary>
/// The words of a chat list row of the new core: its name, its preview and its time. Pure, so the
/// rules are tested without the UI. <c>text</c> looks a key up in the app's strings (UX-LOC-01); the
/// keys are the constants below.
/// </summary>
public static class ChatRowText
{
    public const string UnknownPerson = "EngineUnknownPerson";
    public const string UnnamedGroup = "EngineUnnamedGroup";
    public const string You = "EnginePreviewYou";
    /// <summary>The core's type of a live pin's notice (<c>ingest/content.rs</c>).</summary>
    public const string PinnedNotice = "pinned";
    public const string SenderFormat = "EnginePreviewSender";
    public const string YouDeleted = "MessageRowYouDeleted";
    public const string Deleted = "MessageRowDeleted";
    public const string VoiceFormat = "EnginePreviewVoice";
    public const string AlbumPhotoOne = "EnginePreviewAlbumPhotoOne";
    public const string AlbumPhotoMany = "EnginePreviewAlbumPhotoMany";
    public const string AlbumVideoOne = "EnginePreviewAlbumVideoOne";
    public const string AlbumVideoMany = "EnginePreviewAlbumVideoMany";
    public const string AlbumBoth = "EnginePreviewAlbumBoth";
    public const string Yesterday = "EngineYesterday";
    public const string SelfTitle = "EngineSelfChatTitle";
    public const string SelfNameFormat = "EngineSelfChatName";
    public const string BusinessAccount = "EngineBusinessAccount";
    public const string YouReacted = "EnginePreviewYouReacted";
    public const string Reacted = "EnginePreviewReacted";
    public const string SomeoneReacted = "EnginePreviewSomeoneReacted";

    /// <summary>The key of each kind's word, when the message has no text of its own to show.</summary>
    public static string KindKey(MessageKind kind) => $"EnginePreview{kind}";

    /// <summary>
    /// The chat's name: the group's subject; for a person the saved name, else their number, as the
    /// phone titles a chat with someone not in the contacts (Ashish, C3b retest 3, 2026-12-23: this
    /// replaces "~name" as the title, ADR-006 for chats of two). "~" and the name the person chose
    /// is the title only when the number isn't known; <see cref="ChosenNameLine"/> puts it under the number.
    /// </summary>
    /// <summary>What the chat's own colours come from: the list's picture, the header's and a notification's (UX-NOTIF-18).</summary>
    public static string ColorSeed(ChatRow row) => row.Jid ?? row.Person?.Jid ?? row.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static string Title(ChatRow row, Func<string, string> text)
    {
        if (row.Kind != ChatKind.Person)
        {
            return string.IsNullOrWhiteSpace(row.Title) ? text(UnnamedGroup) : row.Title;
        }
        // The chat with oneself: "Personal notes", as WhatsApp names it on the phone (Ashish, 2026-12-23).
        if (row.Person is { IsMe: true }) return text(SelfTitle);
        if (row.Person is { Saved: true } saved && !string.IsNullOrWhiteSpace(saved.Name)) return saved.Name;
        // WhatsApp's own accounts, by their exact address (C3c retest): "WhatsApp", "Meta AI".
        if (Known(row) is { } known) return text(known);
        // A verified business shows the name WhatsApp checked, as on the phone and in Meta's order
        // (saved name, verified name, number); an unverified one keeps its number (UX-CHAT-61).
        if (IsVerifiedBusiness(row) && !string.IsNullOrWhiteSpace(row.Person!.Name)) return row.Person.Name.Trim();
        return ChatNumber(row) ?? PersonName(row.Person) ?? Hidden(row.Person) ?? text(UnknownPerson);
    }

    /// <summary>
    /// The header's line under the number in a chat with someone not in the contacts: "~" and the name
    /// they chose, as the phone shows it (C3b retest 3). <see langword="null"/> when the title is a name.
    /// </summary>
    public static string? ChosenNameLine(ChatRow row) =>
        row is { Kind: ChatKind.Person, Person: { IsMe: false, Saved: false, Verified: false, Name: { } name } }
        && !string.IsNullOrWhiteSpace(name) && ChatNumber(row) is not null && Known(row) is null
            ? ContactNameHelper.FormatPushName(name)
            : null;

    /// <summary>A chat of two with a business whose name WhatsApp verified: the header shows the blue badge (UX-CHAT-61).</summary>
    public static bool IsVerifiedBusiness(ChatRow row) => row is { Kind: ChatKind.Person, Person: { IsMe: false, Verified: true } };

    /// <summary>
    /// The blue badge after the name, in the list too (C5 retest, from the phone): a verified business, and
    /// Meta AI by its address. WhatsApp's own account has none.
    /// </summary>
    public static bool ShowsBadge(ChatRow row) => IsVerifiedBusiness(row) || Known(row) == KnownAccounts.MetaAi;

    /// <summary>"Business Account" under a verified business's name in the header, as on the phone; else <see langword="null"/>.</summary>
    public static string? BusinessLine(ChatRow row, Func<string, string> text) => IsVerifiedBusiness(row) ? text(BusinessAccount) : null;

    private static string? Known(ChatRow row) =>
        row.Kind == ChatKind.Person ? KnownAccounts.NameKey(row.Person?.Jid) ?? KnownAccounts.NameKey(row.Jid) : null;

    /// <summary>The number of a chat of two, from the person's ID or the chat's own.</summary>
    private static string? ChatNumber(ChatRow row) => Number(row.Person?.Jid) ?? Number(row.Jid);

    /// <summary>The user's own name in the chat with oneself: their profile name, else their number. <see langword="null"/> for any other chat.</summary>
    public static string? OwnName(ChatRow row) =>
        row is { Kind: ChatKind.Person, Person: { IsMe: true } me } ? PlainName(me) : null;

    /// <summary>
    /// The line under the title of the chat with oneself, as on the phone: "Name (You)", or "You"
    /// without a name (UX-CHAT-58). <see langword="null"/> for any other chat.
    /// </summary>
    public static string? SelfLine(ChatRow row, Func<string, string> text)
    {
        if (row is not { Kind: ChatKind.Person, Person.IsMe: true }) return null;
        return OwnName(row) is { } own ? string.Format(CultureInfo.CurrentCulture, text(SelfNameFormat), own) : text(You);
    }

    /// <summary>
    /// The preview: who sent it (empty in a chat of two, unless it is the user) and what it is.
    /// <c>Deleted</c> is true for a message deleted for everyone, which is shown with its icon (UX-CHAT-02).
    /// </summary>
    public static (string Sender, string Body, bool Deleted) Preview(ChatRow row, Func<string, string> text)
    {
        if (row.Preview is not { } preview) return (string.Empty, string.Empty, false);
        if (preview.Reaction is { } reaction) return (string.Empty, ReactionLine(row, reaction, text), false);

        var sender = preview.Sender.IsMe ? text(You)
            : row.Kind == ChatKind.Person ? string.Empty
            : preview.Sender.Saved && ShortName(preview.Sender) is { Length: > 0 } shortName ? shortName
            : PersonName(preview.Sender) ?? text(UnknownPerson);

        if (preview.Revoked)
        {
            return (sender, text(preview.Sender.IsMe ? YouDeleted : Deleted), true);
        }

        // A pin is the chat's line as the phone has it, "~Ben pinned a message", also in a chat of two
        // (C4 retest 3). The core makes only a live pin the line: the history's say who pinned in their
        // values, which the preview doesn't carry.
        if (preview.Kind == MessageKind.System && preview.Text == PinnedNotice)
        {
            var who = preview.Sender.IsMe ? text(You) : PersonName(preview.Sender) ?? text(UnknownPerson);
            return (string.Empty, string.Format(CultureInfo.CurrentCulture, text("EngineNotice_" + PinnedNotice), who), false);
        }

        // A notice is the line of a chat without messages, as the phone has it (C5 retest), in the words
        // the open chat shows; one People has no words for leaves the line empty.
        if (NoticeLine(preview) is { } notice)
        {
            return (string.Empty, NoticeTypes.IsHidden(notice) ? string.Empty : MessageText.Notice(notice, text), false);
        }

        if (AlbumLine(preview, text) is { } album) return (sender, album, false);
        return (sender, Body(preview.Kind, Named(preview.Text, preview.Mentions), preview.FileName, preview.DurationMs, text, preview.Sender.IsMe), false);
    }

    /// <summary>
    /// An album of two or more is counted, as WhatsApp Web's list has it (C5 retest): "1 photo, 1 video",
    /// "3 photos". The newest item's caption says more, so it stays (UX-CHAT-83).
    /// </summary>
    private static string? AlbumLine(PreviewRow preview, Func<string, string> text)
    {
        if (preview.Album is not { } album || album.Photos + album.Videos < 2 || !string.IsNullOrWhiteSpace(preview.Text)) return null;
        return AlbumCount(album.Photos, album.Videos, text);
    }

    /// <summary>"3 photos", "1 photo, 1 video": an album counted, in the list, its bubble and the pinned bar.</summary>
    public static string AlbumCount(int photos, int videos, Func<string, string> text)
    {
        var culture = CultureInfo.CurrentCulture;
        string Count(int n, string one, string many) => n == 1 ? text(one) : string.Format(culture, text(many), n);
        var p = photos > 0 ? Count(photos, AlbumPhotoOne, AlbumPhotoMany) : null;
        var v = videos > 0 ? Count(videos, AlbumVideoOne, AlbumVideoMany) : null;
        return p is null ? v ?? string.Empty : v is null ? p : string.Format(culture, text(AlbumBoth), p, v);
    }

    /// <summary>
    /// A mention reads as the name, as on the phone (C5 retest: the list showed the digits): "@491111"
    /// becomes "@Ana" for each person the core named; others keep their digits.
    /// </summary>
    public static string? Named(string? words, IReadOnlyDictionary<string, string?>? mentions)
    {
        if (words is null || mentions is not { Count: > 0 }) return words;
        foreach (var (digits, name) in mentions)
        {
            if (digits.Length == 0 || string.IsNullOrWhiteSpace(name)) continue;
            words = System.Text.RegularExpressions.Regex.Replace(words, $@"(?<![\p{{L}}\p{{N}}])@{System.Text.RegularExpressions.Regex.Escape(digits)}(?![\p{{L}}\p{{N}}])",
                "@" + name.Trim().Replace("$", "$$", StringComparison.Ordinal));
        }
        return words;
    }

    /// <summary>The preview as a notice's row, when it is a notice that stands for a chat without messages.</summary>
    private static MessageRow? NoticeLine(PreviewRow preview) =>
        preview is { Kind: MessageKind.System, Notice: { } notice } && NoticeTypes.Call(preview.Text) is null && preview.Text != PinnedNotice
            ? new MessageRow(preview.MsgId, string.Empty, notice.TsMs, default, MessageKind.System, null, null, notice.Details, notice.Named,
                0, preview.Ack, null, 0, 0, false, false, false, preview.Sender, null, null, null, [])
            : null;

    /// <summary>
    /// The row's date: the newest message's, a notice line's own (which doesn't move the row, C5 retest),
    /// or none for a chat with no line, as the phone shows an empty group.
    /// </summary>
    public static string RowTime(ChatRow row, DateTimeOffset now, Func<string, string> text) => row.Preview switch
    {
        null => string.Empty,
        { } preview when NoticeLine(preview) is { } notice => NoticeTypes.IsHidden(notice) ? string.Empty : Time(notice.TsMs, now, text),
        _ => Time(row.ShownTsMs, now, text),
    };

    /// <summary>A message's words as the list puts them, for a quote too (D2 test, <see cref="Quotes"/>).</summary>
    public static string Words(MessageKind kind, string? text, string? fileName, long? durationMs, Func<string, string> strings) =>
        Body(kind, text, fileName, durationMs, strings);

    /// <summary>What a message is in the list, after its icon: its words, a voice note's length, a file's name, else its kind.</summary>
    private static string Body(MessageKind kind, string? text, string? fileName, long? durationMs, Func<string, string> strings, bool mine = false)
    {
        // A call is the one notice the list shows, as the phone does (C4 retest); the core gives its type
        // as the words.
        if (kind == MessageKind.System)
        {
            return NoticeTypes.Call(text) is { } call ? MessageText.CallCard(call, mine, strings).Title : strings(KindKey(kind));
        }
        // WhatsApp's formatting marks don't show in the list (C3c retest: a leading "*").
        var words = OneLine(MessageMarks.Strip(text));
        return kind switch
        {
            MessageKind.Text => words ?? string.Empty,
            MessageKind.Voice => string.Format(CultureInfo.CurrentCulture, strings(VoiceFormat), Duration(durationMs)),
            MessageKind.Document => words ?? OneLine(fileName) ?? strings(KindKey(kind)),
            // A caption, a poll's question, an event's name, a contact's name: they say more than the kind's word.
            _ => words ?? strings(KindKey(kind)),
        };
    }

    /// <summary>
    /// A reaction line in three parts, for the icon of what was reacted to inside the quote, as the phone
    /// has it (C4 retest: "You reacted 👍 to "👤 Ben Ito""): the words before it, the kind, and the rest.
    /// <see langword="null"/> when the newest thing isn't a reaction.
    /// </summary>
    public static (string Before, MessageKind Kind, string After)? ReactionParts(ChatRow row, Func<string, string> text)
    {
        if (row.Preview is not { Reaction: { } reaction }) return null;
        const string Mark = "\u0001";
        var line = ReactionLine(row, reaction, text, Mark);
        var at = line.IndexOf(Mark, StringComparison.Ordinal);
        if (at < 0) return (line, MessageKind.Text, string.Empty);
        return (line[..at], ReactedKind(reaction), Target(reaction, text) + line[(at + Mark.Length)..]);
    }

    /// <summary>
    /// What a reaction is to, for its icon: a whole grid has the photo's, or the video's when it holds
    /// only videos, as the phone has it (d10 test of 2026-12-29: "🖼 6 photos").
    /// </summary>
    private static MessageKind ReactedKind(PreviewReaction reaction) => reaction.Album switch
    {
        { Photos: > 0 } => MessageKind.Image,
        { Videos: > 0 } => MessageKind.Video,
        _ => reaction.Kind,
    };

    /// <summary>The words of what a reaction is to: a grid counted ("6 photos"), else as it would read as the newest message.</summary>
    private static string Target(PreviewReaction reaction, Func<string, string> text) =>
        reaction.Album is { } album && album.Photos + album.Videos > 0
            ? AlbumCount(album.Photos, album.Videos, text)
            : Body(reaction.Kind, Named(reaction.Text, reaction.Mentions), reaction.FileName, reaction.DurationMs, text);

    /// <summary>
    /// The filled icon of the row's preview (<see cref="PeopleIcons"/>): of the newest message, or of
    /// the message a newer reaction is to, inside the quote. A call has the shape of its card's icon
    /// (C4 retest 2). Empty for text, a deleted message and no preview. A reaction doesn't say who
    /// sent the call it is to; one by someone else can only be to the user's (<c>reaction_sql</c>).
    /// </summary>
    public static string PreviewIcon(ChatRow row, Func<string, string> text)
    {
        if (row.Preview is not { } preview) return string.Empty;
        if (preview.Reaction is { } reaction) return Icon(ReactedKind(reaction), reaction.Text, mine: !reaction.ByMe, text);
        if (preview.Revoked || NoticeLine(preview) is not null) return string.Empty;
        // An album with photos has the photo's icon, also when its newest item is a video (WhatsApp Web).
        return Icon(AlbumLine(preview, text) is not null && preview.Album!.Photos > 0 ? MessageKind.Image : preview.Kind, preview.Text, preview.Sender.IsMe, text);
    }

    /// <summary>
    /// The row's voice note was played (D2b test): its microphone is blue, as in its bubble. Not for a
    /// reaction line, whose icon is of what was reacted to, nor for a deleted message.
    /// </summary>
    public static bool PreviewPlayed(ChatRow row) =>
        row.Preview is { Reaction: null, Revoked: false, Kind: MessageKind.Voice, Ack: MessageAck.Played };

    /// <summary>A notice has no icon in the list, a pin neither (C5 retest: a pin showed the call icon); a call has its card's.</summary>
    private static string Icon(MessageKind kind, string? words, bool mine, Func<string, string> text) =>
        kind != MessageKind.System ? PeopleIcons.ListPreview(kind)
        : NoticeTypes.Call(words) is { } call ? PeopleIcons.ListPreview(kind, MessageText.CallCard(call, mine, text))
        : string.Empty;

    /// <summary>
    /// A newer reaction, as the phone puts it: "You reacted 👍 to "hello"", "Ana reacted 👍 to "hello""
    /// in a group, "Reacted 👍 to "hello"" in a chat of two (whose name is the row's title). The message
    /// reacted to reads as it would as the newest message (<see cref="Body"/>).
    /// </summary>
    private static string ReactionLine(ChatRow row, PreviewReaction reaction, Func<string, string> text, string? target = null)
    {
        target ??= Target(reaction, text);
        var culture = CultureInfo.CurrentCulture;
        if (reaction.ByMe) return string.Format(culture, text(YouReacted), reaction.Emoji, target);
        if (row.Kind == ChatKind.Person) return string.Format(culture, text(SomeoneReacted), reaction.Emoji, target);
        var name = OneLine(reaction.Name) ?? text(UnknownPerson);
        return string.Format(culture, text(Reacted), name, reaction.Emoji, target);
    }

    /// <summary>
    /// Whether the list shows who sent the newest message: not the user's own in a chat of two, where the
    /// ticks say it (UX-CHAT-69, the phone's list). The accessible name keeps "You" (UX-A11Y-04).
    /// </summary>
    public static bool ShowsSender(ChatRow row) => !(row.Kind == ChatKind.Person && row.Preview is { Sender.IsMe: true });

    /// <summary>The preview as one line: "You: hello", "Ana: Photo".</summary>
    public static string PreviewLine(ChatRow row, Func<string, string> text)
    {
        var (sender, body, _) = Preview(row, text);
        return sender.Length == 0 ? body : string.Format(CultureInfo.CurrentCulture, text(SenderFormat), sender, body);
    }

    /// <summary>The row's time: the time today, "Yesterday", the weekday in the last week, then the date.</summary>
    public static string Time(long ms, DateTimeOffset now, Func<string, string> text)
    {
        if (ms <= 0) return string.Empty;
        var local = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToOffset(now.Offset);
        var today = now.Date;
        if (local.Date == today) return local.ToString("t", CultureInfo.CurrentCulture);
        if (local.Date == today.AddDays(-1)) return text(Yesterday);
        if (local.Date > today.AddDays(-7)) return local.ToString("dddd", CultureInfo.CurrentCulture);
        return local.ToString("d", CultureInfo.CurrentCulture);
    }

    /// <summary>
    /// A saved contact as group previews name them, as the phone does ("Ana: hi", UX-CHAT-51):
    /// the first name from the phone's contacts when it is shorter than the saved name, or else the
    /// saved name's first word. The contacts often come without one, or with the whole name (C2 test:
    /// 183 and 102 of 352), where the phone shows the first word.
    /// </summary>
    public static string ShortName(PersonRow person)
    {
        var name = (person.Name ?? string.Empty).Trim();
        if (person.FirstName?.Trim() is { Length: > 0 } first && first != name) return first;
        var space = name.IndexOf(' ');
        return space > 0 ? name[..space] : name;
    }

    /// <summary>A person's name (ADR-006): the saved one, "~" and the one they chose, or their number.</summary>
    public static string? PersonName(PersonRow? person)
    {
        if (person is null) return null;
        // ADR-006: a name the person chose shows as "~Name", as in today's list (C1 retest, 2026-12-21).
        // A verified business's name is no name it chose: without "~" (UX-CHAT-61).
        if (!string.IsNullOrWhiteSpace(person.Name)) return person.Saved || person.Verified ? person.Name : ContactNameHelper.FormatPushName(person.Name);
        return Number(person.Jid) ?? Hidden(person);
    }

    /// <summary>
    /// The number at the right of a group bubble's sender line, as on the phone (C3c retest, 2026-12-23):
    /// only beside "~" and a name the person chose, so a number never shows twice; the partly hidden
    /// number when that is all WhatsApp gave. <see langword="null"/> for a saved or verified name and the user.
    /// </summary>
    public static string? SideNumber(PersonRow? person) =>
        person is { IsMe: false, Saved: false, Verified: false, Name: { } name } && !string.IsNullOrWhiteSpace(name)
            ? Number(person.Jid) ?? Hidden(person)
            : null;

    /// <summary>A hidden number is no name: never "~" (C3b retest 3).</summary>
    private static string? Hidden(PersonRow? person) => OneLine(person?.HiddenNumber);

    /// <summary>The name without the "~" of a name the person chose, else the number: for initials and the user's own name.</summary>
    public static string? PlainName(PersonRow? person) =>
        person is null ? null : !string.IsNullOrWhiteSpace(person.Name) ? person.Name.Trim() : Number(person.Jid) ?? Hidden(person);

    /// <summary>The phone number of a phone-number ID; <see langword="null"/> for a LID or a group.</summary>
    private static string? Number(string? jid)
    {
        if (jid is null || !jid.EndsWith("@s.whatsapp.net", StringComparison.Ordinal)) return null;
        var user = jid[..jid.IndexOf('@')];
        var colon = user.IndexOf(':');
        if (colon >= 0) user = user[..colon];
        return user.Length == 0 ? null : PhoneNumberHelper.FormatPhoneNumber(user);
    }

    private static string? OneLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.ReplaceLineEndings(" ").Trim();
    }

    private static string Duration(long? ms)
    {
        var seconds = Math.Max(0, (ms ?? 0) / 1000);
        return seconds >= 3600
            ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}"
            : $"{seconds / 60}:{seconds % 60:00}";
    }
}
