using System.Text.Json;

namespace People.Core.Engine;

/// <summary>
/// Which photos and videos show as one album bubble (UX-CHAT-44, plan-09 D4a): the one place for the
/// grouping rule and the smallest group, so that a change after Ashish's checks is made here only.
/// </summary>
public static class ConversationAlbums
{
    /// <summary>
    /// The fewest items shown as one bubble. Ashish's phone shows three as one (26 Dec screenshot: one
    /// wide photo on top, two below), and two-item albums are the most common kind in the PC's
    /// recordings (about 140 album headers), so two make a grid too, side by side (D4a).
    /// </summary>
    public const int Smallest = 2;

    /// <summary>
    /// The phone's rule for captions (Ashish's tests, 27 Dec, three photos each time): with no caption or
    /// a caption on exactly one item the album is one grid, the caption under it (<see cref="CaptionOf"/>);
    /// with captions on two or more items there is no grid, and every item is its own bubble, also those
    /// without one. An edit that adds or removes a caption changes the rows, and the rule applies again.
    /// </summary>
    public static bool IsOneGrid(IReadOnlyList<MessageRow> album) =>
        album.Count(row => !string.IsNullOrWhiteSpace(row.Caption)) <= 1;

    /// <summary>The album a photo or video belongs to: WhatsApp's album message, which the core keeps in its details.</summary>
    public static string? AlbumOf(MessageRow row) =>
        row.Details is { ValueKind: JsonValueKind.Object } details
        && details.TryGetProperty("album", out var album) && album.ValueKind == JsonValueKind.String
            ? album.GetString()
            : null;

    /// <summary>
    /// <paramref name="second"/> comes straight after <paramref name="first"/> in the same album: both carry
    /// its link. Never by time alone (plan D4a): in the PC's recordings the history linked 2,150 photos
    /// and videos to their albums, while 440 runs of a sender's photos under 10 s apart had no album
    /// header, so grouping by time would join photos that weren't sent as one. Rows stored before the
    /// core kept the link (25 Dec) have none and show one by one.
    /// </summary>
    public static bool Joins(MessageRow first, MessageRow second) =>
        IsTile(first) && IsTile(second)
        && first.Sender.Id == second.Sender.Id
        && AlbumOf(first) is { } album && album == AlbumOf(second);

    /// <summary>A photo or video that can be a tile: not deleted and not on its way to being deleted.</summary>
    public static bool IsTile(MessageRow row) =>
        row.Kind is MessageKind.Image or MessageKind.Video && !row.Revoked && !row.IsDeleting;

    /// <summary>The item whose caption an album shows under its grid: its one captioned item, if any (<see cref="IsOneGrid"/>).</summary>
    public static MessageRow? CaptionOf(IReadOnlyList<MessageRow> rows) =>
        rows.FirstOrDefault(row => !string.IsNullOrWhiteSpace(row.Caption));

    /// <summary>
    /// The grid's layout (Ashish's phone, 27 Dec): by the count and the first item's stored width and
    /// height, never the loaded picture's, so nothing moves as pictures come. Ashish tried two tall, two
    /// wide, and three with a wide or a tall first one; a pair of one tall and one wide picture wasn't
    /// tried, so the first one decides (open).
    /// </summary>
    public static AlbumLayout LayoutOf(IReadOnlyList<MessageRow> rows) => rows.Count switch
    {
        >= 4 => AlbumLayout.Four,
        3 => IsTall(rows[0]) == true ? AlbumLayout.ThreeTallFirst : AlbumLayout.ThreeWideFirst,
        _ => IsTall(rows[0]) == false ? AlbumLayout.TwoWide : AlbumLayout.TwoTall,
    };

    /// <summary>Taller than wide (a square counts as tall); null when its sides aren't stored.</summary>
    private static bool? IsTall(MessageRow row) =>
        row.Media is { Width: > 0 and var width, Height: > 0 and var height } ? height >= width : null;
}

/// <summary>An album grid's layouts (UX-CHAT-44).</summary>
public enum AlbumLayout
{
    TwoTall,
    TwoWide,
    ThreeWideFirst,
    ThreeTallFirst,
    Four,
}
