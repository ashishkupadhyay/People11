using System.Globalization;

namespace People.Core.Engine;

/// <summary>Who types in chat <paramref name="Chat"/> now (plan-09 D2), as the core heard it.</summary>
public sealed record ChatTyping(long Chat, IReadOnlyList<Typist> Who);

/// <summary><paramref name="Person"/> types, or records a voice note (<paramref name="Audio"/>).</summary>
public sealed record Typist(PersonRow Person, bool Audio);

/// <summary>
/// The one place that knows who types where (plan-09 D2). The core sends the whole list each time it
/// changes, and ends "typing…" itself when nothing more is heard, when a message comes or when the
/// connection goes, so this holds no timers. Nothing of it is stored or logged.
/// </summary>
public sealed class EngineTyping
{
    private readonly Lock _lock = new();
    private Dictionary<long, ChatTyping> _now = [];

    public EngineTyping(IEngineClient engine)
    {
        engine.TypingChanged += (_, chats) => Heard(chats);
    }

    /// <summary>The chats whose line changed, on a thread-pool thread.</summary>
    public event EventHandler<IReadOnlyCollection<long>>? Changed;

    /// <summary>Who types in <paramref name="chat"/>; null when nobody does.</summary>
    public ChatTyping? In(long chat)
    {
        lock (_lock) return _now.GetValueOrDefault(chat);
    }

    internal void Heard(IReadOnlyList<ChatTyping> chats)
    {
        var now = new Dictionary<long, ChatTyping>(chats.Count);
        foreach (var chat in chats)
        {
            if (chat.Who.Count > 0) now[chat.Chat] = chat;
        }
        HashSet<long> changed;
        lock (_lock)
        {
            changed = [.. _now.Keys, .. now.Keys];
            changed.RemoveWhere(chat => _now.GetValueOrDefault(chat) is { } before && now.GetValueOrDefault(chat) is { } after && Same(before, after));
            _now = now;
        }
        if (changed.Count > 0) Changed?.Invoke(this, changed);
    }

    private static bool Same(ChatTyping a, ChatTyping b) => a.Who.SequenceEqual(b.Who);

    /// <summary>
    /// The line in the chat's header and its row (UX-CHAT-95): "typing…" or "recording audio…" in a chat
    /// of two; in a group the name too, as on the phone, and how many when more than two type.
    /// </summary>
    public static string Line(ChatTyping typing, bool group, Func<string, string> text)
    {
        var who = typing.Who;
        if (!group || who.Count == 0) return text(who.Count > 0 && who[0].Audio ? "EngineRecording" : "EngineTyping");
        return who.Count switch
        {
            1 => Format(text(who[0].Audio ? "EngineRecordingOne" : "EngineTypingOne"), Name(who[0].Person)),
            2 => Format(text("EngineTypingTwo"), Name(who[0].Person), Name(who[1].Person)),
            _ => Format(text("EngineTypingMany"), who.Count),
        };
    }

    /// <summary>A saved contact by first name, as group previews have it; anyone else as a bubble names them.</summary>
    private static string Name(PersonRow person) =>
        person.Saved ? ChatRowText.ShortName(person) : ChatRowText.PersonName(person) ?? string.Empty;

    private static string Format(string format, params object[] values) => string.Format(CultureInfo.CurrentCulture, format, values);
}
