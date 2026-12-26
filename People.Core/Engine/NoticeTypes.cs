using System.Text.Json;
using People.Core.Models;

namespace People.Core.Engine;

/// <summary>What a call in the chat shows (plan-09 C4, item 1).</summary>
/// <param name="Video">A video call; otherwise a voice call.</param>
/// <param name="Group">A group call.</param>
/// <param name="Answered">Another of the user's devices answered it, so it wasn't missed.</param>
/// <param name="KindKnown">An offer replayed after People was offline doesn't say voice or video.</param>
/// <param name="Declined">Another of the user's devices declined it (C4 retest).</param>
/// <param name="Ringing">It rings now: its end hasn't come (C4 retest 3).</param>
public sealed record CallNotice(bool Video, bool Group, bool Answered = false, bool KindKnown = true, bool Declined = false, bool Ringing = false);

/// <summary>
/// The names of notices (plan-09 C4, item 2). A live group change has the library's name ("add",
/// "subject"); one from the phone's history has WhatsApp's (<c>GROUP_PARTICIPANT_ADD</c>), and all of
/// those read "… changed the group settings" until C4. This maps the second to the first, so stored
/// notices read right too, keeps the history's missed calls apart as calls, and hides the history
/// notices People has no words for, which are mostly about encryption keys and business accounts,
/// rather than saying something wrong about them.
/// </summary>
public static class NoticeTypes
{
    private static readonly Dictionary<string, string> FromHistory = new(StringComparer.Ordinal)
    {
        ["GROUP_CREATE"] = "create",
        ["GROUP_CHANGE_SUBJECT"] = "subject",
        ["GROUP_CHANGE_DESCRIPTION"] = "description",
        ["GROUP_CHANGE_ICON"] = "icon",
        ["GROUP_CHANGE_INVITE_LINK"] = "invite_link",
        ["GROUP_PARTICIPANT_ADD"] = "add",
        ["GROUP_PARTICIPANT_REMOVE"] = "remove",
        ["GROUP_PARTICIPANT_PROMOTE"] = "promote",
        ["GROUP_PARTICIPANT_DEMOTE"] = "demote",
        ["GROUP_PARTICIPANT_LEAVE"] = "left",
        ["GROUP_PARTICIPANT_INVITE"] = "joined_link",
        ["GROUP_PARTICIPANT_ADD_REQUEST_JOIN"] = "joined",
        ["GROUP_PARTICIPANT_ACCEPT"] = "joined",
        ["GROUP_PARTICIPANT_LINKED_GROUP_JOIN"] = "joined",
        ["GROUP_PARTICIPANT_CHANGE_NUMBER"] = "changed_number",
        ["INDIVIDUAL_CHANGE_NUMBER"] = "changed_number",
        ["CHANGE_EPHEMERAL_SETTING"] = "ephemeral",
        // Someone's default timer for new chats (C5 retest 2): its values are the timer's seconds and who.
        ["DISAPPEARING_MODE"] = "default_timer",
        ["E2E_ENCRYPTED"] = "encrypted",
        ["E2E_ENCRYPTED_NOW"] = "encrypted",
        ["PINNED_MESSAGE_IN_CHAT"] = "pinned",
        ["CHANGE_USERNAME"] = "username",
    };

    private static readonly Dictionary<string, CallNotice> Calls = new(StringComparer.Ordinal)
    {
        ["CALL_MISSED_VOICE"] = new(false, false),
        ["CALL_MISSED_VIDEO"] = new(true, false),
        ["CALL_MISSED_GROUP_VOICE"] = new(false, true),
        ["CALL_MISSED_GROUP_VIDEO"] = new(true, true),
        // The core's names for live calls (ingest/calls.rs): lower case, as live notices are.
        ["call_answered_voice"] = new(false, false, Answered: true),
        ["call_answered_video"] = new(true, false, Answered: true),
        ["call_answered_group_voice"] = new(false, true, Answered: true),
        ["call_answered_group_video"] = new(true, true, Answered: true),
        ["call_declined_voice"] = new(false, false, Declined: true),
        ["call_declined_video"] = new(true, false, Declined: true),
        ["call_declined_group_voice"] = new(false, true, Declined: true),
        ["call_declined_group_video"] = new(true, true, Declined: true),
        ["call_missed"] = new(false, false, KindKnown: false),
        ["call_ringing_voice"] = new(false, false, Ringing: true),
        ["call_ringing_video"] = new(true, false, Ringing: true),
        ["call_ringing_group_voice"] = new(false, true, Ringing: true),
        ["call_ringing_group_video"] = new(true, true, Ringing: true),
    };

    /// <summary>
    /// The live name of a notice's type: a history name mapped, a live one as it is, and
    /// <see langword="null"/> for a history notice that isn't shown. The phone's "on" and "off"
    /// for who may edit or send become the live names for each.
    /// </summary>
    public static string? Live(string? type, IReadOnlyList<string> values)
    {
        if (string.IsNullOrEmpty(type)) return string.Empty;
        if (!IsHistoryName(type)) return type;
        var on = values.Count > 0 && values[0] == "on";
        return type switch
        {
            "GROUP_CHANGE_RESTRICT" => on ? "locked" : "unlocked",
            "GROUP_CHANGE_ANNOUNCE" => on ? "announcement" : "not_announcement",
            _ => FromHistory.GetValueOrDefault(type),
        };
    }

    /// <summary>
    /// History notices whose first value is who did it (C4 retest: the history marks every group notice
    /// "from me", so the sender says nothing about these): joining by link, leaving, a new number, a pin.
    /// </summary>
    private static readonly HashSet<string> ActorInValues = new(StringComparer.Ordinal)
    {
        "GROUP_PARTICIPANT_LEAVE", "GROUP_PARTICIPANT_INVITE", "GROUP_PARTICIPANT_LINKED_GROUP_JOIN",
        "GROUP_PARTICIPANT_ADD_REQUEST_JOIN", "GROUP_PARTICIPANT_ACCEPT", "GROUP_PARTICIPANT_CHANGE_NUMBER",
        "PINNED_MESSAGE_IN_CHAT",
    };

    /// <summary>The notice's first value, not its sender, is who did it.</summary>
    public static bool ActorIsFirstValue(string? type) => type is not null && ActorInValues.Contains(type);

    /// <summary>A call, from the phone's history or one that rang here; <see langword="null"/> for anything else.</summary>
    public static CallNotice? Call(MessageRow row) =>
        row.Kind == MessageKind.System ? Call(Type(row.Details)) : null;

    /// <summary>A call by its notice's type (the chat list's preview has only that).</summary>
    public static CallNotice? Call(string? type) => type is null ? null : Calls.GetValueOrDefault(type);

    /// <summary>A notice from the phone's history that People has no words for: it doesn't show.</summary>
    public static bool IsHidden(MessageRow row) =>
        row.Kind == MessageKind.System && Call(row) is null && Live(Type(row.Details), Values(row.Details)) is null;

    /// <summary>That the chat is end-to-end encrypted: shown in the caution colour with a lock, as on the phone (UX-CHAT-86).</summary>
    public static bool IsEncryption(MessageRow row) =>
        row.Kind == MessageKind.System && Live(Type(row.Details), Values(row.Details)) == "encrypted";

    /// <summary>A disappearing-messages timer was set, changed or turned off, or someone's default timer applies (UX-CHAT-108).</summary>
    public static bool IsTimer(MessageRow row) =>
        row.Kind == MessageKind.System && IsTimer(Live(Type(row.Details), Values(row.Details)));

    /// <summary>The same by a notice's live type.</summary>
    public static bool IsTimer(string? liveType) => liveType is "ephemeral" or "default_timer";

    /// <summary>WhatsApp's names are upper case with underscores; the library's live ones lower case.</summary>
    private static bool IsHistoryName(string type)
    {
        foreach (var c in type)
        {
            if (c is not (>= 'A' and <= 'Z' or >= '0' and <= '9' or '_')) return false;
        }
        return true;
    }

    private static string? Type(JsonElement? details) =>
        details is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty("type", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static List<string> Values(JsonElement? details)
    {
        var list = new List<string>();
        if (details is not { ValueKind: JsonValueKind.Object } d || !d.TryGetProperty("values", out var array) || array.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } value) list.Add(value);
        }
        return list;
    }
}
