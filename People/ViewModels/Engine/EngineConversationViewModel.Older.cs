using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// "Get older messages from your phone" at the top of a chat (plan-09 E3, UX-CHAT-45): offered once every
/// message here shows and the phone may have more, asked only on the click (REL-SYNC-03). One pill for
/// every state (d17 test): its icon and words; while the phone is asked a small ring and "Getting older
/// messages…"; after a request that didn't bring messages, what it came to, for a few seconds, or for
/// good when the phone has nothing older. A click within the core's gap between two requests waits for
/// the gap and asks then. The older messages come in above, read.
/// </summary>
public sealed partial class EngineConversationViewModel
{
    /// <summary>How long the words of a request that didn't work stay before the pill's own come back.</summary>
    private static readonly TimeSpan OlderWordsStay = TimeSpan.FromSeconds(6);

    /// <summary>Asking again after the core said too soon: every second, at most this long (its gap for one chat is 10 s).</summary>
    private static readonly TimeSpan OlderGapWait = TimeSpan.FromSeconds(15);

    /// <summary>The phone said it has nothing older for the open chat (<c>history_complete</c>, REL-SYNC-06).</summary>
    private bool _phoneHasNoMore;

    /// <summary>Counts the pill's changes, so that words shown for a few seconds go only if nothing came since.</summary>
    private int _olderTurn;

    /// <summary>The pill, as a button.</summary>
    [ObservableProperty] public partial bool ShowGetOlder { get; private set; }

    /// <summary>The phone is asked now: the pill's icon is a ring.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsOlderIcon))]
    public partial bool IsAskingOlder { get; private set; }

    public bool ShowsOlderIcon => !IsAskingOlder;

    /// <summary>The pill's words: its own, "Getting older messages…", or what the last request came to.</summary>
    [ObservableProperty] public partial string OlderWords { get; private set; } = string.Empty;

    /// <summary>The words in the pill's place for good: nothing older on the phone, or UX-CHAT-45's line.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOlderNote))]
    public partial string OlderNote { get; private set; } = string.Empty;

    public bool HasOlderNote => OlderNote.Length > 0;

    /// <summary>A chat opens: what its row says of the phone, nothing shown until its messages are.</summary>
    private void ResetOlder(ChatRow row)
    {
        _olderTurn++;
        _phoneHasNoMore = row.HistoryComplete;
        IsAskingOlder = false;
        ShowGetOlder = false;
        OlderWords = Text("EngineGetOlderText");
        OlderNote = string.Empty;
    }

    /// <summary>After the messages were read: the pill, or the phone's end, once the oldest one here shows.</summary>
    private void ShowOlder()
    {
        var reached = _store is { IsOpen: true, HasOlder: false };
        if (reached && _phoneHasNoMore && OlderNote.Length == 0) OlderNote = Text("EngineOlderPhoneEnd");
        ShowGetOlder = ChatId != 0 && OlderNote.Length == 0 && OlderMessages.Offered(reached, _phoneHasNoMore);
    }

    /// <summary>The pill's click.</summary>
    public void GetOlder() => _ = GetOlderAsync();

    public async Task GetOlderAsync()
    {
        if (_store is not { IsOpen: true } store || IsAskingOlder) return;
        var turn = ++_olderTurn;
        IsAskingOlder = true;
        OlderWords = Text("EngineOlderAsking");
        var answer = await AskOlderAsync(store);
        if (!ReferenceEquals(store, _store) || turn != _olderTurn) return;
        IsAskingOlder = false;
        var ends = OlderMessages.Ends(answer);
        if (ends)
        {
            _phoneHasNoMore = true;
            OlderNote = Text("EngineOlderNone");
        }
        var words = ends ? null : OlderMessages.NoteKey(answer);
        OlderWords = Text(words ?? "EngineGetOlderText");
        ShowOlder();
        if (words is null) return;
        // The words of a request that didn't work stay a few seconds; a click meanwhile asks again.
        await Task.Delay(OlderWordsStay);
        if (turn == _olderTurn && ReferenceEquals(store, _store)) OlderWords = Text("EngineGetOlderText");
    }

    /// <summary>Asks the phone; too soon after the last request, again once a second until the core's gap is over.</summary>
    private async Task<OlderAnswer> AskOlderAsync(ConversationStore store)
    {
        var until = DateTimeOffset.UtcNow + OlderGapWait;
        while (true)
        {
            OlderAnswer answer;
            try
            {
                answer = await store.RequestOlderAsync();
            }
            catch (EngineException ex)
            {
                _logger?.LogWarning("Asking the phone for older messages failed: {Error}", ex.Error);
                return new OlderAnswer(OlderFromPhone.NoAnswer);
            }
            if (!OlderMessages.AsksAgain(answer) || DateTimeOffset.UtcNow >= until || !ReferenceEquals(store, _store)) return answer;
            await Task.Delay(TimeSpan.FromSeconds(1));
        }
    }
}
