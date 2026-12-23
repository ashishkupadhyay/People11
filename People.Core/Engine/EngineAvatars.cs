using Microsoft.Extensions.Logging;

namespace People.Core.Engine;

/// <summary>
/// Profile photos of the new core's chats (plan-09 C3b). The core keeps them in the avatars folder,
/// a rebuildable cache (ARCH-DATA-15), and decides when WhatsApp is asked: at most once a day unless
/// WhatsApp said the photo changed. The app asks only for a chat on the screen, once per run, and
/// shows the new photo when the chat list reads the chat again.
/// </summary>
public sealed class EngineAvatars(IEngineClient engine, string folder, ILogger<EngineAvatars>? logger = null)
{
    /// <summary>Chats asked for this run, with the photo ID they had: a new ID is asked for again.</summary>
    private readonly HashSet<(long Chat, string? PhotoId)> _asked = [];
    private readonly Lock _lock = new();

    public string Folder { get; } = folder;

    /// <summary>
    /// The user's own photo: the one of the chat with themselves, as the chat list last read it. A
    /// voice note of theirs shows it, as on the phone (C3b retest). Null until that chat is read.
    /// </summary>
    public string? OwnPath { get; private set; }

    /// <summary>The chat list read <paramref name="row"/>: the user's own chat gives their photo.</summary>
    public void Read(ChatRow row)
    {
        if (row.Kind == ChatKind.Person && row.Person is { IsMe: true }) OwnPath = PathOf(row);
    }

    /// <summary>The photo's full path, or null; a name that isn't a plain file name is ignored.</summary>
    public string? PathOf(ChatRow row) =>
        row.Picture is { Length: > 0 } name && name == Path.GetFileName(name) && !name.Contains("..", StringComparison.Ordinal)
            ? Path.Combine(Folder, name)
            : null;

    /// <summary>The chat came into view: its photo is asked for when the core says it is due.</summary>
    public void Shown(ChatRow row)
    {
        if (!row.PictureDue || row.Kind == ChatKind.Broadcast) return;
        lock (_lock)
        {
            if (!_asked.Add((row.Id, row.AvatarId))) return;
        }
        _ = AskAsync(row.Id);
    }

    private async Task AskAsync(long chat)
    {
        try
        {
            await engine.PictureAsync(chat, Folder).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException or OperationCanceledException)
        {
            // Asked again next run; the kind of error only (SEC-LOG-01).
            logger?.LogInformation("A profile photo wasn't asked for: {Kind}", ex.GetType().Name);
        }
    }
}
