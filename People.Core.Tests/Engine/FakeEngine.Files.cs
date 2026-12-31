using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>The fake core's file sending (plan D4b), as <c>outgoing.rs</c> does it: stored at once, uploading. Made-up data.</summary>
internal sealed partial class FakeEngine
{
    private int _nextAlbum;

    /// <summary>The files sent, in order: their chat and what the app gave.</summary>
    public List<(long Chat, OutgoingFile File)> FilesSent { get; } = [];

    /// <summary>The albums made, in order: their chat and counts.</summary>
    public List<(long Chat, int Images, int Videos)> Albums { get; } = [];

    /// <summary>Cancel on uploads, in order.</summary>
    public List<long> UploadsCancelled { get; } = [];

    /// <summary>What Cancel answers: true stopped, false too late, null nothing on its way.</summary>
    public bool? CancelAnswer { get; set; } = true;

    /// <summary>The next file's send fails with this.</summary>
    public EngineError? FailNextFile { get; set; }

    public MediaLimits Limits { get; set; } = MediaLimits.Fallback;

    public event EventHandler<UploadProgress>? UploadProgressed;

    /// <summary>The core reported how far an upload got.</summary>
    public void Uploaded(UploadProgress progress) => UploadProgressed?.Invoke(this, progress);

    public Task<long> SendMediaAsync(long chat, OutgoingFile file, string folder, CancellationToken ct = default)
    {
        if (FailNextFile is { } error)
        {
            FailNextFile = null;
            throw new EngineException(error, "send file");
        }
        long id;
        lock (_chats)
        {
            id = ++_nextSent;
            FilesSent.Add((chat, file));
        }
        var kind = file.Kind switch
        {
            OutgoingKind.Image => MessageKind.Image,
            OutgoingKind.Video => MessageKind.Video,
            OutgoingKind.Audio => MessageKind.Audio,
            OutgoingKind.Voice => MessageKind.Voice,
            _ => MessageKind.Document,
        };
        var media = new MediaRow(MediaState.Here, false, "application/octet-stream", file.FileName, 1000, file.Width, file.Height,
            file.DurationMs, null, $"{id}.bin", Uploading: true);
        var row = Msg(id, SendTsMs, sender: 0, kind: kind) with
        {
            Text = null, Caption = file.Caption, Media = media, Ack = MessageAck.Pending, TsSource = TimeSource.ThisPc,
        };
        PutMessages(chat, tell: true, row);
        return Task.FromResult(id);
    }

    /// <summary>Photos and videos stored before their copies, in order: their chat, message and what the app gave.</summary>
    public List<(long Chat, long Id, OutgoingFile File)> FilesStarted { get; } = [];

    /// <summary>What the next <see cref="MediaReadyAsync"/> answers: false as if the user deleted it meanwhile.</summary>
    public bool ReadyAnswer { get; set; } = true;

    public Task<long> StartMediaAsync(long chat, OutgoingFile file, string folder, CancellationToken ct = default)
    {
        long id;
        lock (_chats)
        {
            id = ++_nextSent;
            FilesStarted.Add((chat, id, file));
        }
        var media = new MediaRow(MediaState.Here, false, "application/octet-stream", null, null, file.Width, file.Height,
            null, null, $"{id}.bin", Uploading: true);
        var row = Msg(id, SendTsMs, sender: 0, kind: file.Kind == OutgoingKind.Video ? MessageKind.Video : MessageKind.Image) with
        {
            Text = null, Caption = file.Caption, Media = media, Ack = MessageAck.Pending, TsSource = TimeSource.ThisPc,
        };
        PutMessages(chat, tell: true, row);
        return Task.FromResult(id);
    }

    /// <summary>The file comes as <see cref="SendMediaAsync"/>'s would: in <see cref="FilesSent"/>, under the started message's chat.</summary>
    public Task<bool> MediaReadyAsync(long message, OutgoingFile file, string folder, CancellationToken ct = default)
    {
        if (FailNextFile is { } error)
        {
            FailNextFile = null;
            throw new EngineException(error, "file ready");
        }
        lock (_chats)
        {
            var started = FilesStarted.Single(start => start.Id == message);
            FilesSent.Add((started.Chat, file with { Album = started.File.Album, Quoted = started.File.Quoted }));
        }
        return Task.FromResult(ReadyAnswer);
    }

    /// <summary>HD copies made after their message went on its way, in the order they came, with how many files had gone by then.</summary>
    public List<(long Id, HdCopy Hd, int FilesSentBefore)> HdCopiesSent { get; } = [];

    /// <summary>What the next <see cref="HdReadyAsync"/> answers: false as if the message can't take one any more.</summary>
    public bool HdAnswer { get; set; } = true;

    public Task<bool> HdReadyAsync(long message, HdCopy hd, string folder, CancellationToken ct = default)
    {
        lock (_chats)
        {
            HdCopiesSent.Add((message, hd, FilesSent.Count));
        }
        return Task.FromResult(HdAnswer);
    }

    /// <summary>What <see cref="WhereTakenAsync"/> answers for a file, by its path; Nowhere for the rest.</summary>
    public Dictionary<string, WhereTaken> Places { get; } = [];

    public Task<WhereTaken> WhereTakenAsync(string path, CancellationToken ct = default) =>
        Task.FromResult(Places.TryGetValue(path, out var where) ? where : WhereTaken.Nowhere);

    public Task<string> NewAlbumAsync(long chat, int images, int videos, CancellationToken ct = default)
    {
        lock (_chats) Albums.Add((chat, images, videos));
        return Task.FromResult($"3EB0ALBUM{Interlocked.Increment(ref _nextAlbum)}");
    }

    public Task<bool?> CancelUploadAsync(long message, CancellationToken ct = default)
    {
        lock (_chats) UploadsCancelled.Add(message);
        return Task.FromResult(CancelAnswer);
    }

    public Task<MediaLimits> MediaLimitsAsync(CancellationToken ct = default) => Task.FromResult(Limits);
}
