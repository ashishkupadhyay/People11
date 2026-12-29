using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// An album bubble (UX-CHAT-44, plan-09 D4a): several photos and videos of one sender shown as one
/// grid. Each item keeps its own <see cref="MessageItemViewModel"/>, a tile, which reads its picture,
/// downloads its file and opens in the viewer as a single photo does; the bubble around them has the
/// newest item's time and ticks, and the reactions of all of them. Tiles are kept by message ID, so
/// an item that arrives late or goes changes only the tiles, not the bubble.
/// </summary>
public sealed partial class MessageItemViewModel
{
    /// <summary>The tile this item is in an album, when it is one: the grid sets its box.</summary>
    private (double Width, double Height)? _tile;

    /// <summary>A tile's own pin stands this much higher: on the grid's corner tile, above the album's time.</summary>
    [ObservableProperty] public partial double TilePinLift { get; private set; }

    /// <summary>Several photos and videos in one bubble.</summary>
    [ObservableProperty] public partial bool IsAlbum { get; private set; }

    /// <summary>The grid, made only for an album.</summary>
    [ObservableProperty] public partial AlbumViewModel? Album { get; private set; }

    /// <summary>The messages this item shows: its tiles for an album, else itself.</summary>
    public IEnumerable<MessageItemViewModel> Members => Album?.Items ?? (MessageItemViewModel[])[this];

    /// <summary>Whether this item shows the message <paramref name="id"/>, as itself or as one of its tiles.</summary>
    public bool Shows(long id) => Album is { } album ? album.Items.Any(tile => tile.Row?.Id == id) : Row?.Id == id;

    private void ShowAlbum(ConversationEntry entry, ConversationContext context)
    {
        if (entry.Album is not { } rows)
        {
            if (!IsAlbum) return;
            IsAlbum = false;
            Album = null;
            // Fewer items now than an album needs (one was deleted): this bubble shows its own picture again.
            ShowPicture();
            return;
        }
        Album ??= new AlbumViewModel();
        Album.Show(rows, context, _host, Text);
        IsAlbum = true;
        // The caption under the grid: the one captioned item's, whichever it is (ConversationAlbums.IsOneGrid).
        if (ConversationAlbums.CaptionOf(rows) is { } captioned && captioned.Id != Row?.Id)
        {
            Body = MessageText.Body(captioned, Text);
            BodySpans = MessageSpans.Of(Body, MessageWords.Of(captioned, Text));
            OnPropertyChanged(nameof(BodySpans));
            OnPropertyChanged(nameof(HasBody));
            OnPropertyChanged(nameof(ShowPlainBody));
            OnPropertyChanged(nameof(ShowRichBody));
        }
        // The tiles have the pictures: this bubble shows none of its own and downloads nothing itself.
        HasPicture = false;
        File = FileShow.None;
        FilePath = SharpPath = ViewerPath = VideoFramePath = null;
        IsFrameless = Body.Length == 0 && !HasQuote && !HasForwarded && !ShowSender;
        Album.LiftCornerPin(IsFrameless);
        // The items' own reactions and the whole grid's, which every item carries (d9 retest).
        Reactions = MessageText.ReactionSummary(rows.SelectMany(row => row.Reactions).Concat(ConversationAlbums.GridReactions(rows)).ToList());
        OnPropertyChanged(nameof(HasReactions));
        AccessibleName = string.Format(CultureInfo.CurrentCulture, Text("EngineAlbumName"), Album.Count(Text), AccessibleName);
    }

    /// <summary>The grid lifts this tile's pin above the album's time on its corner.</summary>
    internal void LiftPin(double lift) => TilePinLift = lift;

    /// <summary>The grid gives this tile its box; the picture is decoded to fill it.</summary>
    internal void SetTile(double width, double height)
    {
        if (_tile == (width, height)) return;
        _tile = (width, height);
        if (Row is { } row) ShowMedia(row);
    }
}

/// <summary>
/// The grid of an album bubble (UX-CHAT-44), always square, as on Ashish's phone (27 Dec): the first
/// item's shape, from its stored width and height and never from the loaded picture, chooses the
/// layout. Two tall ones side by side, two wide ones one above the other; three with a wide first one
/// as one wide tile over two squares, with a tall first one as one tall tile at the left and two squares
/// stacked at the right; four or more two by two, the fourth with "+N" over a scrim for it and the rest
/// (six show "+3", eight "+5"). In a pair of one tall and one wide picture the first one's shape
/// decides, as on the phone (27 Dec 11:13). A first item without its sides takes the old look (two side by side, three
/// with a wide top). Sizes are fixed before any picture loads (UX-CHAT-24).
/// </summary>
public sealed partial class AlbumViewModel : ObservableObject
{
    /// <summary>The grid is as wide as a single photo's box; tiles are this far apart.</summary>
    public const double Side = 260;
    public const double Gap = 2;
    private const double Half = (Side - Gap) / 2;

    private readonly List<MessageItemViewModel> _items = [];

    /// <summary>The tile at the grid's bottom right, under the album's time when the bubble has no frame.</summary>
    private int _corner;

    /// <summary>A tile pin's lift on the corner tile: the height of the time's line there.</summary>
    private const double TimeLine = 18;

    /// <summary>Every item, oldest first; the viewer goes through them all.</summary>
    public IReadOnlyList<MessageItemViewModel> Items => _items;

    [ObservableProperty] public partial MessageItemViewModel? Tile0 { get; private set; }
    [ObservableProperty] public partial MessageItemViewModel? Tile1 { get; private set; }
    [ObservableProperty] public partial MessageItemViewModel? Tile2 { get; private set; }
    [ObservableProperty] public partial MessageItemViewModel? Tile3 { get; private set; }

    /// <summary>Four tiles: two by two. Otherwise three: one wide tile on top, two below.</summary>
    [ObservableProperty] public partial bool HasFourTiles { get; private set; }

    /// <summary>The first tile's columns: both when there are three.</summary>
    [ObservableProperty] public partial int Tile0Span { get; private set; } = 2;

    /// <summary>The first two tiles' rows: both for a tall tile.</summary>
    [ObservableProperty] public partial int Tile0RowSpan { get; private set; } = 1;
    [ObservableProperty] public partial int Tile1RowSpan { get; private set; } = 1;

    /// <summary>The second tile's columns: both for two wide ones, one above the other.</summary>
    [ObservableProperty] public partial int Tile1Span { get; private set; } = 1;

    /// <summary>Where the second and third tiles sit, by the layout.</summary>
    [ObservableProperty] public partial int Tile1Row { get; private set; } = 1;
    [ObservableProperty] public partial int Tile1Column { get; private set; }
    [ObservableProperty] public partial int Tile2Row { get; private set; } = 1;
    [ObservableProperty] public partial int Tile2Column { get; private set; } = 1;

    /// <summary>"+5": the fourth tile and the rest, over a scrim; empty with exactly four.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMore))]
    public partial string More { get; private set; } = string.Empty;

    public bool HasMore => More.Length > 0;

    /// <summary>"8 photos", "2 photos, 1 video": as the chat list counts an album (C5 retest).</summary>
    public string Count(Func<string, string> text)
    {
        var videos = _items.Count(item => item.IsVideo);
        return ChatRowText.AlbumCount(_items.Count - videos, videos, text);
    }

    internal void Show(IReadOnlyList<MessageRow> rows, ConversationContext context, IMessageItemHost host, Func<string, string> text)
    {
        var kept = _items.Where(item => item.Row is not null).ToDictionary(item => item.Row!.Id);
        _items.Clear();
        foreach (var row in rows)
        {
            var entry = new ConversationEntry(EntryKind.Message, row.Id, row, StartsRun: false, EndsRun: false);
            if (kept.TryGetValue(row.Id, out var tile))
            {
                tile.Update(entry, context);
            }
            else
            {
                tile = new MessageItemViewModel(entry, context, host);
            }
            _items.Add(tile);
        }

        var layout = ConversationAlbums.LayoutOf(rows);
        HasFourTiles = layout == AlbumLayout.Four;
        // Tile 0: (row 0, column 0), its spans; tile 1 and tile 2: their places and spans (tile 3: row 1, column 1).
        (Tile0Span, Tile0RowSpan, Tile1Row, Tile1Column, Tile1Span, Tile1RowSpan, Tile2Row, Tile2Column) = layout switch
        {
            AlbumLayout.TwoTall => (1, 2, 0, 1, 1, 2, 1, 1),
            AlbumLayout.TwoWide => (2, 1, 1, 0, 2, 1, 1, 1),
            AlbumLayout.ThreeWideFirst => (2, 1, 1, 0, 1, 1, 1, 1),
            AlbumLayout.ThreeTallFirst => (1, 2, 0, 1, 1, 1, 1, 1),
            _ => (1, 1, 0, 1, 1, 1, 1, 0),
        };
        _corner = layout switch
        {
            AlbumLayout.TwoTall or AlbumLayout.TwoWide => 1,
            AlbumLayout.ThreeWideFirst or AlbumLayout.ThreeTallFirst => 2,
            _ => 3,
        };
        More = _items.Count > 4 ? string.Format(CultureInfo.CurrentCulture, text("EngineAlbumMore"), _items.Count - 3) : string.Empty;

        // Each tile's box, so its picture is decoded to fill it: a span is a whole side, else a half.
        static double Length(int span) => span == 2 ? Side : Half;
        _items[0].SetTile(Length(Tile0Span), Length(Tile0RowSpan));
        _items[1].SetTile(Length(Tile1Span), Length(Tile1RowSpan));
        for (var i = 2; i < Math.Min(4, _items.Count); i++) _items[i].SetTile(Half, Half);
        Tile0 = _items[0];
        Tile1 = _items.Count > 1 ? _items[1] : null;
        Tile2 = _items.Count > 2 ? _items[2] : null;
        Tile3 = HasFourTiles ? _items[3] : null;
    }

    /// <summary>Without a frame the album's time is on the grid's corner: the corner tile's own pin stands above it.</summary>
    internal void LiftCornerPin(bool frameless)
    {
        for (var i = 0; i < _items.Count; i++) _items[i].LiftPin(frameless && i == _corner ? TimeLine : 0);
    }
}

