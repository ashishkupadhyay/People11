using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// Replies (plan-09 D2, UX-CHAT-18 and 23): which messages can be answered, and the bar above the box
/// that shows the answered one, in the words a bubble's quote uses. The <see cref="Composer"/> keeps
/// it, as part of the draft; this part only puts it into words.
/// </summary>
public sealed partial class EngineConversationViewModel
{
    private QuoteViewModel? _replyQuote;

    /// <summary>The answered message as a bubble's quote shows it (UX-CHAT-98): the same template.</summary>
    public QuoteViewModel ReplyQuote => _replyQuote ??= new QuoteViewModel(message => _engine.ReadThumbnailAsync(message));

    /// <summary>What Narrator reads for the bar: "Replying to Ana: …".</summary>
    [ObservableProperty]
    public partial string ReplyName { get; private set; } = string.Empty;

    /// <summary>Whether a message can be answered: one that is there, not a notice, deleted or waiting for its copy, in a chat the user can write in.</summary>
    public bool CanReplyTo(MessageItemViewModel item) =>
        Composer.CanWrite && !item.IsNotice && item.Row is { Revoked: false, SendError: null } row && !item.Members.Any(member => member.IsNotSent)
        && row.Kind is not (MessageKind.Missing or MessageKind.System or MessageKind.Unsupported or MessageKind.Undecryptable or MessageKind.ViewOnce);

    /// <summary>"Reply" in the message's menu, or Ctrl+R on it.</summary>
    public bool ReplyTo(MessageItemViewModel item)
    {
        if (!CanReplyTo(item)) return false;
        Composer.Reply(item.Row!);
        return true;
    }

    private void OnComposerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Composer.Editing))
        {
            if (!Composer.IsEditing) EditedItem = null;
            return;
        }
        if (e.PropertyName != nameof(Composer.Replying)) return;
        if (Composer.Replying is not { } row)
        {
            ReplyName = string.Empty;
            return;
        }
        // A grid's photo answers the whole grid (the core quotes its album): the bar says so.
        var grid = Items.FirstOrDefault(item => item.IsAlbum && item.Shows(row.Id))?.Album?.Items;
        var videos = grid?.Count(tile => tile.IsVideo) ?? 0;
        var shown = grid is { Count: > 0 } ? Quotes.OfAlbum(row, grid.Count - videos, videos, IsGroup, Text) : Quotes.Of(row, IsGroup, Text);
        ReplyQuote.Show(shown);
        ReplyName = People.Helpers.AppStrings.Format("EngineReplyBarName", shown.Sender, shown.Words);
    }
}
