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
    /// <summary>The button shows at the top of a chat whose messages here all show, while the phone may have more.</summary>
    public static bool Offered(bool reachedOldest, bool phoneHasNoMore, bool asking) => reachedOldest && !phoneHasNoMore && !asking;

    /// <summary>
    /// The line under the button after a request: a resource key, or null when the messages say it. An
    /// answer with nothing new here says there is nothing older too.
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
