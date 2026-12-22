using System;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;
using People.Core.Models;
using People.Helpers;

namespace People.ViewModels.Engine;

/// <summary>
/// One item of an open chat of the new core (plan-09 C2): a date, the unread line, a notice or a
/// bubble. It turns one <see cref="ConversationEntry"/> into words and shapes once, when the entry
/// changes, not on every bind (UX-CHAT-12), and is replaced in place when its row changes.
/// </summary>
public sealed partial class MessageItemViewModel : ObservableObject
{
    private static readonly Func<string, string> Text = AppStrings.Get;

    /// <summary>A picture's box: its width, and the tallest and widest shapes it takes (UX-CHAT-38).</summary>
    private const double PictureWidth = 260;
    private const double TallestRatio = 4.0 / 3.0;
    private const double WidestRatio = 9.0 / 16.0;
    private const double StickerSize = 160;


    private readonly Func<long, Task<byte[]?>> _readPicture;
    private bool _pictureAsked;
    private bool _shown;

    public MessageItemViewModel(ConversationEntry entry, ConversationContext context, Func<long, Task<byte[]?>> readPicture)
    {
        _readPicture = readPicture;
        Kind = entry.Kind;
        Key = entry.Key;
        IsMine = entry.Row?.IsMine == true;
        IsNotice = entry.Row is { } row && ConversationLayout.IsNotice(row);
        Update(entry, context);
    }

    public EntryKind Kind { get; }

    public long Key { get; }

    public MessageRow? Row { get; private set; }

    public bool IsMine { get; }

    public bool IsNotice { get; }

    /// <summary>The template: "Date", "Unread", "Notice", "Mine" or "Theirs".</summary>
    public string Template => Kind switch
    {
        EntryKind.Date => "Date",
        EntryKind.Unread => "Unread",
        _ when IsNotice => "Notice",
        _ => IsMine ? "Mine" : "Theirs",
    };

    /// <summary>A date's or the unread line's words, or a notice's.</summary>
    [ObservableProperty] public partial string Line { get; private set; } = string.Empty;

    [ObservableProperty] public partial string AccessibleName { get; private set; } = string.Empty;

    /// <summary>The gap above: larger where a run starts (UX-CHAT-15).</summary>
    [ObservableProperty] public partial double TopGap { get; private set; }

    /// <summary>The first bubble of a run (UX-CHAT-36).</summary>
    [ObservableProperty] public partial bool StartsRun { get; private set; }

    /// <summary>The last bubble of a run.</summary>
    [ObservableProperty] public partial bool EndsRun { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTail))]
    public partial bool HasTail { get; private set; }


    [ObservableProperty] public partial bool ShowSender { get; private set; }

    [ObservableProperty] public partial string SenderName { get; private set; } = string.Empty;

    /// <summary>The colour seed of the sender's name: their ID, which doesn't change with the name.</summary>
    [ObservableProperty] public partial string SenderSeed { get; private set; } = string.Empty;

    [ObservableProperty] public partial string Forwarded { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool HasQuote { get; private set; }

    [ObservableProperty] public partial string QuoteSender { get; private set; } = string.Empty;

    [ObservableProperty] public partial string QuoteSeed { get; private set; } = string.Empty;

    [ObservableProperty] public partial string QuoteText { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool HasPicture { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotSticker), nameof(ShowStickerPlaceholder))]
    public partial bool IsSticker { get; private set; }

    /// <summary>Photos and videos have a placeholder and a shade; a sticker sits on the chat's background.</summary>
    public bool IsNotSticker => !IsSticker;

    /// <summary>A sticker without its small picture: a quiet glyph (C2 test: they showed as empty boxes).</summary>
    public bool ShowStickerPlaceholder => IsSticker && Picture is null;

    [ObservableProperty] public partial double PictureBoxWidth { get; private set; }

    [ObservableProperty] public partial double PictureBoxHeight { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStickerPlaceholder))]
    public partial byte[]? Picture { get; private set; }

    /// <summary>A video's glyph and length on the picture (UX-CHAT-35).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVideoLength))]
    public partial string VideoLength { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool HasCard { get; private set; }

    [ObservableProperty] public partial string CardGlyph { get; private set; } = string.Empty;

    [ObservableProperty] public partial string CardTitle { get; private set; } = string.Empty;

    [ObservableProperty] public partial string CardDetail { get; private set; } = string.Empty;

    [ObservableProperty] public partial string Body { get; private set; } = string.Empty;

    /// <summary>Words that say what happened rather than what was written: deleted, waiting, can't show.</summary>
    [ObservableProperty] public partial bool IsBodyNote { get; private set; }

    [ObservableProperty] public partial bool IsRevoked { get; private set; }

    [ObservableProperty] public partial double BodySize { get; private set; } = 14;

    [ObservableProperty] public partial string Time { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool IsEdited { get; private set; }

    [ObservableProperty] public partial bool IsStarred { get; private set; }

    [ObservableProperty] public partial MessageStatus Status { get; private set; }

    [ObservableProperty] public partial string Reactions { get; private set; } = string.Empty;

    public bool HasBody => Body.Length > 0;

    /// <summary>A picture with nothing else to show is its own bubble, without a frame (UX-CHAT-37).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFramed), nameof(ShowTail))]
    public partial bool IsFrameless { get; private set; }

    public bool IsFramed => !IsFrameless;

    public bool ShowTail => HasTail && !IsFrameless;


    /// <summary>The shade along a picture's bottom, for the words on it (UX-CHAT-35, UX-CHAT-39).</summary>
    [ObservableProperty] public partial bool ShowShade { get; private set; }

    [ObservableProperty] public partial bool IsHd { get; private set; }

    public bool HasVideoLength => VideoLength.Length > 0;

    /// <summary>Plain words: a <c>TextBlock</c>, lighter than a <c>RichTextBlock</c> (PERF-LIST-04).</summary>
    public bool ShowPlainBody => HasBody && !IsBodyNote && !HasLinks;

    /// <summary>Words with web links, which open only through the allowlist of SEC-FILE-05.</summary>
    public bool ShowLinkBody => HasBody && !IsBodyNote && HasLinks;

    public bool HasLinks => Body.Contains("http", StringComparison.OrdinalIgnoreCase);

    [ObservableProperty] public partial string EditedLabel { get; private set; } = string.Empty;

    public bool HasForwarded => Forwarded.Length > 0;

    public bool HasReactions => Reactions.Length > 0;

    /// <summary>Reads the stored small picture the first time the item shows (plan C2 decision 3).</summary>
    public async void ShowPicture()
    {
        _shown = true;
        if (_pictureAsked || Picture is not null || !HasPicture || Row is not { HasThumbnail: true } row) return;
        _pictureAsked = true;
        try
        {
            Picture = await _readPicture(row.Id);
        }
        catch (EngineException)
        {
            _pictureAsked = false; // asked again when it shows again
        }
    }

    public void Update(ConversationEntry entry, ConversationContext context)
    {
        var row = entry.Row;
        Row = row;
        switch (Kind)
        {
            case EntryKind.Date:
                Line = MessageText.Day(entry.Day, context.Today, Text);
                AccessibleName = Line;
                return;
            case EntryKind.Unread:
                Line = MessageText.UnreadLine(entry.Unread, Text);
                AccessibleName = Line;
                return;
        }
        if (row is null) return;

        AccessibleName = MessageText.AccessibleName(row, context.Zone, Text);
        if (IsNotice)
        {
            Line = MessageText.Notice(row, Text);
            TopGap = 8;
            return;
        }

        // UX-CHAT-15, UX-CHAT-36: a run's first bubble has the tail on its sender's top corner;
        // the joined sides are tighter (the shapes are in EngineBubbleShape).
        HasTail = entry.StartsRun;
        StartsRun = entry.StartsRun;
        EndsRun = entry.EndsRun;
        TopGap = entry.StartsRun ? 8 : 2;

        ShowSender = context.IsGroup && !IsMine && entry.StartsRun;
        SenderName = MessageText.SenderName(row.Sender, Text);
        SenderSeed = Seed(row.Sender);
        Forwarded = MessageText.ForwardedLabel(row, Text);
        OnPropertyChanged(nameof(HasForwarded));

        HasQuote = row.Quote is not null;
        if (row.Quote is { } quote)
        {
            QuoteSender = quote.Sender is { } quoted ? MessageText.SenderName(quoted, Text) : string.Empty;
            QuoteSeed = quote.Sender is { } seed ? Seed(seed) : string.Empty;
            QuoteText = quote.Preview ?? (quote.Kind is { } kind ? MessageText.KindWord(kind, Text) : string.Empty);
        }

        ShowMedia(row);
        IsRevoked = row.Revoked;
        IsBodyNote = row.Revoked || row.Kind is MessageKind.Undecryptable or MessageKind.Unsupported or MessageKind.Missing;
        // A card already says a poll's question, an event's name and an invite's words; a caption shows below the rest.
        Body = HasCard && row.Kind is MessageKind.Poll or MessageKind.Event or MessageKind.GroupInvite ? string.Empty : MessageText.Body(row, Text);
        BodySize = row.Kind == MessageKind.Text && MessageText.EmojiCount(row.Text) > 0 ? 32 : 14;
        OnPropertyChanged(nameof(HasBody));
        OnPropertyChanged(nameof(ShowPlainBody));
        OnPropertyChanged(nameof(ShowLinkBody));

        // UX-CHAT-37: a picture alone is its own bubble; with words, a name, a quote or "Forwarded" it has a frame.
        IsFrameless = HasPicture && Body.Length == 0 && !HasQuote && !HasForwarded && !ShowSender;
        IsHd = HasPicture && row.Media?.Hd == true;
        ShowShade = HasPicture && (IsFrameless || HasVideoLength || IsHd);

        Time = MessageText.Time(row.TsMs, context.Zone);
        IsEdited = row.IsEdited && !row.Revoked;
        EditedLabel = IsEdited ? Text(MessageText.Edited) : string.Empty;
        IsStarred = row.Starred;
        Status = row switch
        {
            { SendError: not null } => MessageStatus.Failed,
            { Ack: MessageAck.Pending } => MessageStatus.Sending,
            { Ack: MessageAck.Server } => MessageStatus.Sent,
            { Ack: MessageAck.Delivered } => MessageStatus.Delivered,
            _ => MessageStatus.Read,
        };
        Reactions = MessageText.ReactionSummary(row.Reactions);
        OnPropertyChanged(nameof(HasReactions));

        // A small picture that came after the bubble showed.
        if (_shown && Picture is null)
        {
            _pictureAsked = false;
            ShowPicture();
        }
    }

    private void ShowMedia(MessageRow row)
    {
        var picture = !row.Revoked && row.Kind is MessageKind.Image or MessageKind.Video or MessageKind.Gif or MessageKind.Sticker or MessageKind.VideoNote;
        HasPicture = picture;
        IsSticker = picture && row.Kind == MessageKind.Sticker;
        HasCard = !picture && !row.Revoked && row.Kind is not (MessageKind.Text or MessageKind.Undecryptable or MessageKind.Unsupported or MessageKind.Missing);
        if (picture)
        {
            if (IsSticker)
            {
                PictureBoxWidth = PictureBoxHeight = StickerSize;
            }
            else
            {
                // UX-CHAT-38: the media's shape within limits; square when the message has none.
                var media = row.Media;
                var ratio = media is { Width: > 0, Height: > 0 } ? (double)media.Height!.Value / media.Width!.Value : 1;
                PictureBoxWidth = PictureWidth;
                PictureBoxHeight = PictureWidth * Math.Clamp(ratio, WidestRatio, TallestRatio);
            }
            VideoLength = row.Kind is MessageKind.Video or MessageKind.VideoNote ? MessageText.Duration(row.Media?.DurationMs) : string.Empty;
        }
        if (HasCard)
        {
            var card = MessageText.Card(row, Text);
            CardGlyph = card.Glyph;
            CardTitle = card.Title;
            CardDetail = card.Detail;
        }
    }

    private static string Seed(PersonRow person) =>
        person.Jid ?? person.Id.ToString(CultureInfo.InvariantCulture);
}

/// <summary>What every item of one open chat needs to know.</summary>
public sealed record ConversationContext(bool IsGroup, TimeZoneInfo Zone, DateOnly Today);
