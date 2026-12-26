using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>The header's "typing�" (plan-09 D2, UX-CHAT-95) and the user's presence in the open chat.</summary>
public sealed partial class EngineConversationViewModel
{
    private readonly EnginePresence? _presence;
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

    private void ShowTyping() =>
        TypingLine = ChatId != 0 && _typing?.In(ChatId) is { } typing ? EngineTyping.Line(typing, IsGroup, Text) : string.Empty;
}
