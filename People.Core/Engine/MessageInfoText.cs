using System.Globalization;

namespace People.Core.Engine;

/// <summary>
/// The mark beside a part of message info, as on the phone (d8 retest): the microphone in blue for
/// played, the double tick in blue for read, the double tick in grey for delivered, one grey tick for
/// not yet. Glyphs that differ, never colour alone (UX-CHAT-16).
/// </summary>
public enum InfoMark
{
    None,
    Played,
    Read,
    Delivered,
    Waiting,
}

/// <summary>One line of message info: a person (or, in a chat of two, what happened, with its mark) and when.</summary>
public sealed record InfoLine(string Name, string When, PersonRow? Person = null, InfoMark Mark = InfoMark.None);

/// <summary>A part of message info: "Read by", "Delivered to" and so on, with its lines and mark; no title in a chat of two.</summary>
public sealed record InfoSection(string Title, IReadOnlyList<InfoLine> Lines, InfoMark Mark = InfoMark.None);

/// <summary>A fact about a message's file for message info: "Size", "2.4 MB".</summary>
public sealed record InfoFact(string Label, string Value);

/// <summary>
/// The words of message info (plan-09 D3, F-MSG-08, UX-CHAT-115), as the phone's "Message info"
/// has them. A group lists who played (a voice note), read, and got it, each person once, at the
/// furthest they went, earliest first; under "Read by" and "Delivered to", how many haven't yet
/// ("3 remaining", d9 retest), as on the phone. A photo or video is "seen", not "read". A chat of
/// two has the times themselves: Read (Seen) and Delivered, and Played for a voice note; a time not
/// come yet shows a dash.
/// </summary>
public static class MessageInfoText
{
    public const string PlayedBy = "EngineInfoPlayedBy";
    public const string ReadBy = "EngineInfoReadBy";
    public const string DeliveredTo = "EngineInfoDeliveredTo";
    public const string Waiting = "EngineInfoWaiting";
    public const string Played = "EngineInfoPlayed";
    public const string Read = "EngineInfoRead";
    public const string Delivered = "EngineInfoDelivered";
    public const string NotYet = "EngineInfoNotYet";
    public const string When = "EngineInfoWhen";
    public const string SeenBy = "EngineInfoSeenBy";
    public const string Seen = "EngineInfoSeen";
    public const string Remaining = "EngineInfoRemaining";

    /// <summary>A photo, video or GIF: the phone says "Seen" of it, and "Read" of words.</summary>
    public static bool IsSeen(MessageKind kind) => kind is MessageKind.Image or MessageKind.Video or MessageKind.Gif or MessageKind.ViewOnce;

    public static IReadOnlyList<InfoSection> Sections(MessageInfo info, bool voice, DateOnly today, TimeZoneInfo zone, Func<string, string> text, bool seen = false)
    {
        string At(long? ms) => ms is > 0 and long at ? Moment(at, today, zone, text) : text(NotYet);
        if (!info.Group)
        {
            var person = info.People.FirstOrDefault();
            var lines = new List<InfoLine>();
            if (voice) lines.Add(new InfoLine(text(Played), At(person?.PlayedMs), Mark: InfoMark.Played));
            lines.Add(new InfoLine(text(seen ? Seen : Read), At(person?.ReadMs), Mark: InfoMark.Read));
            lines.Add(new InfoLine(text(Delivered), At(person?.DeliveredMs), Mark: InfoMark.Delivered));
            return [new InfoSection(string.Empty, lines)];
        }

        var sections = new List<InfoSection>();
        // "N remaining" under a part: how many of those it went to haven't got that far, as on the phone.
        void Add(string title, InfoMark mark, IEnumerable<MessageInfoPerson> people, Func<MessageInfoPerson, long?> time, int remaining = 0)
        {
            var lines = people.OrderBy(got => time(got) ?? long.MaxValue)
                .ThenBy(got => MessageText.SenderName(got.Person, text), StringComparer.CurrentCulture)
                .Select(got => new InfoLine(MessageText.SenderName(got.Person, text), time(got) is { } ms ? At(ms) : string.Empty, got.Person))
                .ToList();
            if (remaining > 0) lines.Add(new InfoLine(string.Format(CultureInfo.CurrentCulture, text(Remaining), remaining), string.Empty));
            if (lines.Count > 0) sections.Add(new InfoSection(text(title), lines, mark));
        }
        var played = voice ? info.People.Where(got => got.PlayedMs is not null).ToList() : [];
        var read = info.People.Where(got => got.ReadMs is not null).Except(played).ToList();
        var delivered = info.People.Where(got => got.DeliveredMs is not null).Except(played).Except(read).ToList();
        var all = info.People.Count;
        if (voice) Add(PlayedBy, InfoMark.Played, played, got => got.PlayedMs, all - played.Count);
        Add(seen ? SeenBy : ReadBy, InfoMark.Read, read, got => got.ReadMs, all - played.Count - read.Count);
        Add(DeliveredTo, InfoMark.Delivered, delivered, got => got.DeliveredMs, all - played.Count - read.Count - delivered.Count);
        return sections;
    }

    public const string FileName = "EngineInfoFileName";
    public const string FileType = "EngineInfoFileType";
    public const string FileSize = "EngineInfoFileSize";
    public const string FileSides = "EngineInfoFileSides";
    public const string FileSidesValue = "EngineInfoFileSidesValue";
    public const string FileLength = "EngineInfoFileLength";
    public const string FileQuality = "EngineInfoFileQuality";
    public const string FileHd = "EngineInfoFileHd";
    public const string FilePages = "EngineInfoFilePages";
    public const string FileHere = "EngineInfoFileHere";
    public const string Yes = "EngineInfoYes";
    public const string No = "EngineInfoNo";

    /// <summary>
    /// What message info tells of the message's file (d8 retest: "as much info about the file itself"):
    /// its name, type, size, sides, length, HD, pages, and whether it is on this PC. Only what the
    /// message carries; a fact it doesn't carry has no line. None for a message without a file.
    /// </summary>
    public static IReadOnlyList<InfoFact> FileFacts(MessageRow row, Func<string, string> text, IFormatProvider? culture = null, HdCopyInfo? hd = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (row.Media is not { } media) return [];
        // Sent with its HD copy: what the other side gets in HD is that copy (d9 retest).
        if (hd is { Size: > 0 }) media = media with { Hd = true, Size = hd.Size, Width = hd.Width > 0 ? hd.Width : media.Width, Height = hd.Height > 0 ? hd.Height : media.Height };
        var facts = new List<InfoFact>();
        if (!string.IsNullOrWhiteSpace(media.FileName)) facts.Add(new(text(FileName), media.FileName));
        if (TypeOf(media) is { } type) facts.Add(new(text(FileType), type));
        if (media.Size is > 0 and var size) facts.Add(new(text(FileSize), MessageText.Size(size, culture)));
        if (media.Width is > 0 and var width && media.Height is > 0 and var height)
        {
            facts.Add(new(text(FileSides), string.Format(culture, text(FileSidesValue), width, height)));
        }
        if (media.DurationMs is > 0 and var ms) facts.Add(new(text(FileLength), MessageText.Duration(ms)));
        if (MediaQuality.ShowsHd(row.Kind, media.Hd, media.Width, media.Height)) facts.Add(new(text(FileQuality), text(FileHd)));
        if (MessageText.PagesOf(row) is > 0 and var pages) facts.Add(new(text(FilePages), pages.ToString(culture)));
        facts.Add(new(text(FileHere), text(media.State == MediaState.Here ? Yes : No)));
        return facts;
    }

    /// <summary>"PDF" from the file's name, else "JPEG" from its type ("image/jpeg"); null when neither says.</summary>
    internal static string? TypeOf(MediaRow media)
    {
        var dot = media.FileName?.LastIndexOf('.') ?? -1;
        if (dot >= 0 && dot < media.FileName!.Length - 1 && media.FileName.Length - dot <= 6)
        {
            return media.FileName[(dot + 1)..].ToUpperInvariant();
        }
        if (string.IsNullOrWhiteSpace(media.Mime)) return null;
        var mime = media.Mime.Split(';')[0].Trim();
        var slash = mime.IndexOf('/');
        if (slash < 0 || slash == mime.Length - 1) return null;
        var sub = mime[(slash + 1)..];
        if (sub.StartsWith("x-", StringComparison.OrdinalIgnoreCase)) sub = sub[2..];
        return sub.Length is > 0 and <= 12 ? sub.ToUpperInvariant() : null;
    }

    /// <summary>"Today at 14:02", "Yesterday at 09:15", "Monday at 18:30", then the date.</summary>
    public static string Moment(long ms, DateOnly today, TimeZoneInfo zone, Func<string, string> text)
    {
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), zone);
        var day = MessageText.Day(DateOnly.FromDateTime(local.DateTime), today, text);
        return string.Format(CultureInfo.CurrentCulture, text(When), day, MessageText.Time(ms, zone));
    }
}
