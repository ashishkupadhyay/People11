using System.Text.Json;

namespace People.Core.Engine;

/// <summary>
/// What a quote shows, the same in a bubble and in the reply bar (plan-09 D2 test, UX-CHAT-98), as on
/// the phone: who wrote it, in their colour; the kind's icon and its words ("Photo" or its caption, a
/// voice note's "Voice message (0:08)", a file's name, a contact's name), up to three lines; and the
/// small picture the store already has, at the right. Nothing is downloaded for a quote.
/// </summary>
/// <param name="Seed">For <c>ParticipantAccent</c>'s quote colours: "I" or "O", "G" or "P", then the person.</param>
/// <param name="Icon">A People Icons glyph, or Segoe's outlined picture for a photo (<see cref="SegoeGlyphs"/>); empty for words.</param>
/// <param name="PictureOf">The message whose small picture shows; 0 none.</param>
/// <param name="Number">In a group, the number beside an unsaved sender's "~name".</param>
public sealed record QuoteShown(string Sender, string Seed, string Icon, string Words, long PictureOf, string? Number)
{
    public bool HasIcon => Icon.Length > 0;

    public bool HasPicture => PictureOf > 0;

    public bool HasNumber => Number is not null;

    /// <summary>What Narrator reads: the sender, then the words.</summary>
    public string Spoken => Sender.Length > 0 ? $"{Sender}: {Words}" : Words;
}

public static class Quotes
{
    /// <summary>A quote's words wrap to this many lines, then are cut, as on the phone (D2 test).</summary>
    public const int MaxLines = 3;

    /// <summary>A received or sent quote, in a bubble. <paramref name="mine"/>: the bubble is the user's.</summary>
    public static QuoteShown Of(QuoteRow quote, IReadOnlyDictionary<string, string?>? names, bool group, bool mine, Func<string, string> text)
    {
        var kind = quote.Kind ?? MessageKind.Text;
        var words = ChatRowText.Named(quote.Preview, names);
        // A whole grid shows its icon and count without a picture, sent or received, as on the phone (d9 retest).
        var picture = quote is { MsgId: > 0, HasThumbnail: true, Album: null } && ShowsPicture(kind) ? quote.MsgId.Value : 0;
        return new(
            quote.Sender is { } sender ? MessageText.SenderName(sender, text) : string.Empty,
            Seed(quote.Sender, group, mine),
            PeopleIcons.Preview(kind),
            // A whole grid: "6 photos", as the phone's quote of one says (d9 retest).
            quote.Album is { } album ? ChatRowText.AlbumCount(album.Photos, album.Videos, text) : Words(kind, words, quote.DurationMs, text),
            picture,
            group ? ChatRowText.SideNumber(quote.Sender) : null);
    }

    /// <summary>The message the reply bar answers, with the words its bubble shows.</summary>
    public static QuoteShown Of(MessageRow row, bool group, Func<string, string> text)
    {
        var words = row.Kind == MessageKind.Contacts ? ContactName(row.Details) : row.Text ?? row.Caption ?? row.Media?.FileName;
        return new(
            MessageText.SenderName(row.Sender, text),
            Seed(row.Sender, group, mine: false),
            PeopleIcons.Preview(row.Kind),
            Words(row.Kind, ChatRowText.Named(words, MessageWords.Names(row, text)), row.Media?.DurationMs, text),
            row.HasThumbnail && ShowsPicture(row.Kind) ? row.Id : 0,
            group && !row.IsMine ? ChatRowText.SideNumber(row.Sender) : null);
    }

    /// <summary>
    /// The reply bar for a whole grid, which the reply answers (UX-CHAT-125): the photo or video icon and
    /// "6 photos", without a picture, as the quote the reply will show.
    /// </summary>
    public static QuoteShown OfAlbum(MessageRow first, int photos, int videos, bool group, Func<string, string> text) => new(
        MessageText.SenderName(first.Sender, text),
        Seed(first.Sender, group, mine: false),
        PeopleIcons.Preview(photos == 0 ? MessageKind.Video : MessageKind.Image),
        ChatRowText.AlbumCount(photos, videos, text),
        0,
        group && !first.IsMine ? ChatRowText.SideNumber(first.Sender) : null);

    /// <summary>
    /// Someone else in a group has their own colour, in either bubble, as the group's bubbles name them;
    /// the user ("You") and the other person of a chat of two have the quote's colour of the bubble.
    /// </summary>
    public static string Seed(PersonRow? sender, bool group, bool mine)
    {
        if (sender is null) return string.Empty;
        var own = sender.Jid ?? sender.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return group && !sender.IsMe ? "I:G:" + own : (mine ? "O:P:" : "I:P:") + own;
    }

    /// <summary>Kinds whose quote shows their small picture at the right, as on the phone.</summary>
    private static bool ShowsPicture(MessageKind kind) =>
        kind is MessageKind.Image or MessageKind.Video or MessageKind.VideoNote or MessageKind.Gif or MessageKind.Sticker;

    private static string Words(MessageKind kind, string? words, long? durationMs, Func<string, string> text)
    {
        // A voice note's length, when the store has the note; else its word.
        if (kind == MessageKind.Voice && durationMs is null) return MessageText.KindWord(kind, text);
        var shown = ChatRowText.Words(kind, words, words, durationMs, text);
        return string.IsNullOrWhiteSpace(shown) ? MessageText.KindWord(kind, text) : shown;
    }

    private static string? ContactName(JsonElement? details) =>
        details is { ValueKind: JsonValueKind.Array } cards && cards.GetArrayLength() > 0 && cards[0] is { ValueKind: JsonValueKind.Object } card
            && card.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
            ? name.GetString()
            : null;
}
