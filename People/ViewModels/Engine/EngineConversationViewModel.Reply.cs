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
    /// <summary>The answered message's sender, as a bubble's quote names them ("You" for the user).</summary>
    [ObservableProperty]
    public partial string ReplySender { get; private set; } = string.Empty;

    /// <summary>For the sender's colour, as in a quote (<c>ParticipantAccent.QuoteSenderSeed</c>).</summary>
    [ObservableProperty]
    public partial string ReplySeed { get; private set; } = string.Empty;

    /// <summary>Its words, or what it is ("Photo") when it has none.</summary>
    [ObservableProperty]
    public partial string ReplyText { get; private set; } = string.Empty;

    /// <summary>What Narrator reads for the bar: "Replying to Ana: …".</summary>
    [ObservableProperty]
    public partial string ReplyName { get; private set; } = string.Empty;

    /// <summary>Whether a message can be answered: one that is there, not a notice, deleted or waiting for its copy, in a chat the user can write in.</summary>
    public bool CanReplyTo(MessageItemViewModel item) =>
        Composer.CanWrite && !item.IsNotice && item.Row is { Revoked: false } row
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
        if (e.PropertyName != nameof(Composer.Replying)) return;
        if (Composer.Replying is not { } row)
        {
            ReplySender = ReplySeed = ReplyText = ReplyName = string.Empty;
            return;
        }
        ReplySender = MessageText.SenderName(row.Sender, Text);
        ReplySeed = row.Sender.Jid ?? row.Sender.Id.ToString(CultureInfo.InvariantCulture);
        var words = row.Text ?? row.Caption ?? row.Media?.FileName;
        ReplyText = string.IsNullOrWhiteSpace(words) ? MessageText.KindWord(row.Kind, Text) : words.ReplaceLineEndings(" ");
        ReplyName = People.Helpers.AppStrings.Format("EngineReplyBarName", ReplySender, ReplyText);
    }
}
