using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// Changes to a message from its menu (plan-09 D2b): react, edit, star, pin and delete, which items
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

    public bool CanStar(MessageItemViewModel item) => Changeable(item);

    public bool CanPin(MessageItemViewModel item) =>
        InChat && _store is { CanPin: true } && Changeable(item) && item.Row!.Kind != MessageKind.ViewOnce;

    /// <summary>The message is one of the chat's pins now.</summary>
    public bool IsPinned(MessageItemViewModel item) => item.Row is { } row && Pins.Any(pin => pin.Id == row.Id);

    /// <summary>For everyone: the user's own, or anyone's for a group's admin. WhatsApp's refusal is the time limit.</summary>
    public bool CanDeleteForEveryone(MessageItemViewModel item) =>
        InChat && Changeable(item) && item.Row is { } row && (row.IsMine || IsGroup && _store is { Admin: true });

    public bool CanDeleteForMe(MessageItemViewModel item) => !item.IsNotice && item.Row is { IsDeleting: false, SendError: null };

    /// <summary>The user's own reaction on the message, if any.</summary>
    public static string? OwnReaction(MessageItemViewModel item) => item.Row?.Reactions.FirstOrDefault(reaction => reaction.Sender.IsMe)?.Emoji;

    /// <summary>React with <paramref name="emoji"/>; the user's own reaction again takes it away, as on the phone.</summary>
    public Task ReactAsync(MessageItemViewModel item, string emoji)
    {
        if (!CanReactTo(item)) return Task.CompletedTask;
        var shown = OwnReaction(item) == emoji ? string.Empty : emoji;
        return ChangeAsync(item, ChangeKind.React, id => _engine.ReactAsync(id, shown));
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

    public Task StarAsync(MessageItemViewModel item) =>
        CanStar(item) ? ChangeAsync(item, ChangeKind.Star, id => _engine.StarAsync(id, !item.Row!.Starred)) : Task.CompletedTask;

    /// <summary>"Pin" for <paramref name="durationS"/>; a fourth replaces the oldest, which the dialog said.</summary>
    public Task PinAsync(MessageItemViewModel item, long durationS) =>
        CanPin(item) ? ChangeAsync(item, ChangeKind.Pin, id => _engine.PinAsync(id, durationS)) : Task.CompletedTask;

    public Task UnpinAsync(long message) => Change(message, ChangeKind.Unpin, () => _engine.UnpinAsync(message));

    /// <summary>
    /// Delete for <paramref name="scope"/>, after the scope dialog (UX-CTRL-04). For everyone it shows
    /// "Deleting…" until WhatsApp has it; for the user it goes at once, and the bar offers Undo (UX-CTRL-06).
    /// </summary>
    public async Task DeleteAsync(MessageItemViewModel item, DeleteScope scope)
    {
        if (item.Row is not { } row) return;
        if (scope == DeleteScope.Everyone && !CanDeleteForEveryone(item) || scope == DeleteScope.Me && !CanDeleteForMe(item)) return;
        var kind = scope == DeleteScope.Everyone ? ChangeKind.DeleteForEveryone : ChangeKind.DeleteForMe;
        if (await Change(row.Id, kind, () => _engine.DeleteAsync(row.Id, scope, scope == DeleteScope.Me ? UndoHoldMs : 0)) && scope == DeleteScope.Me)
        {
            ChangeNoticed?.Invoke(this, new ChangeNotice(Text("EngineDeletedForYou"), Undo: row.Id));
        }
    }

    /// <summary>The bar's Undo (<paramref name="undo"/>), or the bar closed without it: the delete goes now.</summary>
    public async Task EndUndoAsync(long message, bool undo)
    {
        try
        {
            await _engine.UndoDeleteAsync(message, undo);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            // The core holds it for its own time and then lets it go.
            _logger?.LogInformation("Undo of a delete failed: {Kind}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
        }
    }

    private Task ChangeAsync(MessageItemViewModel item, ChangeKind kind, Func<long, Task<bool>> change) =>
        item.Row is { } row ? Change(row.Id, kind, () => change(row.Id)) : Task.CompletedTask;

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
        // Only the open chat's: elsewhere the message simply shows as it was (REL-SEND-05).
        if (refused.LastOrDefault(change => change.Chat == ChatId) is { } shown)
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
        _ => "EngineRefusedUnpin",
    });
}

/// <summary>The conversation bar's words after a change (UX-CTRL-08): with Undo for a delete for me (its message), or an error.</summary>
public sealed record ChangeNotice(string Text, long Undo = 0, bool IsError = false);
