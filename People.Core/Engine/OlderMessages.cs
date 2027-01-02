namespace People.Core.Engine;

/// <summary>What a request for older messages from the phone came to (plan-09 E3), as the core answers it (<c>engine/session/older.rs</c>).</summary>
public enum OlderFromPhone
{
    /// <summary>Messages came; <see cref="OlderAnswer.Added"/> of them are new here.</summary>
    Got,
    /// <summary>The phone has nothing older.</summary>
    NothingOlder,
    /// <summary>The phone didn't answer in time.</summary>
    NoAnswer,
    /// <summary>A request for this chat waits already.</summary>
    Waiting,
    /// <summary>Too soon after the last one, or WhatsApp's limit for a minute or after many unanswered ones.</summary>
    TooSoon,
    /// <summary>Not connected: nothing was asked.</summary>
    Offline,
    /// <summary>The chat can't be asked about (a broadcast list).</summary>
    NoChat,
}

/// <param name="Added">Messages new in the store.</param>
public sealed record OlderAnswer(OlderFromPhone Kind, long Added = 0);

/// <summary>
/// "Get older messages from your phone" at the top of a chat (plan-09 E3, <c>UX-CHAT-45</c>): when it shows,
/// and the quiet line after a request. Only the user's click asks (<c>REL-SYNC-03</c>); the core keeps
/// WhatsApp's limits.
/// </summary>
public static class OlderMessages
{
    /// <summary>
    /// The pill shows at the top of a chat whose messages here all show, while the phone may have more; it
    /// stays while the phone is asked, with a ring (d17 test: one place for every state).
    /// </summary>
    public static bool Offered(bool reachedOldest, bool phoneHasNoMore) => reachedOldest && !phoneHasNoMore;

    /// <summary>
    /// A request too soon after the last, or while one waits: the app asks again once the gap is over
    /// instead of saying "wait" (d17 test). The core keeps the limits.
    /// </summary>
    public static bool AsksAgain(OlderAnswer answer) => answer.Kind is OlderFromPhone.Waiting or OlderFromPhone.TooSoon;

    /// <summary>The phone has nothing older: its words stay in the pill's place for good, not a button.</summary>
    public static bool Ends(OlderAnswer answer) => answer.Kind == OlderFromPhone.NothingOlder || answer is { Kind: OlderFromPhone.Got, Added: 0 };

    /// <summary>
    /// The words after a request, in the pill: a resource key, or null when the messages say it. An answer
    /// with nothing new here says there is nothing older too. Too soon is said only once asking again
    /// didn't help (the limit for a minute, or the pause after many unanswered requests).
    /// </summary>
    public static string? NoteKey(OlderAnswer answer) => answer.Kind switch
    {
        OlderFromPhone.Got => answer.Added > 0 ? null : "EngineOlderNone",
        OlderFromPhone.NothingOlder => "EngineOlderNone",
        OlderFromPhone.Offline => "EngineOlderOffline",
        OlderFromPhone.Waiting or OlderFromPhone.TooSoon => "EngineOlderTooSoon",
        _ => "EngineOlderNoAnswer",
    };

    internal static OlderFromPhone Parse(string? name) => name switch
    {
        "got" => OlderFromPhone.Got,
        "none" => OlderFromPhone.NothingOlder,
        "noAnswer" => OlderFromPhone.NoAnswer,
        "waiting" => OlderFromPhone.Waiting,
        "tooSoon" => OlderFromPhone.TooSoon,
        "offline" => OlderFromPhone.Offline,
        "noChat" => OlderFromPhone.NoChat,
        _ => throw new EngineException(EngineError.InvalidResponse, "older"),
    };
}
