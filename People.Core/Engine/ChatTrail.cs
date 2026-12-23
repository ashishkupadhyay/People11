namespace People.Core.Engine;

/// <summary>
/// The chats a contact card's "Message" left, newest last (C3c, UX-CHAT-60): Back opens them again,
/// as on Android. Picking a chat in the list or closing the chat forgets them. Not thread-safe: the
/// list's view model uses it on the UI thread.
/// </summary>
public sealed class ChatTrail
{
    /// <summary>Following cards further than this forgets the oldest.</summary>
    public const int MaxSteps = 20;

    private readonly List<long> _chats = [];

    public bool HasAny => _chats.Count > 0;

    public int Count => _chats.Count;

    /// <summary>Remembers <paramref name="chat"/>, which "Message" leaves. Nothing for no chat or the newest again.</summary>
    public void Leave(long chat)
    {
        if (chat <= 0 || (_chats.Count > 0 && _chats[^1] == chat)) return;
        if (_chats.Count == MaxSteps) _chats.RemoveAt(0);
        _chats.Add(chat);
    }

    /// <summary>The chat to go back to, which it forgets; false when there is none.</summary>
    public bool TryBack(out long chat)
    {
        if (_chats.Count == 0)
        {
            chat = 0;
            return false;
        }
        chat = _chats[^1];
        _chats.RemoveAt(_chats.Count - 1);
        return true;
    }

    public void Clear() => _chats.Clear();
}