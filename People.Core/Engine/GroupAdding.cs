namespace People.Core.Engine;

/// <summary>What became of "Add to group" (plan-09 D6), as the core answers it (<c>engine/members.rs</c>).</summary>
public enum MemberAdded
{
    Done,
    /// <summary>They are in the group already.</summary>
    Already,
    /// <summary>Their privacy settings don't let the user add them.</summary>
    Privacy,
    /// <summary>They left lately and can't be added back yet.</summary>
    Left,
    Full,
    /// <summary>No connection: nothing was asked.</summary>
    Offline,
    /// <summary>The user isn't an admin, or isn't in the group.</summary>
    NotAdmin,
    Failed,
}

/// <summary>
/// "Add to group" on a contact card shared in a group (plan-09 D6, C3c retest): when it shows, and
/// what the conversation bar says after. It shows only to an admin, for a card with one number on
/// WhatsApp that isn't a member yet. The add needs the connection, as WhatsApp asks the server at once.
/// </summary>
public static class GroupAdding
{
    /// <summary>"Add to group" shows: an admin of a group the user is in, and someone who isn't a member.</summary>
    public static bool Offered(bool admin, bool inGroup, string? contactJid, bool? member) =>
        admin && inGroup && contactJid is { Length: > 0 } && member == false;

    /// <summary>The bar's words: <paramref name="name"/> is the card's name.</summary>
    public static (string Text, bool IsError) Notice(MemberAdded added, string name, Func<string, string> text)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var (key, error) = added switch
        {
            MemberAdded.Done => ("EngineAddedToGroup", false),
            MemberAdded.Already => ("EngineAddAlready", false),
            MemberAdded.Privacy => ("EngineAddPrivacy", true),
            MemberAdded.Left => ("EngineAddLeft", true),
            MemberAdded.Full => ("EngineAddFull", true),
            MemberAdded.Offline => ("EngineAddOffline", true),
            MemberAdded.NotAdmin => ("EngineAddNotAdmin", true),
            _ => ("EngineAddFailed", true),
        };
        return (string.Format(culture, text(key), name), error);
    }

    internal static MemberAdded Parse(string? name) => name switch
    {
        "done" => MemberAdded.Done,
        "already" => MemberAdded.Already,
        "privacy" => MemberAdded.Privacy,
        "left" => MemberAdded.Left,
        "full" => MemberAdded.Full,
        "offline" => MemberAdded.Offline,
        "notAdmin" => MemberAdded.NotAdmin,
        "failed" => MemberAdded.Failed,
        _ => throw new EngineException(EngineError.InvalidResponse, "add member"),
    };
}
