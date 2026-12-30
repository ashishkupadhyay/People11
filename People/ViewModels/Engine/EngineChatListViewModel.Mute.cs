using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using People.Core.Engine;
using People.Helpers;

namespace People.ViewModels.Engine;

/// <summary>How long a mute from the chat row's menu lasts (UX-CHAT-41): the phone's three.</summary>
public enum MuteLength
{
    EightHours,
    OneWeek,
    Always,
}

/// <summary>
/// The chat list's bar after a change to a chat (UX-CTRL-08): "Chat muted for 8 hours" with Undo, which
/// puts back <see cref="UndoUntilMs"/> exactly, or what couldn't be done (<see cref="IsError"/>).
/// </summary>
public sealed record ChatListNotice(string Text, long Chat, long? UndoUntilMs = null, bool IsError = false)
{
    public bool CanUndo => UndoUntilMs is not null;
}

/// <summary>
/// Mute and unmute from the chat row's menu (plan-09 E1, UX-CHAT-41): applied at once, here and on the
/// phone when connected; the bar says so with Undo, which restores the exact earlier end; a change the
/// core gave up on is back as it was, and the bar says "Couldn't mute this chat." (REL-SEND-05).
/// </summary>
public sealed partial class EngineChatListViewModel
{
    private const long HourMs = 3_600_000;

    /// <summary>A notice for the chat list's bar. Only the chat list listens.</summary>
    public event EventHandler<ChatListNotice>? NoticeShown;

    /// <summary>Mute has a menu item: chats of two and groups, as on the phone.</summary>
    public static bool CanMute(ChatItemViewModel chat) => chat.Row.Kind is ChatKind.Person or ChatKind.Group;

    public Task MuteAsync(ChatItemViewModel chat, MuteLength length)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var until = length switch
        {
            MuteLength.EightHours => now + 8 * HourMs,
            MuteLength.OneWeek => now + 7 * 24 * HourMs,
            _ => ChatRow.MutedAlways,
        };
        return SetMuteAsync(chat, until, MutedNotice(chat.IsGroup, length));
    }

    public Task UnmuteAsync(ChatItemViewModel chat) => SetMuteAsync(chat, 0, Text(chat.IsGroup ? "EngineGroupUnmuted" : "EngineChatUnmuted"));

    /// <summary>The bar's Undo: the end the chat had before, to the millisecond; no notice of its own.</summary>
    public async Task UndoMuteAsync(ChatListNotice notice)
    {
        if (notice.UndoUntilMs is not { } earlier) return;
        if (!await Mute(notice.Chat, earlier)) ShowRefused(notice.Chat, earlier == 0 ? ChangeKind.Unmute : ChangeKind.Mute);
    }

    private async Task SetMuteAsync(ChatItemViewModel chat, long until, string words)
    {
        var earlier = chat.Row.MutedUntilMs;
        if (await Mute(chat.Id, until)) NoticeShown?.Invoke(this, new ChatListNotice(words, chat.Id, earlier));
        else ShowRefused(chat.Id, until == 0 ? ChangeKind.Unmute : ChangeKind.Mute);
    }

    /// <summary>Stored by the core; false when it wasn't, which the bar says.</summary>
    private async Task<bool> Mute(long chat, long until)
    {
        try
        {
            if (await _engine.MuteAsync(chat, until)) return true;
            _logger?.LogInformation("A mute wasn't taken: the chat is gone");
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            _logger?.LogWarning("A mute wasn't stored: {Error}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
        }
        return false;
    }

    /// <summary>The core's thread: a change to a chat was given up, and the chat shows as it was.</summary>
    private void OnChatChangeRefused(object? sender, IReadOnlyList<ChangeRefusal> refused) => _dispatcher.Enqueue(() =>
    {
        if (refused.LastOrDefault(change => change.IsChatChange) is { } shown) ShowRefused(shown.Chat, shown.Kind);
    });

    private void ShowRefused(long chat, ChangeKind kind) =>
        NoticeShown?.Invoke(this, new ChatListNotice(Text(kind == ChangeKind.Unmute ? "EngineRefusedUnmute" : "EngineRefusedMute"), chat, IsError: true));

    private static string MutedNotice(bool group, MuteLength length) => Text((group, length) switch
    {
        (false, MuteLength.EightHours) => "EngineChatMuted8Hours",
        (false, MuteLength.OneWeek) => "EngineChatMutedWeek",
        (false, _) => "EngineChatMutedAlways",
        (true, MuteLength.EightHours) => "EngineGroupMuted8Hours",
        (true, MuteLength.OneWeek) => "EngineGroupMutedWeek",
        (true, _) => "EngineGroupMutedAlways",
    });

    private static string Text(string key) => AppStrings.Get(key);
}
