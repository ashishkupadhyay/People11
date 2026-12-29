using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>
/// The message info pane (plan-09 D3, F-MSG-08, UX-CHAT-115): the user's own message, when it was
/// sent, and who got, read and played it. Read again whenever the message's row changes, so a
/// receipt that comes while it is open shows.
/// </summary>
public sealed partial class MessageInfoViewModel : ObservableObject
{
    private readonly IEngineClient _engine;
    private readonly ILogger? _logger;
    private readonly Func<string, string> _text;
    private int _reads;

    internal MessageInfoViewModel(IEngineClient engine, MessageItemViewModel item, ILogger? logger, Func<string, string> text)
    {
        _engine = engine;
        _logger = logger;
        _text = text;
        Item = item;
        Row = item.Row;
    }

    /// <summary>The message's bubble in the chat, focused again when the pane closes.</summary>
    public MessageItemViewModel Item { get; }

    /// <summary>The row the pane last read for; another one means a change came.</summary>
    internal MessageRow? Row { get; private set; }

    public long MessageId => Row?.Id ?? 0;

    /// <summary>A photo or video: its picture beside the caption, as on the phone (d9 retest).</summary>
    public bool HasPicture => Item.HasPicture && (Item.Picture is not null || PicturePath is not null);

    /// <summary>The sharp picture when it is on this PC: the photo, or a video's first frame.</summary>
    public string? PicturePath => Item.SharpPath ?? Item.VideoFramePath;

    /// <summary>The message's words, or what it is ("Photo"), as a quote names it.</summary>
    [ObservableProperty] public partial string Words { get; private set; } = string.Empty;

    /// <summary>"Today at 14:02".</summary>
    [ObservableProperty] public partial string Sent { get; private set; } = string.Empty;

    /// <summary>What is known of the message's file: name, type, size and so on (d8 retest); none without a file.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFacts))]
    public partial IReadOnlyList<InfoFact> Facts { get; private set; } = [];

    public bool HasFacts => Facts.Count > 0;

    [ObservableProperty] public partial IReadOnlyList<InfoSection> Sections { get; private set; } = [];

    /// <summary>The sections as one list for the pane's virtualising repeater (PERF-LIST-01): a title, then its lines.</summary>
    [ObservableProperty] public partial IReadOnlyList<InfoRow> Rows { get; private set; } = [];

    partial void OnSectionsChanged(IReadOnlyList<InfoSection> value)
    {
        var rows = new List<InfoRow>();
        foreach (var section in value)
        {
            if (section.Title.Length > 0) rows.Add(new InfoRow(section.Title, string.Empty, string.Empty, string.Empty, section.Mark));
            foreach (var line in section.Lines)
            {
                var spoken = line.When.Length == 0 ? line.Name : string.Format(System.Globalization.CultureInfo.CurrentCulture, _text("EngineInfoLine"), line.Name, line.When);
                rows.Add(new InfoRow(string.Empty, line.Name, line.When, spoken, line.Mark));
            }
        }
        Rows = rows;
    }

    /// <summary>A group whose members People doesn't know yet, and nobody's receipt came.</summary>
    [ObservableProperty] public partial bool IsNobodyKnown { get; private set; }

    [ObservableProperty] public partial bool IsLoading { get; private set; } = true;

    internal async Task ReadAsync(MessageRow row, ConversationContext context)
    {
        Row = row;
        var read = ++_reads;
        Words = Quotes.Of(row, context.IsGroup, _text).Words;
        Facts = MessageInfoText.FileFacts(row, _text);
        try
        {
            var info = await _engine.MessageInfoAsync(row.Id);
            if (read != _reads) return;
            if (info is null)
            {
                Sections = [];
                IsNobodyKnown = false;
                return;
            }
            Sent = MessageInfoText.Moment(info.SentMs, context.Today, context.Zone, _text);
            if (info.Hd is not null) Facts = MessageInfoText.FileFacts(row, _text, hd: info.Hd);
            Sections = MessageInfoText.Sections(info, row.Kind is MessageKind.Voice or MessageKind.VideoNote, context.Today, context.Zone, _text,
                seen: MessageInfoText.IsSeen(row.Kind));
            IsNobodyKnown = info.Group && info.People.Count == 0;
        }
        catch (EngineException ex)
        {
            // Only the kind of failure: no IDs or names (SEC-LOG-01).
            _logger?.LogWarning("Message info couldn't be read: {Error}", ex.Error);
        }
        finally
        {
            if (read == _reads) IsLoading = false;
        }
    }
}

/// <summary>
/// A row of the message info pane: a section's title (<see cref="Header"/>), or a person or time and
/// when; the mark beside it as on the phone: a group's on its titles, a chat of two's on its lines.
/// </summary>
public sealed record InfoRow(string Header, string Name, string When, string Spoken, InfoMark Mark = InfoMark.None)
{
    public bool IsHeader => Header.Length > 0;

    public bool IsLine => Header.Length == 0;

    public bool HasMark => Mark != InfoMark.None;

    /// <summary>The double tick: read in blue, delivered in grey.</summary>
    public bool ShowsReadTicks => Mark == InfoMark.Read;

    public bool ShowsDeliveredTicks => Mark == InfoMark.Delivered;

    /// <summary>One grey tick: not delivered yet.</summary>
    public bool ShowsWaitingTick => Mark == InfoMark.Waiting;

    /// <summary>The microphone in the read ticks' blue: played, as a played voice note shows on the phone.</summary>
    public bool ShowsPlayedMark => Mark == InfoMark.Played;
}
