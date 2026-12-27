using System.Globalization;

namespace People.Core.Engine;

/// <summary>One line of message info: a person (or, in a chat of two, what happened) and when.</summary>
public sealed record InfoLine(string Name, string When, PersonRow? Person = null);

/// <summary>A part of message info: "Read by", "Delivered to" and so on, with its lines; no title in a chat of two.</summary>
public sealed record InfoSection(string Title, IReadOnlyList<InfoLine> Lines);

/// <summary>
/// The words of message info (plan-09 D3, F-MSG-08, UX-CHAT-115), as the phone's "Message info"
/// has them. A group lists who played (a voice note), read, and got it, each person once, at the
/// furthest they went, earliest first, then who hasn't got it yet. A chat of two has the times
/// themselves: Read and Delivered, and Played for a voice note; a time not come yet shows a dash.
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

    public static IReadOnlyList<InfoSection> Sections(MessageInfo info, bool voice, DateOnly today, TimeZoneInfo zone, Func<string, string> text)
    {
        string At(long? ms) => ms is > 0 and long at ? Moment(at, today, zone, text) : text(NotYet);
        if (!info.Group)
        {
            var person = info.People.FirstOrDefault();
            var lines = new List<InfoLine>();
            if (voice) lines.Add(new InfoLine(text(Played), At(person?.PlayedMs)));
            lines.Add(new InfoLine(text(Read), At(person?.ReadMs)));
            lines.Add(new InfoLine(text(Delivered), At(person?.DeliveredMs)));
            return [new InfoSection(string.Empty, lines)];
        }

        var sections = new List<InfoSection>();
        void Add(string title, IEnumerable<MessageInfoPerson> people, Func<MessageInfoPerson, long?> time)
        {
            var lines = people.OrderBy(got => time(got) ?? long.MaxValue)
                .ThenBy(got => MessageText.SenderName(got.Person, text), StringComparer.CurrentCulture)
                .Select(got => new InfoLine(MessageText.SenderName(got.Person, text), time(got) is { } ms ? At(ms) : string.Empty, got.Person))
                .ToList();
            if (lines.Count > 0) sections.Add(new InfoSection(text(title), lines));
        }
        var played = voice ? info.People.Where(got => got.PlayedMs is not null).ToList() : [];
        var read = info.People.Where(got => got.ReadMs is not null).Except(played).ToList();
        var delivered = info.People.Where(got => got.DeliveredMs is not null).Except(played).Except(read).ToList();
        Add(PlayedBy, played, got => got.PlayedMs);
        Add(ReadBy, read, got => got.ReadMs);
        Add(DeliveredTo, delivered, got => got.DeliveredMs);
        Add(Waiting, info.People.Except(played).Except(read).Except(delivered), _ => null);
        return sections;
    }

    /// <summary>"Today at 14:02", "Yesterday at 09:15", "Monday at 18:30", then the date.</summary>
    public static string Moment(long ms, DateOnly today, TimeZoneInfo zone, Func<string, string> text)
    {
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), zone);
        var day = MessageText.Day(DateOnly.FromDateTime(local.DateTime), today, text);
        return string.Format(CultureInfo.CurrentCulture, text(When), day, MessageText.Time(ms, zone));
    }
}
