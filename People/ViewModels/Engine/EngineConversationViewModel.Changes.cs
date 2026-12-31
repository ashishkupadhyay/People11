using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// Changes to a message from its menu (plan-09 D2b): react, edit, star, pin and delete, and Keep and
/// Unkeep on a disappearing message (E2), which items
/// show for which message, and the conversation bar's words after them (UX-CTRL-08): "Message deleted
/// for you" with Undo, and what WhatsApp refused (REL-SEND-05). Each change shows at once from the
/// core's store; this part asks for it and says what went wrong.
/// </summary>
public sealed partial class EngineConversationViewModel
{
    /// <summary>
    /// How long the core holds a delete for me for its Undo at most. The bar closes sooner (its own
    /// time, which Windows' notification time can lengthen) and then lets it go at once.
    /// </summary>
    private const long UndoHoldMs = 60_000;

    /// <summary>What the conversation bar says after a change; <see cref="ChangeNotice.Undo"/> offers Undo.</summary>
    public event EventHandler<ChangeNotice>? ChangeNoticed;

    private void WatchChanges()
    {
        _engine.ChangeRefused += OnChangeRefused;
        Composer.EditEnded += OnEditEnded;
    }

    /// <summary>A message the user's changes can reach: there, not a notice, not deleted or deleting, nor waiting for its copy.</summary>
    private static bool Changeable(MessageItemViewModel item) =>
        !item.IsNotice && item.Row is { Revoked: false, IsDeleting: false, SendError: null } row
        && row.Kind is not (MessageKind.Missing or MessageKind.System or MessageKind.Unsupported or MessageKind.Undecryptable);

    /// <summary>The user is still in the chat: they can't change messages in a group they left.</summary>
    private bool InChat => ChatId != 0 && Composer.Writing != ChatWriting.NotMember;

    public bool CanReactTo(MessageItemViewModel item) => InChat && Changeable(item) && item.Row!.Kind != MessageKind.ViewOnce;

    /// <summary>The user's own text, while WhatsApp offers Edit (its own setting, from the server).</summary>
    public bool CanEdit(MessageItemViewModel item) =>
        Composer.CanWrite && Changeable(item) && item.Row is { IsMine: true, Kind: MessageKind.Text } row
        && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - row.TsMs < (_store?.EditLimitS ?? 0) * 1000;

    /// <summary>A grid's menu acts on the whole album (joined-build test, as on the phone): each of its photos and videos.</summary>
    public bool CanStar(MessageItemViewModel item) => item.IsAlbum ? item.Members.All(Changeable) : Changeable(item);

    /// <summary>
    /// A disappearing message not kept: the phone offers Keep there, not Star (Ashish, 27 Dec), so the
    /// menu has no Star; one starred before keeps its Unstar.
    /// </summary>
    public static bool Disappears(MessageItemViewModel item) => item.Members.Any(member => member.Row is { ExpiresMs: > 0, Kept: false });

    /// <summary>
    /// Keep (E2, `UX-CHAT-102`): a disappearing message whose time isn't up and that isn't kept, in Star's
    /// place, as the phone offers it to anyone in the chat. One whose keep isn't known (`UX-CHAT-101`) shows
    /// Keep too. Not on a grid until the phone shows what it offers there. The core checks the rest, as
    /// a keep its sender undid (`keeps.rs`), and says no where it doesn't allow it.
    /// </summary>
    public bool CanKeep(MessageItemViewModel item) =>
        InChat && !item.IsAlbum && Changeable(item) && item.Row is { ExpiresMs: > 0, Kept: false } row
        && row.ExpiresMs > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>
    /// Unkeep: any kept message, whoever sent or kept it, as the phone offers it (31 Dec, the tester's phone,
    /// in a group and in a chat of two); the core checks WhatsApp's time for it.
    /// </summary>
    public bool CanUnkeep(MessageItemViewModel item) =>
        InChat && !item.IsAlbum && Changeable(item) && item.Row is { Kept: true };

    /// <summary>Keep (<paramref name="kept"/>) or Unkeep, shown at once; a refusal puts it back and the bar says so.</summary>
    public Task KeepAsync(MessageItemViewModel item, bool kept) =>
        (kept ? CanKeep(item) : CanUnkeep(item))
            ? ChangeAsync(item, kept ? ChangeKind.Keep : ChangeKind.Unkeep, id => _engine.KeepAsync(id, kept))
            : Task.CompletedTask;

    /// <summary>Starred: the message, or for a grid every photo and video of it, as the phone's Unstar shows.</summary>
    public static bool IsStarred(MessageItemViewModel item) => item.Members.All(member => member.Row?.Starred == true);

    public bool CanPin(MessageItemViewModel item) =>
        InChat && _store is { CanPin: true } && Changeable(item) && item.Row!.Kind != MessageKind.ViewOnce;

    /// <summary>The message is one of the chat's pins now; for a grid, its whole album.</summary>
    public bool IsPinned(MessageItemViewModel item) => item.IsAlbum ? AlbumPinOf(item) is not null : item.Row is { } row && Pins.Any(pin => pin.Id == row.Id);

    /// <summary>The pin of the whole album a grid shows, if it is pinned.</summary>
    private PinnedRow? AlbumPinOf(MessageItemViewModel grid) =>
        Pins.FirstOrDefault(pin => pin.Album is not null && grid.Members.Any(member => member.Row is { } row && pin.Covers(row.Id)));

    /// <summary>
    /// For everyone: the user's own within <see cref="DeleteLimits.ForEveryoneMs"/> of being sent, as on the
    /// phone (Ashish, 29 Dec), or anyone's for a group's admin (its limit wasn't tested: unchanged). A grid's
    /// limit counts from the grid's own time. Asked when the menu opens and again when the dialog is confirmed.
    /// </summary>
    public bool CanDeleteForEveryone(MessageItemViewModel item)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var sentMs = item.Row?.TsMs ?? 0;
        return item.Members.All(member =>
            InChat && Changeable(member) && member.Row is { } row
            && (row.IsMine && DeleteLimits.MayDeleteForEveryone(row.Ack, sentMs, now) || IsGroup && _store is { Admin: true } && !row.IsMine));
    }

    /// <summary>
    /// The user's own message, or a grid's photos and videos, that wasn't sent: a cancelled or failed
    /// upload too (d9 retest). Its menu has Try again and Delete, which takes it off this PC only with
    /// the copies People made, and no Reply (UX-CHAT-29).
    /// </summary>
    public static IReadOnlyList<MessageItemViewModel> NotSent(MessageItemViewModel item) => item.Members.Where(member => member.IsNotSent).ToList();

    /// <summary>Try again (<paramref name="again"/>) or Delete on every one of <see cref="NotSent"/>.</summary>
    public async Task UnsentAllAsync(MessageItemViewModel item, bool again)
    {
        foreach (var member in NotSent(item)) await UnsentAsync(member, again);
    }

    public bool CanDeleteForMe(MessageItemViewModel item) => !item.IsNotice && item.Members.All(member => member.Row is { IsDeleting: false, SendError: null });

    /// <summary>The user's own reaction on the message, or on the whole grid for an album bubble, if any.</summary>
    public static string? OwnReaction(MessageItemViewModel item) =>
        item.IsAlbum ? ConversationAlbums.OwnGridReaction(AlbumRows(item))
        : item.Row?.Reactions.FirstOrDefault(reaction => reaction.Sender.IsMe)?.Emoji;

    private static List<MessageRow> AlbumRows(MessageItemViewModel item) =>
        item.Members.Select(member => member.Row).OfType<MessageRow>().ToList();

    /// <summary>
    /// React with <paramref name="emoji"/>; the user's own reaction again takes it away, as on the phone.
    /// A grid's reaction is the whole album's, on its header, as the phone reacts to a grid (d9 retest).
    /// </summary>
    public Task ReactAsync(MessageItemViewModel item, string emoji)
    {
        if (!CanReactTo(item)) return Task.CompletedTask;
        var shown = OwnReaction(item) == emoji ? string.Empty : emoji;
        return item.IsAlbum
            ? ChangeAsync(item, ChangeKind.React, id => _engine.ReactAlbumAsync(id, shown))
            : ChangeAsync(item, ChangeKind.React, id => _engine.ReactAsync(id, shown));
    }

    /// <summary>The bubble being edited: a read-only copy shows above the blurred list, next to the box (UX-CHAT-43).</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial MessageItemViewModel? EditedItem { get; private set; }

    /// <summary>"Edit": the box takes the words (UX-CHAT-43). False when it can't be edited.</summary>
    public bool StartEdit(MessageItemViewModel item)
    {
        if (!CanEdit(item) || !Composer.StartEdit(item.Row!)) return false;
        EditedItem = item;
        return true;
    }

    /// <summary>Star or Unstar; a grid's photos and videos all take the one state (Unstar when all are starred).</summary>
    public async Task StarAsync(MessageItemViewModel item)
    {
        if (!CanStar(item)) return;
        var starred = !IsStarred(item);
        foreach (var member in item.Members.Where(member => member.Row?.Starred != starred).ToList())
        {
            if (!await ChangeAsync(member, ChangeKind.Star, id => _engine.StarAsync(id, starred))) return;
        }
    }

    /// <summary>"Pin" for <paramref name="durationS"/>; a fourth replaces the oldest, which the dialog said. A grid pins its whole album.</summary>
    public Task PinAsync(MessageItemViewModel item, long durationS) =>
        !CanPin(item) ? Task.CompletedTask
        : item.IsAlbum ? ChangeAsync(item, ChangeKind.Pin, id => _engine.PinAlbumAsync(id, durationS))
        : ChangeAsync(item, ChangeKind.Pin, id => _engine.PinAsync(id, durationS));

    public Task UnpinAsync(long message) => Change(message, ChangeKind.Unpin, () => _engine.UnpinAsync(message));

    /// <summary>Unpin from the menu: the message, or a grid's whole album.</summary>
    public Task UnpinAsync(MessageItemViewModel item) =>
        (item.IsAlbum ? AlbumPinOf(item)?.Id : item.Row?.Id) is long id and > 0 ? UnpinAsync(id) : Task.CompletedTask;

    /// <summary>
    /// Delete for <paramref name="scope"/>, after the scope dialog (UX-CTRL-04). For everyone it shows
    /// "Deleting…" until WhatsApp has it; for the user it goes at once, and the bar offers Undo (UX-CTRL-06).
    /// </summary>
    public async Task DeleteAsync(MessageItemViewModel item, DeleteScope scope)
    {
        if (scope == DeleteScope.Everyone && !CanDeleteForEveryone(item) || scope == DeleteScope.Me && !CanDeleteForMe(item)) return;
        var kind = scope == DeleteScope.Everyone ? ChangeKind.DeleteForEveryone : ChangeKind.DeleteForMe;
        // A grid: each of its photos and videos, and one Undo for them all.
        var deleted = new List<long>();
        foreach (var row in item.Members.Select(member => member.Row).OfType<MessageRow>().ToList())
        {
            if (!await Change(row.Id, kind, () => _engine.DeleteAsync(row.Id, scope, scope == DeleteScope.Me ? UndoHoldMs : 0))) break;
            deleted.Add(row.Id);
        }
        if (scope == DeleteScope.Me && deleted.Count > 0)
        {
            ChangeNoticed?.Invoke(this, new ChangeNotice(Text("EngineDeletedForYou"), Undo: deleted));
        }
    }

    /// <summary>The bar's Undo (<paramref name="undo"/>), or the bar closed without it: the delete goes now.</summary>
    public async Task EndUndoAsync(IReadOnlyList<long> messages, bool undo)
    {
        try
        {
            foreach (var message in messages) await _engine.UndoDeleteAsync(message, undo);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            // The core holds it for its own time and then lets it go.
            _logger?.LogInformation("Undo of a delete failed: {Kind}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
        }
    }

    private Task<bool> ChangeAsync(MessageItemViewModel item, ChangeKind kind, Func<long, Task<bool>> change) =>
        item.Row is { } row ? Change(row.Id, kind, () => change(row.Id)) : Task.FromResult(false);

    /// <summary>One change asked of the core; false when it wasn't taken, which the bar says.</summary>
    private async Task<bool> Change(long message, ChangeKind kind, Func<Task<bool>> change)
    {
        try
        {
            if (await change()) return true;
            _logger?.LogInformation("A change wasn't taken: {Kind}", kind);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            _logger?.LogWarning("A change wasn't stored: {Kind}, {Error}", kind, (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
        }
        ChangeNoticed?.Invoke(this, new ChangeNotice(RefusedText(kind), IsError: true));
        return false;
    }

    /// <summary>The core's thread: WhatsApp refused changes, and what was there is back.</summary>
    private void OnChangeRefused(object? sender, IReadOnlyList<ChangeRefusal> refused) => _dispatcher.Enqueue(() =>
    {
        // Only the open chat's: elsewhere the message simply shows as it was (REL-SEND-05). A change
        // to a chat is the chat list's to tell (E1).
        if (refused.LastOrDefault(change => change.Chat == ChatId && !change.IsChatChange) is { } shown)
        {
            ChangeNoticed?.Invoke(this, new ChangeNotice(RefusedText(shown.Kind), IsError: true));
        }
    });

    private void OnEditEnded(object? sender, (EditResult? Result, EngineError? Error) ended)
    {
        var words = ended switch
        {
            (EditResult.Done or EditResult.BadText, _) => null,
            (EditResult.TooLate, _) => Text("EngineEditTooLate"),
            (_, EngineError.TooLong) => Text("EngineSendTooLong"),
            _ => RefusedText(ChangeKind.Edit),
        };
        if (words is not null) ChangeNoticed?.Invoke(this, new ChangeNotice(words, IsError: true));
    }

    private static string RefusedText(ChangeKind kind) => Text(kind switch
    {
        ChangeKind.React => "EngineRefusedReact",
        ChangeKind.Edit => "EngineRefusedEdit",
        ChangeKind.DeleteForEveryone => "EngineRefusedDeleteForEveryone",
        ChangeKind.DeleteForMe => "EngineRefusedDeleteForMe",
        ChangeKind.Star => "EngineRefusedStar",
        ChangeKind.Pin => "EngineRefusedPin",
        ChangeKind.Keep => "EngineRefusedKeep",
        ChangeKind.Unkeep => "EngineRefusedUnkeep",
        _ => "EngineRefusedUnpin",
    });
}

/// <summary>
/// The conversation bar's words after a change (UX-CTRL-08): with Undo for a delete for me (its
/// messages, a grid's several), or an error. <paramref name="Saved"/>: a file Save all made, so the
/// bar has "Open folder", which shows it in its folder (d9 retest).
/// </summary>
public sealed record ChangeNotice(string Text, IReadOnlyList<long>? Undo = null, bool IsError = false, string? Saved = null)
{
    public bool CanUndo => Undo is { Count: > 0 };
}
