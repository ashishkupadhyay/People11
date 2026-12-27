namespace People.Core.Engine;

public enum EntryKind
{
    Message,
    /// <summary>The day the messages below it are from.</summary>
    Date,
    /// <summary>"3 unread messages", above the first one.</summary>
    Unread,
}

/// <summary>One item of an open chat's list.</summary>
/// <param name="Key">Unique in the list and stable: a message's ID, a day's negative number, or <see cref="long.MinValue"/>.</param>
/// <param name="StartsRun">The first bubble of a run: it has the tail and, in a group, the sender's name (UX-CHAT-36).</param>
/// <param name="EndsRun">The last bubble of a run: the normal gap follows it (UX-CHAT-15).</param>
/// <param name="Album">
/// Photos and videos shown as one bubble (UX-CHAT-44), oldest first; then <paramref name="Key"/> is the
/// first one's ID, which stays as more arrive, and <paramref name="Row"/> the newest, whose time shows.
/// </param>
public sealed record ConversationEntry(
    EntryKind Kind,
    long Key,
    MessageRow? Row = null,
    DateOnly Day = default,
    bool StartsRun = true,
    bool EndsRun = true,
    long Unread = 0,
    IReadOnlyList<MessageRow>? Album = null);

/// <summary>
/// Builds an open chat's list from its rows when they change: date separators, the unread line,
/// and where runs start and end (UX-CHAT-12, UX-CHAT-36). Pure, so the rules are tested without
/// the UI, and nothing is measured from the screen.
/// </summary>
public static class ConversationLayout
{
    /// <summary>Messages of one sender further apart than this start a new run (UX-CHAT-15).</summary>
    public static readonly TimeSpan RunGap = TimeSpan.FromMinutes(5);

    public const long UnreadKey = long.MinValue;

    /// <param name="rows">Oldest first.</param>
    /// <param name="read">Read up to here when the chat opened.</param>
    /// <param name="unread">How many were unread then; 0 shows no line.</param>
    /// <param name="complete">The rows reach the chat's oldest message, so a line above them all is right.</param>
    /// <param name="zone">The user's time zone, for the days.</param>
    public static IReadOnlyList<ConversationEntry> Build(
        IReadOnlyList<MessageRow> rows,
        MessagePlace read,
        long unread,
        bool complete,
        TimeZoneInfo zone)
    {
        // A history notice with no words doesn't show (plan-09 C4, item 2; NoticeTypes).
        if (rows.Any(NoticeTypes.IsHidden)) rows = rows.Where(row => !NoticeTypes.IsHidden(row)).ToList();
        var entries = new List<ConversationEntry>(rows.Count + 8);
        var unreadAt = unread > 0 ? FirstUnread(rows, read, complete) : -1;
        DateOnly? day = null;
        MessageRow? previous = null;
        // The last row of an album link's run whose items all stand alone (several captions).
        var aloneUntil = -1;

        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var rowDay = Day(row.TsMs, zone);
            bool breaks = false;
            if (rowDay != day)
            {
                entries.Add(new ConversationEntry(EntryKind.Date, -rowDay.DayNumber - 1, Day: rowDay));
                day = rowDay;
                breaks = true;
            }
            if (i == unreadAt)
            {
                entries.Add(new ConversationEntry(EntryKind.Unread, UnreadKey, Unread: unread));
                breaks = true;
            }

            // An album: the items straight after this one on the same day, up to the unread line (UX-CHAT-44).
            var last = i;
            while (i > aloneUntil && last + 1 < rows.Count && last + 1 != unreadAt && ConversationAlbums.Joins(rows[last], rows[last + 1])
                && Day(rows[last + 1].TsMs, zone) == rowDay)
            {
                last++;
            }
            IReadOnlyList<MessageRow>? album = null;
            if (last - i + 1 >= ConversationAlbums.Smallest)
            {
                album = rows.Skip(i).Take(last - i + 1).ToArray();
                // Captions on two or more items: no grid, every item its own bubble (Ashish's phone test).
                if (!ConversationAlbums.IsOneGrid(album))
                {
                    aloneUntil = last;
                    album = null;
                    last = i;
                }
            }
            else
            {
                last = i;
            }
            var shown = rows[last];
            var next = last + 1 < rows.Count ? rows[last + 1] : null;
            var starts = breaks || previous is null || !Joins(previous, row);
            var ends = next is null || !Joins(shown, next) || Day(next.TsMs, zone) != rowDay || last + 1 == unreadAt;
            entries.Add(new ConversationEntry(EntryKind.Message, row.Id, shown, rowDay, starts, ends, Album: album));
            previous = shown;
            i = last;
        }
        return entries;
    }

    /// <summary>Notices sit in the middle and belong to no run. A missed call is a bubble, as on the phone.</summary>
    public static bool IsNotice(MessageRow row) => row.Kind == MessageKind.System && NoticeTypes.Call(row) is null;

    /// <summary>The first message of someone else after the read place; -1 when the line doesn't show here.</summary>
    private static int FirstUnread(IReadOnlyList<MessageRow> rows, MessagePlace read, bool complete)
    {
        // The read place is above the rows read so far: the line belongs further up, once those come.
        if (rows.Count == 0 || !complete && rows[0].Place > read) return -1;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Place > read && !row.IsMine && !IsNotice(row)) return i;
        }
        return -1;
    }

    private static bool Joins(MessageRow first, MessageRow second) =>
        !IsNotice(first) && !IsNotice(second)
        && first.Sender.Id == second.Sender.Id
        && TimeSpan.FromMilliseconds(second.TsMs - first.TsMs) <= RunGap;

    private static DateOnly Day(long ms, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), zone).DateTime);
}
