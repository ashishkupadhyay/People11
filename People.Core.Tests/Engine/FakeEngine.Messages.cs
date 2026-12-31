using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>The fake core's messages, read the way <c>query/messages.rs</c> reads them. Made-up data.</summary>
internal sealed partial class FakeEngine
{
    private readonly Dictionary<long, Stored> _messages = [];
    private readonly List<(long Person, long Rev)> _renamed = [];
    private readonly Dictionary<long, long> _movedTo = [];
    private readonly Dictionary<long, (MessagePlace Read, long Unread)> _read = [];
    private readonly HashSet<long> _markedUnread = [];

    private sealed record Stored(long Chat, MessageRow Row, long Rev, bool Deleted);

    /// <summary>The chats marked read, in order.</summary>
    public List<(long Chat, MessagePlace UpTo)> MarkedRead { get; } = [];

    public int MessageChangeReads { get; private set; }

    /// <summary>Stores or replaces messages of <paramref name="chat"/> in one commit.</summary>
    public long PutMessages(long chat, bool tell, params MessageRow[] rows)
    {
        long rev;
        lock (_chats)
        {
            rev = ++_rev;
            foreach (var row in rows) _messages[row.Id] = new Stored(chat, row, rev, false);
        }
        if (tell) RevisionChanged?.Invoke(this, rev);
        return rev;
    }

    public void DeleteForMe(long id, bool tell = false) => Commit(tell, rev => _messages[id] = _messages[id] with { Rev = rev, Deleted = true });

    /// <summary>Rows that go without a trace, as when a chat is cleared.</summary>
    public void Clear(long chat, long upToTsMs, bool tell = false) =>
        Commit(tell, _ => { foreach (var id in _messages.Where(m => m.Value.Chat == chat && m.Value.Row.TsMs <= upToTsMs).Select(m => m.Key).ToArray()) _messages.Remove(id); });

    /// <summary>A person got another name: the rows that show them say so.</summary>
    public void Rename(long person, string name, bool tell = false) => Commit(tell, rev =>
    {
        _renamed.Add((person, rev));
        foreach (var (id, stored) in _messages.Where(m => m.Value.Row.Sender.Id == person).ToArray())
        {
            _messages[id] = stored with { Row = stored.Row with { Sender = stored.Row.Sender with { Name = name } } };
        }
    });

    public void MoveChat(long gone, long into, bool tell = false) => Commit(tell, _ => _movedTo[gone] = into);

    public void SetRead(long chat, MessagePlace read, long unread)
    {
        lock (_chats) _read[chat] = (read, unread);
    }

    /// <summary>Marked unread, as on the phone; reading the chat clears it.</summary>
    public void SetMarkedUnread(long chat)
    {
        lock (_chats) _markedUnread.Add(chat);
    }

    /// <summary>What the chat shows, read from scratch: its message IDs, oldest first.</summary>
    public long[] MessageTruth(long chat)
    {
        lock (_chats) return Visible(chat).Select(m => m.Id).ToArray();
    }

    public Task<ChatOpening?> OpenChatAsync(long chat, int count, CancellationToken ct = default)
    {
        lock (_chats)
        {
            if (_movedTo.TryGetValue(chat, out var into)) return Task.FromResult<ChatOpening?>(new ChatOpening(_rev, MessagePlace.Start, 0, [], into, [], false));
            var rows = Visible(chat);
            if (rows.Count == 0 && !_read.ContainsKey(chat) && !_messages.Values.Any(m => m.Chat == chat)) return Task.FromResult<ChatOpening?>(null);
            var (read, unread) = _read.GetValueOrDefault(chat);
            var newest = rows.TakeLast(count).ToArray();
            return Task.FromResult<ChatOpening?>(new ChatOpening(_rev, read, unread, [], null, newest, rows.Count > count, _markedUnread.Contains(chat), _drafts.GetValueOrDefault(chat),
                Admin: Admin, CanPin: CanPinHere, Pins: _pins.TryGetValue(chat, out var pins) ? pins.Pins : []));
        }
    }

    public Task<MessagePage> ReadMessagesAsync(long chat, MessagePart part, MessagePlace place, int count, CancellationToken ct = default)
    {
        MessagePage page;
        lock (_chats)
        {
            var rows = Visible(chat);
            var picked = part == MessagePart.Before
                ? rows.Where(r => r.Place < place).TakeLast(count + 1).ToArray()
                : rows.Where(r => r.Place >= place).Take(count + 1).ToArray();
            var more = picked.Length > count;
            var messages = part == MessagePart.Before ? picked.TakeLast(count).ToArray() : picked.Take(count).ToArray();
            page = new MessagePage(_rev, messages, more);
        }
        AfterPageRead?.Invoke();
        return Task.FromResult(page);
    }

    public Task<MessageChanges> ReadMessageChangesAsync(long chat, MessagePlace from, long rev, CancellationToken ct = default)
    {
        lock (_chats)
        {
            MessageChangeReads++;
            ThrowIfStopped();
            var inWindow = _messages.Values.Where(m => m.Chat == chat && m.Row.Place >= from && m.Rev > rev).ToArray();
            var changed = inWindow.Where(m => !m.Deleted).Select(m => m.Row).OrderBy(r => r.Place).ToArray();
            var gone = inWindow.Where(m => m.Deleted).Select(m => m.Row.Id).ToArray();
            var count = Visible(chat).Count(r => r.Place >= from);
            var people = _renamed.Where(r => r.Rev > rev).Select(r => r.Person).ToArray();
            var pinsChanged = _pins.TryGetValue(chat, out var pins) && pins.Rev > rev;
            return Task.FromResult(new MessageChanges(_rev, changed, gone, count, people, _movedTo.TryGetValue(chat, out var into) ? into : null,
                Pins: pinsChanged ? pins.Pins : null));
        }
    }

    public Task<byte[]?> ReadThumbnailAsync(long message, CancellationToken ct = default) =>
        Task.FromResult<byte[]?>(message % 2 == 0 ? [1, 2, 3] : null);

    public event EventHandler<DownloadProgress>? DownloadProgressed;

    /// <summary>Downloads asked for: the message and the folder.</summary>
    public List<(long Message, string Folder)> Downloads { get; } = [];

    public List<long> Cancelled { get; } = [];

    /// <summary>What the next download ends with: an error, or a file named after the message.</summary>
    public EngineError? FailNextDownload { get; set; }

    /// <summary>Downloads the user asked to try again, by message.</summary>
    public List<long> AskedAgain { get; } = [];

    public Task<string> DownloadAsync(long message, string folder, bool again = false, CancellationToken ct = default)
    {
        Downloads.Add((message, folder));
        if (again) AskedAgain.Add(message);
        if (FailNextDownload is { } error)
        {
            FailNextDownload = null;
            return Task.FromException<string>(new EngineException(error));
        }
        DownloadProgressed?.Invoke(this, new DownloadProgress(message, 1, 2));
        return Task.FromResult(Path.Combine(folder, $"{message}.jpg"));
    }

    /// <summary>Voice notes marked played, by message.</summary>
    public List<long> Played { get; } = [];

    public Task<bool> MarkPlayedAsync(long message, CancellationToken ct = default)
    {
        if (Played.Contains(message)) return Task.FromResult(false);
        Played.Add(message);
        return Task.FromResult(true);
    }

    /// <summary>Larger previews asked for, by message.</summary>
    public List<long> Previews { get; } = [];

    public Task<string> PreviewAsync(long message, string folder, CancellationToken ct = default)
    {
        Previews.Add(message);
        return Task.FromResult(Path.Combine(folder, $"{message}.preview.jpg"));
    }

    /// <summary>Each of the user's messages' info (D3), by message ID; others have none.</summary>
    public Dictionary<long, MessageInfo> Infos { get; } = [];

    public Task<MessageInfo?> MessageInfoAsync(long message, CancellationToken ct = default) =>
        Task.FromResult(Infos.TryGetValue(message, out var info) ? info : null);

    /// <summary>Each chat's downloaded files; freeing one empties it and is written down.</summary>
    public Dictionary<long, ChatMedia> ChatFiles { get; } = [];

    public List<long> Freed { get; } = [];

    public Task<ChatMedia> ChatMediaAsync(long chat, CancellationToken ct = default) =>
        Task.FromResult(ChatFiles.TryGetValue(chat, out var media) ? media : new ChatMedia(0, 0));

    public Task<ChatMedia> FreeChatMediaAsync(long chat, string folder, CancellationToken ct = default)
    {
        Freed.Add(chat);
        var media = ChatFiles.TryGetValue(chat, out var had) ? had : new ChatMedia(0, 0);
        ChatFiles[chat] = new ChatMedia(0, 0);
        return Task.FromResult(media);
    }

    /// <summary>Frames the app said it kept: message and bytes. <see cref="VideoGone"/> answers false.</summary>
    public List<(long Message, long Bytes)> FramesKept { get; } = [];

    public bool VideoGone { get; set; }

    public Task<bool> FrameKeptAsync(long message, long bytes, string folder, CancellationToken ct = default)
    {
        FramesKept.Add((message, bytes));
        return Task.FromResult(!VideoGone);
    }

    /// <summary>Profile photos asked for, by chat; <see cref="PictureFiles"/> answers.</summary>
    public List<long> Pictures { get; } = [];

    public Dictionary<long, string> PictureFiles { get; } = [];

    public Task<string?> PictureAsync(long chat, string folder, CancellationToken ct = default)
    {
        Pictures.Add(chat);
        return Task.FromResult(PictureFiles.TryGetValue(chat, out var name) ? Path.Combine(folder, name) : null);
    }

    /// <summary>People whose photos were asked for, by JID; <see cref="PersonPhotos"/> answers.</summary>
    public List<string> PeopleAsked { get; } = [];

    public Dictionary<string, PersonPhoto> PersonPhotos { get; } = [];

    /// <summary>The next person's photo fails with this.</summary>
    public EngineError? PersonPhotoFails { get; set; }

    public Task<PersonPhoto> PersonPhotoAsync(string jid, string folder, CancellationToken ct = default)
    {
        PeopleAsked.Add(jid);
        if (PersonPhotoFails is { } error)
        {
            PersonPhotoFails = null;
            return Task.FromException<PersonPhoto>(new EngineException(error, "person photo"));
        }
        return Task.FromResult(PersonPhotos.TryGetValue(jid, out var photo) ? photo : new PersonPhoto(null, null));
    }

    public bool CancelDownload(long message)
    {
        Cancelled.Add(message);
        return true;
    }

    public Task<bool> MarkReadAsync(long chat, MessagePlace upTo, CancellationToken ct = default)
    {
        lock (_chats)
        {
            MarkedRead.Add((chat, upTo));
            var (read, _) = _read.GetValueOrDefault(chat);
            var marked = _markedUnread.Remove(chat);
            if (upTo <= read && !marked) return Task.FromResult(false);
            _read[chat] = (upTo > read ? upTo : read, 0);
            return Task.FromResult(true);
        }
    }

    /// <summary>A made-up text message. Sender 0 is the user.</summary>
    public static MessageRow Msg(long id, long tsMs, long sender = 7, string? text = null, MessageKind kind = MessageKind.Text) =>
        new(id, $"W{id}", tsMs, TimeSource.WhatsApp, kind, text ?? $"text {id}", null, null, null, 0, MessageAck.Server, null, 0, 0,
            false, false, false, new PersonRow(sender, sender == 0 ? null : $"49{sender:D6}@s.whatsapp.net", $"Person {sender}", true), null, null, null, []);

    private List<MessageRow> Visible(long chat) =>
        _messages.Values.Where(m => m.Chat == chat && !m.Deleted).Select(m => m.Row).OrderBy(r => r.Place).ToList();

    private void Commit(bool tell, Action<long> change)
    {
        long rev;
        lock (_chats)
        {
            rev = ++_rev;
            change(rev);
        }
        if (tell) RevisionChanged?.Invoke(this, rev);
    }
}
