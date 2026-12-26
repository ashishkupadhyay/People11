using CommunityToolkit.Mvvm.ComponentModel;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>The row's "typing…" (plan-09 D2, UX-CHAT-95), from <see cref="EngineTyping"/>.</summary>
public sealed partial class ChatItemViewModel
{
    private ChatTyping? _typing;

    /// <summary>Who types, as the row says it; empty when nobody does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTyping), nameof(ShowsLine))]
    public partial string TypingLine { get; private set; } = string.Empty;

    public bool IsTyping => TypingLine.Length > 0;

    /// <summary>The newest message's line, or the draft's: not while "typing…" stands in its place.</summary>
    public bool ShowsLine => !IsTyping;

    /// <summary>Who types in this chat now; null when nobody does.</summary>
    public void ShowTyping(ChatTyping? typing)
    {
        if (_typing == typing) return;
        _typing = typing;
        if (typing is null) TypingLine = string.Empty;
        Refresh(System.DateTimeOffset.Now);
    }
}
