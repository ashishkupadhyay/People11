using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// "Add to group" on a contact card shared in a group (plan-09 D6, C3c retest): offered to an admin
/// for someone who isn't a member, and the conversation bar says what WhatsApp answered.
/// </summary>
public sealed partial class EngineConversationViewModel
{
    public bool CanAddToGroup => IsGroup && InChat && _store is { Admin: true };

    public async Task<bool?> IsMemberAsync(string jid)
    {
        var chat = ChatId;
        if (chat == 0) return null;
        try
        {
            return await _engine.IsMemberAsync(chat, jid);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException or ArgumentException)
        {
            _logger?.LogInformation("Membership couldn't be read: {Error}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
            return null;
        }
    }

    /// <summary>"Add to group" on <paramref name="item"/>'s card.</summary>
    public async Task AddContactAsync(MessageItemViewModel item)
    {
        if (!item.CanAddContact || item.ContactJid is not { } jid || ChatId == 0) return;
        MemberAdded added;
        try
        {
            added = await _engine.AddMemberAsync(ChatId, jid);
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException or ArgumentException)
        {
            _logger?.LogWarning("An add to a group failed: {Error}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
            added = MemberAdded.Failed;
        }
        if (added is MemberAdded.Done or MemberAdded.Already) item.ContactAdded();
        var (words, error) = GroupAdding.Notice(added, item.CardTitle, Text);
        ChangeNoticed?.Invoke(this, new ChangeNotice(words, IsError: error));
    }
}
