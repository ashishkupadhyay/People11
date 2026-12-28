using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>The bubble at the chat's end (UX-CHAT-105) and the header's "typing�" (plan-09 D2, UX-CHAT-95) and the user's presence in the open chat.</summary>
public sealed partial class EngineConversationViewModel
{
    private readonly EnginePresence? _presence;
    /// <summary>The new core's notifications: a chat's go when it opens (D5a).</summary>
    private readonly EngineNotifications? _notifications;
    private EngineTyping? _typing;

    /// <summary>Who types in the open chat, as the header says it; empty when nobody does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTyping), nameof(ShowsSubtitle))]
    public partial string TypingLine { get; private set; } = string.Empty;

    public bool IsTyping => TypingLine.Length > 0;

    /// <summary>The members or the person's line, unless "typing�" stands in its place, as on the phone.</summary>
    public bool ShowsSubtitle => !IsTyping && Subtitle.Length > 0;

    partial void OnSubtitleChanged(string value) => OnPropertyChanged(nameof(ShowsSubtitle));

    private void WatchTyping(EngineTyping? typing)
    {
        _typing = typing;
        if (typing is null) return;
        typing.Changed += (_, chats) => _dispatcher.Enqueue(() =>
        {
            if (ChatId != 0 && chats.Contains(ChatId)) ShowTyping();
        });
    }

    /// <summary>
    /// The bubble with three moving dots at the end of the chat while the other side types or records
    /// (UX-CHAT-105, D2 test), as on the phone; in a group with the first typist's photo and name, as
    /// their bubbles have them.
    /// </summary>
    [ObservableProperty] public partial bool ShowsTypingBubble { get; private set; }

    [ObservableProperty] public partial bool ShowsTypist { get; private set; }

    [ObservableProperty] public partial string TypistName { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTypistNumber))]
    public partial string? TypistNumber { get; private set; }

    public bool HasTypistNumber => TypistNumber is not null;

    [ObservableProperty] public partial string TypistInitials { get; private set; } = string.Empty;

    [ObservableProperty] public partial string TypistSeed { get; private set; } = string.Empty;

    [ObservableProperty] public partial string? TypistPicturePath { get; private set; }

    /// <summary>The typist whose photo was asked for, so the same one isn't asked again.</summary>
    private string? _typistPhotoOf;

    private void ShowTyping()
    {
        var typing = ChatId != 0 ? _typing?.In(ChatId) : null;
        TypingLine = typing is null ? string.Empty : EngineTyping.Line(typing, IsGroup, Text);
        ShowsTypingBubble = typing is not null;
        var typist = IsGroup && typing is { Who.Count: > 0 } ? typing.Who[0].Person : null;
        ShowsTypist = typist is not null;
        if (typist is null) return;
        TypistName = MessageText.SenderName(typist, Text);
        TypistNumber = ChatRowText.SideNumber(typist);
        TypistInitials = People.Core.Models.Chat.ExtractInitials(ChatRowText.PlainName(typist) ?? TypistName);
        TypistSeed = typist.Jid ?? typist.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (typist.Jid != _typistPhotoOf)
        {
            _typistPhotoOf = typist.Jid;
            TypistPicturePath = null;
            if (typist.Jid is { Length: > 0 } jid) ShowTypistPhotoAsync(jid);
        }
    }

    private async void ShowTypistPhotoAsync(string jid)
    {
        if (_avatars is null) return;
        var photo = await _avatars.PersonAsync(jid);
        if (jid == _typistPhotoOf) TypistPicturePath = photo?.Path;
    }
}
