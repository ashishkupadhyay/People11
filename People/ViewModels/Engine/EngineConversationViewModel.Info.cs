using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// Message info (plan-09 D3, F-MSG-08, UX-CHAT-115): "Info" in the menu of the user's own messages
/// opens it in a dialog (joined-build test; first a pane beside the chat, plan D3/D4 choice C). Others'
/// messages have none, as on the phone (choice D); nor has the chat with oneself.
/// </summary>
public sealed partial class EngineConversationViewModel
{
    /// <summary>The open info, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInfoOpen))]
    public partial MessageInfoViewModel? Info { get; private set; }

    public bool IsInfoOpen => Info is not null;

    public bool CanShowInfo(MessageItemViewModel item) =>
        ChatId != 0 && !item.IsNotice && item.Row is { IsMine: true, Revoked: false, IsDeleting: false, Id: > 0 } row
        && row.Kind is not (MessageKind.Missing or MessageKind.System or MessageKind.Unsupported or MessageKind.Undecryptable)
        && _followed?.Row.Person?.IsMe != true;

    public void ShowInfo(MessageItemViewModel item)
    {
        if (!CanShowInfo(item)) return;
        var info = new MessageInfoViewModel(_engine, item, _logger, Text);
        Info = info;
        _ = info.ReadAsync(item.Row!, _context);
    }

    public void CloseInfo() => Info = null;

    /// <summary>After a sync: the info reads again when its message's row changed, and closes when the message went.</summary>
    private void RefreshInfo()
    {
        if (Info is not { MessageId: > 0 } info) return;
        var row = Items.SelectMany(item => item.Members).Select(item => item.Row).FirstOrDefault(row => row?.Id == info.MessageId);
        if (row is null || row.Revoked || row.IsDeleting)
        {
            // Not in the rows on screen any more: deleted, or the chat moved far from it. Kept open unless deleted.
            if (row is not null) CloseInfo();
            return;
        }
        if (!ReferenceEquals(row, info.Row)) _ = info.ReadAsync(row, _context);
    }
}
