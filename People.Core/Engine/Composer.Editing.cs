using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace People.Core.Engine;

/// <summary>
/// Editing a sent text in the message box (plan-09 D2b, UX-CHAT-43, as on Android): the box holds the
/// message's words, Enter or Save keeps the new ones, Esc or the strip's close button ends it without
/// saving. The draft that was in the box waits and comes back after; nothing typed while editing is
/// a draft, a "typing…" or a link preview. The core keeps WhatsApp's time for edits and says when it
/// is over. UI thread.
/// </summary>
public sealed partial class Composer
{
    /// <summary>The draft and its reply while a message is edited.</summary>
    private (string Text, MessageRow? Quoted)? _beforeEdit;

    /// <summary>The message being edited: the strip above the box shows it, and Send is Save.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(CanRecord))]
    public partial MessageRow? Editing { get; private set; }

    public bool IsEditing => Editing is not null;

    /// <summary>How an edit ended once the core had it; an <see cref="EngineException"/>'s error when it couldn't.</summary>
    public event EventHandler<(EditResult? Result, EngineError? Error)>? EditEnded;

    /// <summary>"Edit" on the user's text <paramref name="message"/>: its words go into the box. False where the user can't write.</summary>
    public bool StartEdit(MessageRow message)
    {
        if (!CanWrite || message.Text is null) return false;
        if (Editing is null) _beforeEdit = (Text, Replying);
        // A draft save that waits goes on: it holds the words from before the edit.
        StopTyping();
        DropLink();
        Problem = null;
        Set(message.Text, null);
        Editing = message;
        return true;
    }

    /// <summary>Esc or the strip's close button: the edit ends unsaved, and the draft is back.</summary>
    public void CancelEdit()
    {
        if (Editing is null) return;
        Editing = null;
        var before = _beforeEdit;
        _beforeEdit = null;
        Set(before?.Text ?? string.Empty, before?.Quoted);
    }

    /// <summary>Save: the new words go to the core, the draft comes back at once.</summary>
    private async Task SaveEditAsync()
    {
        if (Editing is not { } message) return;
        var text = Text.Trim();
        CancelEdit();
        if (text.Length == 0 || text == message.Text?.Trim()) return;
        try
        {
            var result = await engine.EditAsync(message.Id, text);
            if (result != EditResult.Done) logger?.LogInformation("An edit wasn't taken: {Result}", result);
            EditEnded?.Invoke(this, (result, null));
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            var error = ex is EngineException engineError ? engineError.Error : EngineError.NotStarted;
            logger?.LogWarning("An edit wasn't stored: {Error}", error);
            EditEnded?.Invoke(this, (null, error));
        }
    }
}
