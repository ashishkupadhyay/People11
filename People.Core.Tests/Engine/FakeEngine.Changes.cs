using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>The fake core's changes to a message (plan D2b): each is noted and taken. Made-up data.</summary>
internal sealed partial class FakeEngine
{
    /// <summary>The changes asked for, in order: what, the message, and its value.</summary>
    public List<(string What, long Message, string Value)> Changes { get; } = [];

    /// <summary>What the next edit answers.</summary>
    public EditResult NextEdit { get; set; } = EditResult.Done;

    public event EventHandler<IReadOnlyList<ChangeRefusal>>? ChangeRefused;

    /// <summary>What the opening says the user may do.</summary>
    public bool Admin { get; set; }

    public bool CanPinHere { get; set; }

    private readonly Dictionary<long, (IReadOnlyList<PinnedRow> Pins, long Rev)> _pins = [];

    /// <summary>The chat's pins, newest first, in one commit.</summary>
    public void SetPins(long chat, bool tell, params PinnedRow[] pins) => Commit(tell, rev => _pins[chat] = (pins, rev));

    /// <summary>A made-up pin of message <paramref name="id"/>, ending at <paramref name="endsMs"/>.</summary>
    public static PinnedRow Pinned(long id, long endsMs, string text = "made up") =>
        new(id, id * 1000, MessageKind.Text, text, null, null, false, new PersonRow(3, null, "Ana", true), null, 1_000, endsMs);

    /// <summary>WhatsApp refused these changes.</summary>
    public void Refuse(params ChangeRefusal[] refused) => ChangeRefused?.Invoke(this, refused);

    private Task<bool> Noted(string what, long message, string value)
    {
        lock (Changes) Changes.Add((what, message, value));
        return Task.FromResult(true);
    }

    public Task<bool> ReactAsync(long message, string emoji, CancellationToken ct = default) => Noted("react", message, emoji);

    public Task<bool> ReactAlbumAsync(long item, string emoji, CancellationToken ct = default) => Noted("react-album", item, emoji);

    public async Task<EditResult> EditAsync(long message, string text, CancellationToken ct = default)
    {
        await Noted("edit", message, text);
        return NextEdit;
    }

    public Task<bool> DeleteAsync(long message, DeleteScope scope, long undoMs = 0, CancellationToken ct = default) =>
        Noted("delete", message, $"{scope} {undoMs}");

    public Task<bool> UndoDeleteAsync(long message, bool undo, CancellationToken ct = default) => Noted("undo", message, undo ? "undo" : "go");

    public Task<bool> StarAsync(long message, bool starred, CancellationToken ct = default) => Noted("star", message, starred ? "on" : "off");

    public Task<bool> KeepAsync(long message, bool kept, CancellationToken ct = default) => Noted("keep", message, kept ? "on" : "off");

    public Task<bool> PinAsync(long message, long durationS, CancellationToken ct = default) => Noted("pin", message, durationS.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public Task<bool> UnpinAsync(long message, CancellationToken ct = default) => Noted("unpin", message, string.Empty);

    public Task<bool> PinAlbumAsync(long item, long durationS, CancellationToken ct = default) => Noted("pin-album", item, durationS.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Noted with the chat in place of the message.</summary>
    public Task<bool> MuteAsync(long chat, long untilMs, CancellationToken ct = default) => Noted("mute", chat, untilMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
