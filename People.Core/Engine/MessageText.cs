using System.Globalization;
using System.Text;
using System.Text.Json;
using People.Core.Models;

namespace People.Core.Engine;

/// <summary>What a card shows for a message without a picture: a glyph, a line and a second line.</summary>
/// <param name="Glyph">A Segoe Fluent Icons code point.</param>
/// <param name="Icon">A People Icons glyph where Segoe Fluent Icons has none (<see cref="PeopleIcons"/>); then <paramref name="Glyph"/> is unused.</param>
/// <param name="Missed">Shown in the critical colour, as the phone shows a missed call in red (UX-CHAT-70).</param>
/// <param name="Call">A call's card, drawn as a card of its own inside the bubble (UX-CHAT-70).</param>
public sealed record MessageCard(string Glyph, string Title, string Detail, string Icon = "", bool Missed = false, bool Call = false);

/// <summary>The preview a sender attached to a link (UX-CHAT-31): nothing is fetched for it (SEC-FILE-09).</summary>
/// <param name="Host">The real host, in its ASCII form, so a look-alike name shows as what it is (SEC-FILE-05).</param>
/// <param name="Video">The page is a video (a reel, a clip): the card's picture has a play mark (D2 test).</param>
public sealed record LinkPreview(Uri Link, string? Title, string? Description, string Host, bool Video = false);

/// <summary>
/// The words of an open chat's messages (plan-09 stage C2): bodies, cards, notices, days, ticks and
/// the name Narrator reads. Pure, like <see cref="ChatRowText"/>. <c>text</c> looks a key up in the
/// app's strings (UX-LOC-01); the keys are below or <see cref="ChatRowText"/>'s.
/// </summary>
public static class MessageText
{
    // The Segoe Fluent Icons glyphs of call cards; an outgoing and a group call are People Icons (UX-CHAT-70).
    public const string IncomingCallGlyph = "\uE77E";
    public const string DeclinedCallGlyph = "\uF405";
    public const string VideoCallGlyph = "\uE714";
    public const string GroupVideoCallGlyph = "\uE8AA";

    public const string Today = "EngineMsgToday";
    public const string UnreadOne = "EngineMsgUnreadOne";
    public const string UnreadMany = "EngineMsgUnreadMany";
    public const string Edited = "EngineMsgEdited";
    public const string Forwarded = "EngineMsgForwarded";
    public const string ForwardedMany = "EngineMsgForwardedMany";
    public const string Starred = "EngineMsgStarred";
    public const string Kept = "EngineMsgKept";
    public const string ViewOnce = "EngineMsgViewOnce";
    public const string Pages = "EngineMsgPages";
    public const string OnePage = "EngineMsgOnePage";
    public const string Options = "EngineMsgPollOptions";
    public const string Invite = "EngineMsgInvite";
    public const string Reactions = "EngineMsgReactions";
    public const string YouObject = "EngineNoticeYou";
    public const string NoticeOther = "EngineNoticeOther";
    public const string TimerOff = "EngineNoticeTimerOff";
    /// <summary>Who did a group change the history doesn't name (UX-CHAT-68): never "You".</summary>
    public const string Someone = "EngineNoticeSomeone";
    /// <summary>The last two of a list of people: "Ana and Ben".</summary>
    public const string ListAnd = "EngineNoticeListAnd";
    public const string Days = "EngineMsgDays";
    public const string Hours = "EngineMsgHours";
    public const string Hour = "EngineMsgHour";
    public const string Minutes = "EngineMsgMinutes";
    public const string Minute = "EngineMsgMinute";
    /// <summary>"Voice message" without its length: the preview's words have a place for it (C2 test).</summary>
    public const string VoiceWord = "EngineMsgVoice";

    /// <summary>
    /// A message the phone keeps from linked devices (`placeholderMessage`, field 80; 11 in the C4 store
    /// copy): it says where to see it, not that this version can't show it.
    /// </summary>
    public const string PhoneOnly = "EngineMsgPhoneOnly";
    private const long PlaceholderField = 80;

    /// <summary>The message's fields a version that couldn't show it kept (the core's <c>details.fields</c>).</summary>
    private static IReadOnlyList<long> Fields(System.Text.Json.JsonElement? details) =>
        details is { ValueKind: System.Text.Json.JsonValueKind.Object } all && all.TryGetProperty("fields", out var fields) && fields.ValueKind == System.Text.Json.JsonValueKind.Array
            ? fields.EnumerateArray().Where(field => field.ValueKind == System.Text.Json.JsonValueKind.Number).Select(field => field.GetInt64()).ToArray()
            : [];

    /// <summary>A kind in words, as a message's title or a quote shows it.</summary>
    public static string KindWord(MessageKind kind, Func<string, string> text) =>
        kind == MessageKind.Voice ? text(VoiceWord) : text(ChatRowText.KindKey(kind));

    /// <summary>Forwarded this often or more: "Forwarded many times", as on the phone.</summary>
    internal const long ManyTimes = 5;

    /// <summary>Notices with their own words: "EngineNotice_" and the type.</summary>
    private static readonly HashSet<string> KnownNotices =
    [
        "add", "remove", "promote", "demote", "subject", "description", "locked", "unlocked",
        "announcement", "not_announcement", "create", "ephemeral",
        // From the phone's history (plan-09 C4, item 2; NoticeTypes).
        "icon", "invite_link", "joined_link", "changed_number", "pinned",
        // Recent messages shared with new members (C4 follow-up; `messageHistoryNotice`).
        "history_shared",
        // Two settings the library passes on without the choice: worded by what changed, not which way
        // (31 Dec: no lookup in the group's info, which could name the wrong choice).
        "member_link_mode", "member_share_group_history_mode",
    ];

    /// <summary>A sender's name in a bubble: the saved name, "~" and the name they chose, or their number (ADR-006).</summary>
    public static string SenderName(PersonRow person, Func<string, string> text) =>
        person.IsMe ? text(ChatRowText.You) : ChatRowText.PersonName(person) ?? text(ChatRowText.UnknownPerson);

    /// <summary>
    /// A group's header line, as the phone has it ("Ben, Ana, You"; C3a test): a saved contact by
    /// first name (<see cref="ChatRowText.ShortName"/>), anyone else as a bubble names them, the user last.
    /// </summary>
    public static string MemberLine(IEnumerable<PersonRow> members, Func<string, string> text)
    {
        var names = new List<string>();
        var withMe = false;
        foreach (var member in members)
        {
            if (member.IsMe) withMe = true;
            else names.Add(member.Saved && ChatRowText.ShortName(member) is { Length: > 0 } first ? first : SenderName(member, text));
        }
        if (withMe) names.Add(text(ChatRowText.You));
        return string.Join(", ", names);
    }

    /// <summary>
    /// A file's size as the phone shows it (C3a test: "138 kB" there, "135 KB" here): units of 1000, one
    /// decimal below 10 ("2.4 MB"), none from 10 ("138 kB"), in the current culture's digits.
    /// </summary>
    public static string Size(long bytes, IFormatProvider? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (bytes < 1000) return string.Format(culture, "{0} B", Math.Max(0, bytes));
        string[] units = ["kB", "MB", "GB", "TB"];
        var value = bytes / 1000d;
        var unit = 0;
        // Round first, so that 999,950 bytes reads "1.0 MB" and not "1000 kB".
        while (unit < units.Length - 1 && Math.Round(value, value < 10 ? 1 : 0) >= 1000)
        {
            value /= 1000;
            unit++;
        }
        return string.Format(culture, value < 9.95 ? "{0:0.0} {1}" : "{0:0} {1}", value, units[unit]);
    }

    public static string Time(long ms, TimeZoneInfo zone) =>
        ms <= 0 ? string.Empty : TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), zone).ToString("t", CultureInfo.CurrentCulture);

    /// <summary>A date separator: "Today", "Yesterday", the weekday in the last week, then the date.</summary>
    public static string Day(DateOnly day, DateOnly today, Func<string, string> text)
    {
        if (day == today) return text(Today);
        if (day == today.AddDays(-1)) return text(ChatRowText.Yesterday);
        if (day > today.AddDays(-7)) return day.ToString("dddd", CultureInfo.CurrentCulture);
        return day.ToString(day.Year == today.Year ? "M" : "D", CultureInfo.CurrentCulture);
    }

    public static string UnreadLine(long count, Func<string, string> text) =>
        count == 1 ? text(UnreadOne) : string.Format(CultureInfo.CurrentCulture, text(UnreadMany), count);

    /// <summary>"Forwarded" or "Forwarded many times"; empty when it wasn't.</summary>
    public static string ForwardedLabel(MessageRow row, Func<string, string> text) =>
        row.Forwarded <= 0 ? string.Empty : text(row.Forwarded >= ManyTimes ? ForwardedMany : Forwarded);

    /// <summary>The words in a bubble: the text, a caption, or what a deleted or unreadable message says.</summary>
    public static string Body(MessageRow row, Func<string, string> text)
    {
        if (row.Revoked) return text(row.IsMine ? ChatRowText.YouDeleted : ChatRowText.Deleted);
        return row.Kind switch
        {
            MessageKind.Text => row.Text ?? string.Empty,
            MessageKind.Unsupported when Fields(row.Details).Contains(PlaceholderField) => text(PhoneOnly),
            MessageKind.Undecryptable or MessageKind.Unsupported or MessageKind.Missing => KindWord(row.Kind, text),
            MessageKind.Poll or MessageKind.Event => row.Text ?? string.Empty,
            _ => row.Caption ?? string.Empty,
        };
    }

    /// <summary>The card of a message without a picture or words of its own.</summary>
    public static MessageCard Card(MessageRow row, Func<string, string> text)
    {
        if (NoticeTypes.Call(row) is { } call) return CallCard(call, row.IsMine, text);
        var kindWord = KindWord(row.Kind, text);
        var media = row.Media;
        switch (row.Kind)
        {
            case MessageKind.Document:
                var parts = new List<string>(3);
                if (Number(row.Details, "pages") is > 0 and var pages) parts.Add(pages == 1 ? text(OnePage) : string.Format(CultureInfo.CurrentCulture, text(Pages), pages));
                if (media?.Size is > 0 and var size) parts.Add(Size(size));
                if (Extension(media?.FileName) is { } extension) parts.Add(extension);
                return new("\uE8A5", media?.FileName ?? kindWord, string.Join(" · ", parts));
            case MessageKind.Voice:
                return new("\uE720", kindWord, Duration(media?.DurationMs));
            case MessageKind.Audio:
                return new("\uE8D6", media?.FileName ?? kindWord, Duration(media?.DurationMs));
            case MessageKind.Location:
            case MessageKind.LiveLocation:
                var name = Words(row.Details, "name");
                var address = Words(row.Details, "address");
                // The place's website, as the phone shows it under the address (C3a test): only its host, and
                // only a web one (SEC-FILE-05); the map opens on a click, not the website.
                var site = Uri.TryCreate(Words(row.Details, "url"), UriKind.Absolute, out var web) && web.Scheme is "http" or "https" ? web.IdnHost : null;
                var lines = new[] { name is null ? null : address, site }.Where(line => line is not null);
                return new("\uE707", name ?? address ?? kindWord, string.Join("\n", lines));
            case MessageKind.Contacts:
                var names = Names(row.Details);
                return new("\uE77B", names.Count > 0 ? string.Join(", ", names) : kindWord, names.Count > 1 ? kindWord : string.Empty);
            case MessageKind.Poll:
                var options = PollOptions(row.Details);
                return new("\uE9D2", row.Text ?? kindWord, string.Join("\n", options.Prepend(string.Format(CultureInfo.CurrentCulture, text(Options), options.Count))));
            case MessageKind.Event:
                return new("\uE787", row.Text ?? kindWord, Words(row.Details, "place") ?? Words(row.Details, "description") ?? string.Empty);
            case MessageKind.GroupInvite:
                var group = Words(row.Details, "name");
                return new("\uE902", group is null ? kindWord : string.Format(CultureInfo.CurrentCulture, text(Invite), group), row.Caption ?? string.Empty);
            case MessageKind.ViewOnce:
                var inner = Number(row.Details, "kind") is { } kind && Enum.IsDefined((MessageKind)kind) ? KindWord((MessageKind)kind, text) : kindWord;
                return new("\uE890", string.Format(CultureInfo.CurrentCulture, text(ViewOnce), inner), string.Empty);
            default:
                return new("\uE946", Body(row, text) is { Length: > 0 } words ? words : kindWord, string.Empty);
        }
    }

    /// <summary>
    /// A call (plan-09 C4, item 1), on the caller's side as on the phone: "Missed voice call" in red for
    /// someone else's, "Voice call" and "No answer" for the user's own, "Voice call" and "Answered on
    /// another device" for one the phone took, "Declined on another device" for one it declined, and
    /// "Missed call" when the kind isn't known. Each case has its own icon (UX-CHAT-70). While it rings it
    /// is "Incoming voice call", not yet red (C4 retest 3: it read "Missed" while the phone still rang).
    /// No length: none ever came, and it was settled that none shows (C5 retest, UX-CHAT-82).
    /// </summary>
    public static MessageCard CallCard(CallNotice call, bool mine, Func<string, string> text) => CallCase(call, mine, text) with { Call = true };

    private static MessageCard CallCase(CallNotice call, bool mine, Func<string, string> text)
    {
        var title = text(call.Video ? "EngineCallVideo" : "EngineCallVoice");
        // A group call has its own icon whatever happened to it; so does a video call, as Segoe Fluent
        // Icons has no video call with a direction.
        (string Glyph, string Icon)? kind = (call.Group, call.Video) switch
        {
            (true, true) => (GroupVideoCallGlyph, string.Empty),
            (true, false) => (string.Empty, PeopleIcons.CardGroupCall),
            (false, true) => (VideoCallGlyph, string.Empty),
            _ => null,
        };
        MessageCard Card(string glyph, string icon, string cardTitle, string detail, bool missed = false) =>
            kind is { } k ? new(k.Glyph, cardTitle, detail, k.Icon, missed) : new(glyph, cardTitle, detail, icon, missed);

        // A missed call has its own shape, voice or video, group or not, in red (UX-CHAT-89, C5 retest:
        // the answered call in red was too alike).
        var missedIcon = call.Video ? PeopleIcons.CardVideoMissed : PeopleIcons.CardCallMissed;
        if (!call.KindKnown) return new(string.Empty, text("EngineCallMissed"), string.Empty, PeopleIcons.CardCallMissed, Missed: true);
        if (call.Ringing) return Card(IncomingCallGlyph, string.Empty, text(call.Video ? "EngineCallRingingVideo" : "EngineCallRingingVoice"), string.Empty);
        if (call.Declined) return new(DeclinedCallGlyph, title, text("EngineCallDeclinedElsewhere"));
        if (call.Answered) return Card(IncomingCallGlyph, string.Empty, title, text("EngineCallAnsweredElsewhere"));
        if (mine) return Card(string.Empty, PeopleIcons.CardCallOutbound, title, text("EngineCallNoAnswer"));
        var key = (call.Group, call.Video) switch
        {
            (true, true) => "EngineCallMissedGroupVideo",
            (true, false) => "EngineCallMissedGroupVoice",
            (false, true) => "EngineCallMissedVideo",
            _ => "EngineCallMissedVoice",
        };
        return new(string.Empty, text(key), string.Empty, missedIcon, Missed: true);
    }

    /// <summary>A notice in words: "Ana added Ben", "You changed the group name to "Trip"".</summary>
    public static string Notice(MessageRow row, Func<string, string> text)
    {
        var values = Values(row.Details);
        var historyType = Words(row.Details, "type");
        var type = NoticeTypes.Live(historyType, values) ?? string.Empty;
        // A notice from the phone's history names who did it in its values or not at all (UX-CHAT-68).
        var actorIsMe = NoticeTypes.ActorIsFirstValue(historyType) && values.Count > 0
            ? Named(row, values, 0)?.IsMe ?? false
            : Words(row.Details, "by") != "unknown" && row.Sender.IsMe;
        var actor = NoticeTypes.ActorIsFirstValue(historyType) && values.Count > 0
            ? Named(row, values, 0) is { } first ? SenderName(first, text) : text(Someone)
            : Words(row.Details, "by") == "unknown" ? text(Someone) : SenderName(row.Sender, text);
        string Person(int index) =>
            Named(row, values, index) is { } person
                ? person.IsMe ? text(YouObject) : SenderName(person, text)
                : index < values.Count && !values[index].Contains('@', StringComparison.Ordinal) ? values[index] : text(ChatRowText.UnknownPerson);
        var people = List(Enumerable.Range(0, values.Count).Select(Person).ToList(), text);

        switch (type)
        {
            case "subject" when values.Count > 1 && historyType != type:
                // The history has the old name too, and the phone says both (C4 retest).
                return string.Format(CultureInfo.CurrentCulture, text("EngineNotice_subject_from"), actor, values[0], values[1]);
            case "create" when values.Count > 0 && historyType != type:
                return string.Format(CultureInfo.CurrentCulture, text("EngineNotice_create_named"), actor, values[0]);
            case "joined_link" when !(Named(row, values, 0)?.IsMe ?? actorIsMe):
                return string.Format(CultureInfo.CurrentCulture, text("EngineNotice_joined_group_link"), actor);
            case "add" when values.Count == 1 && SelfNamed(row):
                return string.Format(CultureInfo.CurrentCulture, text("EngineNotice_joined"), actor);
            // The phone's words for the user's own (d15): "You left the group."
            case "remove" when values.Count == 1 && SelfNamed(row) && actorIsMe:
            case "left" when actorIsMe:
                return text("EngineNotice_left_you");
            case "remove" when values.Count == 1 && SelfNamed(row):
                return string.Format(CultureInfo.CurrentCulture, text("EngineNotice_left"), actor);
            // Someone made the user an admin: "You're now an admin." (d15, from the phone). The user's own of
            // others the core doesn't keep: the phone has no line for it.
            case "promote" when values.Count == 1 && Named(row, values, 0) is { IsMe: true }:
                return text("EngineNotice_promote_you");
            // Settings with their choice in the notice (d15): the phone's words for each, without its
            // "Tap to change", which does nothing here.
            case "member_add_mode" when values.Count > 0 && values[0] is "admin_add" or "all_member_add":
                return string.Format(CultureInfo.CurrentCulture, text(values[0] == "admin_add" ? "EngineNotice_add_mode_admins" : "EngineNotice_add_mode_all"), actor);
            case "membership_approval_mode" when values.Count > 0 && values[0] is "on" or "off":
                return string.Format(CultureInfo.CurrentCulture, text(values[0] == "on" ? "EngineNotice_approval_on" : "EngineNotice_approval_off"), actor);
            case "ephemeral":
                var seconds = values.Count > 0 && long.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : 0;
                return seconds <= 0
                    ? string.Format(CultureInfo.CurrentCulture, text(TimerOff), actor)
                    : string.Format(CultureInfo.CurrentCulture, text("EngineNotice_ephemeral"), actor, TimerLength(seconds, text));
            case "default_timer":
                // The history's values (C5 store copy): the timer's seconds and who set the default. The phone:
                // "<name> uses a default timer for disappearing messages in new chats. New messages will
                // disappear from this chat 90 days after they're sent, except when kept."
                var length = values.Count > 0 && long.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var timer) && timer > 0
                    ? TimerLength(timer, text)
                    : null;
                var owner = Named(row, values, 1);
                if (length is null) break;
                return owner is { IsMe: true }
                    ? string.Format(CultureInfo.CurrentCulture, text("EngineNotice_default_timer_you"), length)
                    : string.Format(CultureInfo.CurrentCulture, text("EngineNotice_default_timer"), owner is null ? text(Someone) : SenderName(owner, text), length);
            case "subject":
                return string.Format(CultureInfo.CurrentCulture, text("EngineNotice_subject"), actor, values.FirstOrDefault() ?? string.Empty);
            case "left" or "joined":
                return string.Format(CultureInfo.CurrentCulture, text($"EngineNotice_{type}"), actor);
            case "encrypted":
                return text("EngineNotice_encrypted");
            case "username" when historyType != type:
                // The history's values (C5 store copy): the old username, the new one, an ID, and the name of
                // who it is. Seen on the phone: "<name> created the username @…".
                var name = values.Count > 3 && values[3].Trim().Length > 0 ? values[3].Trim() : text(Someone);
                var (old, @new) = (values.ElementAtOrDefault(0) ?? string.Empty, values.ElementAtOrDefault(1) ?? string.Empty);
                return @new.Length == 0
                    ? string.Format(CultureInfo.CurrentCulture, text("EngineNotice_username_removed"), name)
                    : string.Format(CultureInfo.CurrentCulture, text(old.Length == 0 ? "EngineNotice_username_created" : "EngineNotice_username_changed"), name, @new);
        }
        var key = KnownNotices.Contains(type) ? $"EngineNotice_{type}" : NoticeOther;
        return string.Format(CultureInfo.CurrentCulture, text(key), actor, people);
    }

    /// <summary>The ticks in words (UX-CHAT-16): never by colour alone.</summary>
    public static string Status(MessageRow row, Func<string, string> text) => text(row switch
    {
        { SendError: not null } => "MessageRowStatusNotSent",
        { Ack: MessageAck.Pending } => "MessageRowStatusSending",
        { Ack: MessageAck.Server } => "MessageRowStatusSent",
        { Ack: MessageAck.Delivered } => "MessageRowStatusDelivered",
        _ => "MessageRowStatusRead",
    });

    /// <summary>The reactions under a bubble: each emoji once, most used first, and how many there are.</summary>
    public static string ReactionSummary(IReadOnlyList<ReactionRow> reactions)
    {
        if (reactions.Count == 0) return string.Empty;
        var emoji = reactions.GroupBy(reaction => reaction.Emoji).OrderByDescending(group => group.Count()).Take(3).Select(group => group.Key);
        var summary = string.Concat(emoji);
        return reactions.Count > 1 ? $"{summary} {reactions.Count.ToString(CultureInfo.CurrentCulture)}" : summary;
    }

    /// <summary>What Narrator reads for a message, in one go (UX-A11Y-05): "Ana, hello, 10:42", "You, hi, 10:43, read".</summary>
    public static string AccessibleName(MessageRow row, TimeZoneInfo zone, Func<string, string> text)
    {
        if (ConversationLayout.IsNotice(row)) return Notice(row, text);
        var parts = new List<string>(7) { SenderName(row.Sender, text) };
        var forwarded = ForwardedLabel(row, text);
        if (forwarded.Length > 0) parts.Add(forwarded);
        var body = Body(row, text);
        var visual = row.Kind is MessageKind.Text || row.Revoked ? body : MediaWords(row, text, body);
        if (visual.Length > 0) parts.Add(visual);
        parts.Add(Time(row.ShownTsMs, zone));
        if (row.IsMine) parts.Add(Status(row, text));
        if (row.IsEdited) parts.Add(text(Edited));
        if (row.Starred) parts.Add(text(Starred));
        if (row.Kept) parts.Add(text(Kept));
        if (row.Reactions.Count > 0) parts.Add(string.Format(CultureInfo.CurrentCulture, text(Reactions), ReactionSummary(row.Reactions)));
        return string.Join(", ", parts);
    }

    /// <summary>1 to 3 when the text is only that many emoji, which show larger (UX-CHAT-17); otherwise 0.</summary>
    public static int EmojiCount(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64) return 0;
        int count = 0;
        var elements = StringInfo.GetTextElementEnumerator(value.Trim());
        while (elements.MoveNext())
        {
            var element = (string)elements.Current;
            if (element.Trim().Length == 0) continue;
            if (!IsEmoji(element) || ++count > 3) return 0;
        }
        return count;
    }

    /// <summary>A text's link preview, for a web link only (SEC-FILE-05).</summary>
    public static LinkPreview? Link(MessageRow row)
    {
        if (row.Kind != MessageKind.Text || row.Revoked || Words(row.Details, "link") is not { } link) return null;
        var address = link.Contains("://", StringComparison.Ordinal) ? link : "https://" + link;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.IdnHost.Length == 0) return null;
        var video = row.Details is { ValueKind: System.Text.Json.JsonValueKind.Object } details
            && details.TryGetProperty("video", out var flag) && flag.ValueKind == System.Text.Json.JsonValueKind.True;
        return new LinkPreview(uri, Words(row.Details, "title"), Words(row.Details, "description"), uri.IdnHost, video);
    }

    /// <summary>
    /// The words are the link and nothing else: the card says it, and the words aren't repeated under
    /// it, as on Android (C3a retest, UX-CHAT-31).
    /// </summary>
    public static bool IsOnlyLink(MessageRow row) =>
        Link(row) is not null && Words(row.Details, "link") is { } link && row.Text?.Trim() == link.Trim();

    /// <summary>Where a shared place is; null when the message has no numbers for it.</summary>
    public static (double Latitude, double Longitude)? Place(MessageRow row) =>
        row.Kind is MessageKind.Location or MessageKind.LiveLocation && !row.Revoked
        && Degrees(row.Details, "latitude") is { } latitude && Degrees(row.Details, "longitude") is { } longitude
            ? (latitude, longitude)
            : null;

    public static string Duration(long? ms)
    {
        var seconds = Math.Max(0, (ms ?? 0) / 1000);
        return seconds >= 3600
            ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}"
            : $"{seconds / 60}:{seconds % 60:00}";
    }

    private static string MediaWords(MessageRow row, Func<string, string> text, string body)
    {
        var card = row.Kind is MessageKind.Image or MessageKind.Video or MessageKind.Gif or MessageKind.Sticker or MessageKind.VideoNote
            ? KindWord(row.Kind, text)
            : Card(row, text) is var c && c.Detail.Length > 0 ? $"{c.Title}, {c.Detail.ReplaceLineEndings(", ")}" : c.Title;
        return body.Length == 0 || card == body ? card : $"{card}, {body}";
    }

    private static bool IsEmoji(string element)
    {
        foreach (var rune in element.EnumerateRunes())
        {
            var value = rune.Value;
            // Pictographs, symbols and flags; the joiners, variation selectors and skin tones between them.
            if (value is >= 0x1F000 and <= 0x1FAFF or >= 0x2600 and <= 0x27BF or >= 0x2300 and <= 0x23FF
                or 0x200D or 0xFE0F or 0x20E3 or >= 0xE0020 and <= 0xE007F or 0x00A9 or 0x00AE or 0x203C or 0x2049
                or 0x2122 or 0x2139 or >= 0x2190 and <= 0x21FF or >= 0x2B00 and <= 0x2BFF or 0x3030 or 0x303D)
            {
                continue;
            }
            // A keycap starts with a digit, # or *.
            if (element.Contains('\u20E3') && (Rune.IsDigit(rune) || value is '#' or '*')) continue;
            return false;
        }
        return true;
    }

    /// <summary>The one person a notice names is the one who did it: they joined or left.</summary>
    /// <summary>The person a notice's value names, when the core knows them.</summary>
    private static PersonRow? Named(MessageRow row, IReadOnlyList<string> values, int index) =>
        index < values.Count && row.Named is { } named && index < named.Count ? named[index] : null;

    /// <summary>"Ana", "Ana and Ben", "Ana, Ben and Cleo", as the phone lists who was added.</summary>
    public static string List(IReadOnlyList<string> names, Func<string, string> text) => names.Count switch
    {
        0 => string.Empty,
        1 => names[0],
        _ => string.Format(CultureInfo.CurrentCulture, text(ListAnd), string.Join(", ", names.Take(names.Count - 1)), names[^1]),
    };

    private static bool SelfNamed(MessageRow row) => row.Named is [{ } person] && person.Id == row.Sender.Id;

    /// <summary>
    /// A timer's length as the phone says it (UX-CHAT-108): WhatsApp's three are "24 hours", "7 days" and
    /// "90 days"; any other is whole days past a day, else hours, else minutes, in the singular for one.
    /// </summary>
    public static string TimerLength(long seconds, Func<string, string> text) => seconds switch
    {
        > 86400 when seconds % 86400 == 0 => string.Format(CultureInfo.CurrentCulture, text(Days), seconds / 86400),
        >= 7200 => string.Format(CultureInfo.CurrentCulture, text(Hours), seconds / 3600),
        >= 3600 => text(Hour),
        >= 120 => string.Format(CultureInfo.CurrentCulture, text(Minutes), seconds / 60),
        _ => text(Minute),
    };

    private static string? Extension(string? fileName)
    {
        var extension = Path.GetExtension(fileName);
        return string.IsNullOrEmpty(extension) || extension.Length > 8 ? null : extension[1..].ToUpperInvariant();
    }

    private static string? Words(JsonElement? details, string name) =>
        details is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() is { Length: > 0 } words ? words : null
            : null;

    /// <summary>A document's pages, when the message says.</summary>
    public static long? PagesOf(MessageRow row) => Number(row.Details, "pages");

    private static long? Number(JsonElement? details, string name) =>
        details is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty(name, out var value) && value.TryGetInt64(out var number)
            ? number
            : null;

    private static double? Degrees(JsonElement? details, string name) =>
        details is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            ? number
            : null;

    private static List<string> Values(JsonElement? details) => Strings(details, "values");

    private static List<string> PollOptions(JsonElement? details) => Strings(details, "options");

    private static List<string> Strings(JsonElement? details, string name)
    {
        var list = new List<string>();
        if (details is not { ValueKind: JsonValueKind.Object } d || !d.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } value) list.Add(value);
        }
        return list;
    }

    private static List<string> Names(JsonElement? details)
    {
        var names = new List<string>();
        if (details is not { ValueKind: JsonValueKind.Array } cards) return names;
        foreach (var card in cards.EnumerateArray())
        {
            if (Words(card, "name") is { } name) names.Add(name);
        }
        return names;
    }
}
