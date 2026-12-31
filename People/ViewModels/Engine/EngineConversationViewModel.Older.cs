using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// "Get older messages from your phone" at the top of a chat (plan-09 E3, UX-CHAT-45): offered once every
/// message here shows and the phone may have more, asked only on the click (REL-SYNC-03), with a ring while
/// the phone answers and a quiet line after. The older messages come in above, read.
/// </summary>
public sealed partial class EngineConversationViewModel
{
    /// <summary>The phone said it has nothing older for the open chat (<c>history_complete</c>, REL-SYNC-06).</summary>
    private bool _phoneHasNoMore;

    /// <summary>The text button at the top of the messages.</summary>
    [ObservableProperty] public partial bool ShowGetOlder { get; private set; }

    /// <summary>The phone is asked now: the button's place shows a ring.</summary>
    [ObservableProperty] public partial bool IsAskingOlder { get; private set; }

    /// <summary>The quiet line at the top: what the last request came to, or UX-CHAT-45's line.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOlderNote))]
    public partial string OlderNote { get; private set; } = string.Empty;

    public bool HasOlderNote => OlderNote.Length > 0;

    /// <summary>A chat opens: what its row says of the phone, nothing shown until its messages are.</summary>
    private void ResetOlder(ChatRow row)
    {
        _phoneHasNoMore = row.HistoryComplete;
        IsAskingOlder = false;
        ShowGetOlder = false;
        OlderNote = string.Empty;
    }

    /// <summary>After the messages were read: the button, or the phone's end, once the oldest one here shows.</summary>
    private void ShowOlder()
    {
        var reached = _store is { IsOpen: true, HasOlder: false };
        ShowGetOlder = ChatId != 0 && OlderMessages.Offered(reached, _phoneHasNoMore, IsAskingOlder);
        if (reached && _phoneHasNoMore && OlderNote.Length == 0) OlderNote = Text("EngineOlderPhoneEnd");
    }

    /// <summary>The button's click.</summary>
    public void GetOlder() => _ = GetOlderAsync();

    public async Task GetOlderAsync()
    {
        if (_store is not { IsOpen: true } store || IsAskingOlder) return;
        IsAskingOlder = true;
        OlderNote = string.Empty;
        ShowOlder();
        OlderAnswer answer;
        try
        {
            answer = await store.RequestOlderAsync();
        }
        catch (EngineException ex)
        {
            _logger?.LogWarning("Asking the phone for older messages failed: {Error}", ex.Error);
            answer = new OlderAnswer(OlderFromPhone.NoAnswer);
        }
        if (!ReferenceEquals(store, _store)) return;
        IsAskingOlder = false;
        if (answer.Kind == OlderFromPhone.NothingOlder) _phoneHasNoMore = true;
        OlderNote = OlderMessages.NoteKey(answer) is { } key ? Text(key) : string.Empty;
        ShowOlder();
    }
}
