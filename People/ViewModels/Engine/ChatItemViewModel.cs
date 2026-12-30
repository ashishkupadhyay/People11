using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;
using People.Helpers;

namespace People.ViewModels.Engine;

/// <summary>
/// One row of the new core's chat list (plan-09 C1). It wraps one immutable <see cref="ChatRow"/>
/// (ADR-P4) and turns it into words once, when the row changes, not on every bind. A new row
/// replaces the old one in place (UX-CHAT-03).
/// </summary>
public sealed partial class ChatItemViewModel : ObservableObject
{
    private static readonly Func<string, string> Text = AppStrings.Get;

    private readonly EngineAvatars? _avatars;
    private bool _shown;

    public ChatItemViewModel(ChatRow row, EngineAvatars? avatars = null)
    {
        _avatars = avatars;
        Row = row;
        Refresh(DateTimeOffset.Now);
    }

    /// <summary>The profile photo in the avatars folder, or null: the initials show (C3b).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsGroupGlyph))]
    public partial string? PicturePath { get; private set; }

    /// <summary>
    /// A group without a photo shows the group glyph. PersonPicture shows that glyph whenever IsGroup
    /// is set, a photo or not, so it is set only without one (C3b retest: groups showed no photo).
    /// </summary>
    public bool ShowsGroupGlyph => IsGroup && PicturePath is null;

    /// <summary>The row came on the screen: its photo is asked for when due (C3b).</summary>
    public void Shown()
    {
        _shown = true;
        _avatars?.Shown(Row);
    }

    public long Id => Row.Id;

    public ChatRow Row { get; private set; }

    public bool IsGroup => Row.Kind != ChatKind.Person;

    /// <summary>The seed of the avatar's colour: the chat's ID, which doesn't change with its name.</summary>
    public string ColorSeed => ChatRowText.ColorSeed(Row);

    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Initials { get; private set; } = string.Empty;

    /// <summary>
    /// The open chat's line under its title, for a chat of two: "Name (You)" in the chat with oneself,
    /// "~name" under the number of someone not in the contacts (C3b retest 3); empty otherwise.
    /// </summary>
    [ObservableProperty]
    public partial string PersonLine { get; private set; } = string.Empty;

    /// <summary>The blue badge after the name, in the list and the header: a verified business, Meta AI (UX-CHAT-61, C5 retest).</summary>
    [ObservableProperty]
    public partial bool IsVerified { get; private set; }

    /// <summary>The preview as one line, when it isn't a deleted message.</summary>
    [ObservableProperty]
    public partial string PreviewLine { get; private set; } = string.Empty;

    /// <summary>"Ana: " or "You: " before the preview's icon and words; empty in a chat of two (UX-CHAT-62).</summary>
    [ObservableProperty]
    public partial string PreviewSender { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string PreviewBody { get; private set; } = string.Empty;

    /// <summary>What the newest message is; <see cref="MessageKind.Missing"/> for none.</summary>
    [ObservableProperty]
    public partial MessageKind PreviewKind { get; private set; }

    /// <summary>The preview's filled icon, a People Icons glyph, or empty (UX-CHAT-62, C4 retest 2).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewIcon), nameof(ShowsPlainIcon), nameof(ShowsPlayedIcon))]
    public partial string PreviewIcon { get; private set; } = string.Empty;

    public bool HasPreviewIcon => PreviewIcon.Length > 0;

    /// <summary>
    /// A played voice note's microphone is in the read ticks' blue, as on the phone's list (D2b test, look 7):
    /// a received one the user played, here or on the phone, or the user's own that was played.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPlainIcon), nameof(ShowsPlayedIcon))]
    public partial bool PreviewPlayed { get; private set; }

    public bool ShowsPlainIcon => HasPreviewIcon && !PreviewPlayed;

    public bool ShowsPlayedIcon => HasPreviewIcon && PreviewPlayed;

    /// <summary>A reaction line: its words run into the quote with no gap (C4 retest 2: "to " Test").</summary>
    [ObservableProperty]
    public partial bool IsReactionLine { get; private set; }

    /// <summary>A deleted message: "You" or the sender before the icon (UX-CHAT-02).</summary>
    [ObservableProperty]
    public partial string DeletedPrefix { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string DeletedText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsDeleted { get; private set; }

    /// <summary>The user left a draft in the chat: the row shows "Draft:" and its words instead of the newest message, as on the phone (D2).</summary>
    [ObservableProperty]
    public partial bool HasDraft { get; private set; }

    /// <summary>The draft's words on one line.</summary>
    [ObservableProperty]
    public partial string DraftText { get; private set; } = string.Empty;

    /// <summary>"Draft:", in the accent colour.</summary>
    public string DraftLabel => Text("EngineRowDraft");

    [ObservableProperty]
    public partial string Time { get; private set; } = string.Empty;

    /// <summary>The badge: the count, -1 for a dot (marked unread), 0 for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCount), nameof(HasNoCount))]
    public partial int Badge { get; private set; }

    /// <summary>Unread messages to count: the time is in the accent colour (a contrast theme: semibold).</summary>
    public bool HasCount => Badge > 0;

    public bool HasNoCount => Badge <= 0;

    [ObservableProperty]
    public partial bool HasBadge { get; private set; }

    [ObservableProperty]
    public partial bool IsPinned { get; private set; }

    /// <summary>The ticks of the user's own last message, for the converters today's list uses.</summary>
    [ObservableProperty]
    public partial People.Core.Models.MessageStatus Status { get; private set; }

    [ObservableProperty]
    public partial bool ShowStatusIcon { get; private set; }

    [ObservableProperty]
    public partial bool IsMuted { get; private set; }

    /// <summary>The bell's tooltip and Narrator's words: "Muted always" or "Muted until 21:30" (UX-CHAT-41).</summary>
    [ObservableProperty]
    public partial string MutedText { get; private set; } = string.Empty;

    /// <summary>Messages disappear in the chat: the timer on the photo, as on the phone (UX-CHAT-84).</summary>
    [ObservableProperty]
    public partial bool HasTimer { get; private set; }

    /// <summary>Whether the user can write in the chat, or why not (D1): the open chat's message box follows it.</summary>
    [ObservableProperty]
    public partial ChatWriting Writing { get; private set; }

    /// <summary>What Narrator reads for the row, in one go (UX-A11Y-04).</summary>
    [ObservableProperty]
    public partial string AccessibleName { get; private set; } = string.Empty;

    public void Update(ChatRow row)
    {
        if (ReferenceEquals(row, Row) || row == Row) return;
        Row = row;
        Refresh(DateTimeOffset.Now);
        // WhatsApp said the photo changed while the row was on the screen.
        if (_shown) _avatars?.Shown(row);
    }

    private void Refresh(DateTimeOffset now)
    {
        var row = Row;
        // A group's typists are named; whether it is one comes with the row.
        if (_typing is { } typing) TypingLine = EngineTyping.Line(typing, IsGroup, Text);
        PicturePath = _avatars?.PathOf(row);
        _avatars?.Read(row);
        Title = ChatRowText.Title(row, Text);
        // The chat with oneself shows the user's initials, not those of "Personal notes".
        Initials = IsGroup ? string.Empty : People.Core.Models.Chat.ExtractInitials(ChatRowText.OwnName(row) ?? Title);
        PersonLine = ChatRowText.SelfLine(row, Text) ?? ChatRowText.BusinessLine(row, Text) ?? ChatRowText.ChosenNameLine(row) ?? string.Empty;
        IsVerified = ChatRowText.ShowsBadge(row);

        var (sender, body, deleted) = ChatRowText.Preview(row, Text);
        IsDeleted = deleted;
        DeletedText = deleted ? body : string.Empty;
        PreviewLine = ChatRowText.PreviewLine(row, Text);
        // In a chat of two the ticks say it was the user's, as on the phone (UX-CHAT-69); Narrator still hears "You".
        var visibleSender = ChatRowText.ShowsSender(row) ? sender : string.Empty;
        DeletedPrefix = deleted && visibleSender.Length > 0 ? AppStrings.Format(ChatRowText.SenderFormat, visibleSender, string.Empty).TrimEnd() : string.Empty;
        PreviewIcon = ChatRowText.PreviewIcon(row, Text);
        PreviewPlayed = ChatRowText.PreviewPlayed(row);
        IsReactionLine = row.Preview is { Reaction: not null };
        if (ChatRowText.ReactionParts(row, Text) is { } reaction)
        {
            // The icon of what was reacted to goes inside the quote (UX-CHAT-66); no ticks.
            PreviewSender = reaction.Before;
            PreviewKind = reaction.Kind;
            PreviewBody = reaction.After;
        }
        else
        {
            // The same line in three parts, for the icon after the sender (UX-CHAT-62).
            PreviewSender = !deleted && visibleSender.Length > 0 ? AppStrings.Format(ChatRowText.SenderFormat, visibleSender, string.Empty) : string.Empty;
            PreviewBody = deleted ? string.Empty : body;
            PreviewKind = !deleted && row.Preview is { } shown ? shown.Kind : MessageKind.Missing;
        }
        // A draft takes the newest message's place, ticks and all (D2, as on the phone).
        HasDraft = row.Draft is not null;
        DraftText = row.Draft?.ReplaceLineEndings(" ") ?? string.Empty;
        if (HasDraft)
        {
            IsDeleted = false;
            PreviewSender = PreviewBody = PreviewIcon = string.Empty;
            PreviewPlayed = false;
            PreviewKind = MessageKind.Missing;
            IsReactionLine = false;
        }
        // A call has no ticks (UX-CHAT-70).
        ShowStatusIcon = !HasDraft && row.Preview is { Sender.IsMe: true, Revoked: false, Reaction: null } and not { Kind: MessageKind.System };
        Status = row.Preview is { } preview ? StatusOf(preview) : default;

        Time = ChatRowText.RowTime(row, now, Text);
        var unread = (int)Math.Clamp(row.Unread, 0, int.MaxValue);
        Badge = unread > 0 ? unread : row.MarkedUnread ? -1 : 0;
        HasBadge = Badge != 0;
        IsPinned = row.IsPinned;
        IsMuted = row.IsMutedAt(now.ToUnixTimeMilliseconds());
        MutedText = !IsMuted ? string.Empty : MutedWords(row.MutedUntilMs, now);
        HasTimer = row.EphemeralExpiryS > 0;
        Writing = row.Writing;

        var parts = new List<string>(6) { Title };
        if (unread > 0) parts.Add(AppStrings.Format("EngineRowUnread", unread));
        else if (row.MarkedUnread) parts.Add(Text("EngineRowMarkedUnread"));
        if (IsPinned) parts.Add(Text("EngineRowPinned"));
        if (IsMuted) parts.Add(MutedText);
        if (HasTimer) parts.Add(Text("EngineRowDisappearing"));
        if (IsTyping) parts.Add(TypingLine);
        else if (HasDraft) parts.Add(AppStrings.Format("EngineRowDraftName", DraftText));
        else if (PreviewLine.Length > 0) parts.Add(PreviewLine);
        if (Time.Length > 0) parts.Add(Time);
        AccessibleName = string.Join(", ", parts);
    }

    /// <summary>Until when, in the user's own time format: the time alone today, else the date with it.</summary>
    internal static string MutedWords(long untilMs, DateTimeOffset now)
    {
        if (untilMs == ChatRow.MutedAlways) return Text("EngineRowMutedAlways");
        var until = DateTimeOffset.FromUnixTimeMilliseconds(untilMs).ToOffset(now.Offset);
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var when = until.Date == now.Date ? until.ToString("t", culture) : until.ToString("g", culture);
        return AppStrings.Format("EngineRowMutedUntil", when);
    }

    private static People.Core.Models.MessageStatus StatusOf(PreviewRow preview) => preview switch
    {
        { SendError: not null } => People.Core.Models.MessageStatus.Failed,
        { Ack: MessageAck.Pending } => People.Core.Models.MessageStatus.Sending,
        { Ack: MessageAck.Server } => People.Core.Models.MessageStatus.Sent,
        { Ack: MessageAck.Delivered } => People.Core.Models.MessageStatus.Delivered,
        _ => People.Core.Models.MessageStatus.Read,
    };
}
