using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// The pinned bar under the chat's header (plan-09 D2b), as on the phone: the newest pin first, its
/// sender, a line of it and its small picture in the quote's template (UX-CHAT-98), one mark per pin
/// when there are two or three. A click goes to the message and the bar moves on to the next pin. A
/// pin ends by itself at its time, also while the chat stays open. UI thread.
/// </summary>
public sealed partial class EngineConversationViewModel
{
    /// <summary>Older pages read at most to find a pinned message: 20 pages of 40.</summary>
    private const int MostPagesToPin = 20;

    private QuoteViewModel? _pinQuote;
    private CancellationTokenSource? _pinEnds;
    private int _pinAt;

    /// <summary>The chat's pins that haven't ended, the newest first.</summary>
    public IReadOnlyList<PinnedRow> Pins { get; private set; } = [];

    /// <summary>The pin the bar shows, in the bubbles' quote template.</summary>
    public QuoteViewModel PinQuote => _pinQuote ??= new QuoteViewModel(message => _engine.ReadThumbnailAsync(message));

    [ObservableProperty] public partial bool HasPins { get; private set; }

    /// <summary>One mark per pin, the shown one filled, when there are two or three.</summary>
    [ObservableProperty] public partial IReadOnlyList<PinMark> PinMarks { get; private set; } = [];

    public bool HasPinMarks => PinMarks.Count > 1;

    /// <summary>Narrator's name for the bar: "Pinned message 2 of 3, Ana: …".</summary>
    [ObservableProperty] public partial string PinName { get; private set; } = string.Empty;

    /// <summary>The message the bar shows; 0 none.</summary>
    public long ShownPin => HasPins ? Pins[_pinAt].Id : 0;

    /// <summary>The view scrolls to this message, which is in <see cref="Items"/> (the pinned bar).</summary>
    public event EventHandler<MessageItemViewModel>? MessageShown;

    partial void OnPinMarksChanged(IReadOnlyList<PinMark> value) => OnPropertyChanged(nameof(HasPinMarks));

    /// <summary>The store's pins, after an open or a change: those that ended leave, and a timer waits for the next end.</summary>
    private void ShowPins()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var shown = ShownPin;
        Pins = (_store?.Pins ?? []).Where(pin => pin.EndsMs > now).ToList();
        var at = Pins.ToList().FindIndex(pin => pin.Id == shown);
        _pinAt = at >= 0 ? at : 0;
        HasPins = Pins.Count > 0;
        ShowPin();
        WaitForPinEnd(now);
    }

    private void ShowPin()
    {
        if (!HasPins)
        {
            PinMarks = [];
            PinName = string.Empty;
            return;
        }
        var row = Pins[_pinAt].AsMessage();
        var quote = Quotes.Of(row, IsGroup, Text);
        PinQuote.Show(quote);
        PinMarks = Pins.Count > 1 ? Pins.Select((_, at) => new PinMark(at == _pinAt)).ToList() : [];
        PinName = People.Helpers.AppStrings.Format(Pins.Count > 1 ? "EnginePinBarNameOf" : "EnginePinBarName",
            quote.Sender, quote.Words, _pinAt + 1, Pins.Count);
    }

    private void WaitForPinEnd(long now)
    {
        _pinEnds?.Cancel();
        _pinEnds?.Dispose();
        _pinEnds = null;
        if (!HasPins) return;
        var next = Pins.Min(pin => pin.EndsMs);
        var cancel = new CancellationTokenSource();
        _pinEnds = cancel;
        _ = EndPinLaterAsync(TimeSpan.FromMilliseconds(Math.Clamp(next - now + 500, 1000, int.MaxValue)), cancel.Token);
    }

    private async Task EndPinLaterAsync(TimeSpan wait, CancellationToken ct)
    {
        try
        {
            await Task.Delay(wait, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        _dispatcher.Enqueue(ShowPins);
    }

    /// <summary>
    /// A click on the bar: the list goes to the shown pin, reading older pages for it if it isn't
    /// loaded, and the bar shows the next pin, as on the phone.
    /// </summary>
    public async Task GoToPinAsync()
    {
        if (!HasPins || _store is not { } store) return;
        var id = ShownPin;
        _pinAt = (_pinAt + 1) % Pins.Count;
        ShowPin();
        await GoToMessageAsync(store, id);
    }

    private async Task GoToMessageAsync(ConversationStore store, long id)
    {
        for (var page = 0; ; page++)
        {
            if (!ReferenceEquals(store, _store)) return;
            if (Items.FirstOrDefault(item => item.Kind == EntryKind.Message && item.Row?.Id == id) is { } item)
            {
                MessageShown?.Invoke(this, item);
                return;
            }
            if (!store.HasOlder || page >= MostPagesToPin) return;
            try
            {
                await store.LoadOlderAsync();
            }
            catch (EngineException)
            {
                return;
            }
            // The rows came; the list has them once synced.
            Sync();
        }
    }
}

/// <summary>A pin's mark on the bar's side; the shown one is filled.</summary>
public sealed record PinMark(bool IsShown);
