using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// The pinned bar under the chat's header (plan-09 D2b), as on the phone: the newest pin first, its
/// sender, a line of it and its small picture in the quote's template (UX-CHAT-98), one mark per pin
/// when there are two to four. A click goes to the message and the bar moves on to the next pin. A
/// pin ends by itself at its time, also while the chat stays open. UI thread.
/// </summary>
public sealed partial class EngineConversationViewModel
{
    private QuoteViewModel? _pinQuote;
    private CancellationTokenSource? _pinEnds;
    private int _pinAt;

    /// <summary>The chat's pins that haven't ended, the newest first.</summary>
    public IReadOnlyList<PinnedRow> Pins { get; private set; } = [];

    /// <summary>The pin the bar shows, in the bubbles' quote template.</summary>
    public QuoteViewModel PinQuote => _pinQuote ??= new QuoteViewModel(message => _engine.ReadThumbnailAsync(message));

    [ObservableProperty] public partial bool HasPins { get; private set; }

    /// <summary>One mark per pin, the shown one filled, when there are two to four.</summary>
    [ObservableProperty] public partial IReadOnlyList<PinMark> PinMarks { get; private set; } = [];

    public bool HasPinMarks => PinMarks.Count > 1;

    /// <summary>Narrator's name for the bar: "Pinned message 2 of 3, Ana: …".</summary>
    [ObservableProperty] public partial string PinName { get; private set; } = string.Empty;

    /// <summary>The message the bar shows; 0 none.</summary>
    public long ShownPin => HasPins ? Pins[_pinAt].Id : 0;

    /// <summary>The view scrolls to this message, which is in <see cref="Items"/>, and highlights it (a pin or a quote).</summary>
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
        var pinned = Pins.Select(pin => pin.Id).ToHashSet();
        var albums = Pins.Where(pin => pin.Album is not null).SelectMany(pin => pin.Album!.Items).ToHashSet();
        foreach (var item in Items)
        {
            if (item.Kind != EntryKind.Message) continue;
            // A photo of an album pinned alone has the pin on its tile; the whole album pinned, by the
            // bubble's time, as on the phone (joined-build test).
            foreach (var member in item.Members) member.IsPinned = member.Row is { } row && pinned.Contains(row.Id);
            if (item.IsAlbum) item.IsPinned = item.Members.Any(member => member.Row is { } row && albums.Contains(row.Id));
        }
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
        var pin = Pins[_pinAt];
        // A whole album: the photo's icon and its count, with no picture (joined-build test, as on the phone).
        var row = pin.Album is { } album
            ? pin.AsMessage() with { Kind = MessageKind.Image, Text = null, Caption = ChatRowText.AlbumCount(album.Photos, album.Videos, Text), HasThumbnail = false, Media = null }
            : pin.AsMessage();
        var quote = Quotes.Of(row, IsGroup, Text);
        PinQuote.Show(quote);
        PinMarks = Pins.Count > 1 ? Pins.Select((_, at) => new PinMark(at == _pinAt, Pins.Count > 3 ? 7 : 10)).ToList() : [];
        PinName = People.Helpers.AppStrings.Format(Pins.Count > 1 ? "EnginePinBarNameOf" : "EnginePinBarName",
            quote.Sender, quote.Words, _pinAt + 1, Pins.Count);
    }

    private void WaitForPinEnd(long now)
    {
        _pinEnds?.Cancel();
        _pinEnds?.Dispose();
        _pinEnds = null;
        // An Always pin never ends: only pins with an end wait.
        var ending = Pins.Where(pin => pin.EndsMs != PinDurations.NeverEnds).ToList();
        if (ending.Count == 0) return;
        var next = ending.Min(pin => pin.EndsMs);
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
    /// A click on the bar: the list goes to the shown pin, and the bar shows the next, older pin, as on
    /// the phone (the newest first, then round again).
    /// </summary>
    public async Task GoToPinAsync()
    {
        if (!HasPins) return;
        var pin = Pins[_pinAt];
        _pinAt = (_pinAt + 1) % Pins.Count;
        ShowPin();
        // A whole album: its first photo or video, whose bubble is the grid.
        await GoToMessageAsync(new MessagePlace(pin.TsMs, pin.Album?.Items is [var first, ..] ? first : pin.Id));
    }

    /// <summary>A click on a bubble's quote: the list goes to the message it answers, when the store has it.</summary>
    public async Task GoToQuotedAsync(MessageItemViewModel item)
    {
        if (item.Row?.Quote is { MsgId: { } id, TsMs: { } ts }) await GoToMessageAsync(new MessagePlace(ts, id));
        else ChangeNoticed?.Invoke(this, new ChangeNotice(Text("EngineJumpNotHere")));
    }

    /// <summary>
    /// The list goes to a message in one go, however far back (D2b test: it went page by page and
    /// stopped on the way): the store reads back to it at once, the list shows it, and the view scrolls
    /// there and highlights it. What isn't on this PC, or is too far back, is said in the bar.
    /// </summary>
    /// <summary>A notification's message (D5a): the list goes there as to a quote. UI thread.</summary>
    public Task GoToAsync(MessagePlace place) => GoToMessageAsync(place);

    private async Task GoToMessageAsync(MessagePlace place)
    {
        if (_store is not { IsOpen: true } store) return;
        JumpResult result;
        try
        {
            result = await store.LoadBackToAsync(place);
        }
        catch (EngineException ex)
        {
            _logger?.LogWarning("Jumping to a message failed: {Error}", ex.Error);
            return;
        }
        if (!ReferenceEquals(store, _store)) return;
        // The rows came; the list has them once synced.
        Sync();
        if (result == JumpResult.Here && Items.FirstOrDefault(item => item.Kind == EntryKind.Message && item.Shows(place.Id)) is { } shown)
        {
            MessageShown?.Invoke(this, shown);
            return;
        }
        ChangeNoticed?.Invoke(this, new ChangeNotice(Text(result == JumpResult.TooFar ? "EngineJumpTooFar" : "EngineJumpNotHere")));
    }
}

/// <summary>A pin's mark on the bar's side; the shown one is filled. Four marks are shorter, to fit the bar.</summary>
public sealed record PinMark(bool IsShown, double Height);
