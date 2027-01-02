using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using People.Core.Engine;

namespace People.ViewModels.Engine;

/// <summary>The chats the forward picker lists, and which of them the user wrote to most lately (fix 5).</summary>
public sealed record ForwardTargets(IReadOnlyList<ChatItemViewModel> Chats, IReadOnlyList<long> Frequent);

/// <summary>
/// Forward in a message's menu (plan-09 D5c, UX-CHAT-42): the chats the dialog lists, recent first,
/// and the conversation bar's words once the forward is stored. Each chat gets a message of its own,
/// which shows Not sent there if it fails, as a typed one does. A grid's Forward takes its whole
/// album (fix 5, as the phone's): each photo and video goes to each chat, in the album's order.
/// A file whose upload is over a week old goes up again from this PC (<c>engine/forward.rs</c>); one
/// that isn't here then is downloaded first, the phone asked for it if need be (e4, d17 test).
/// </summary>
public sealed partial class EngineConversationViewModel
{
    /// <summary>The most chats the dialog reads: a page at a time, the chat list and then the archive.</summary>
    private const int MostTargets = 2_000;
    private const int TargetPage = 200;

    /// <summary>Forward shows for a message the phone forwards (<see cref="Forwarding.CanForward"/>); for a grid, when all of it can go.</summary>
    public bool CanForward(MessageItemViewModel item) => item.Members.All(member => !member.IsNotice && member.Row is { } row && Forwarding.CanForward(row));

    /// <summary>How many chats it may go to at once: one when any of it was forwarded many times.</summary>
    public static int MostChatsFor(MessageItemViewModel item) =>
        item.Members.Select(member => member.Row).OfType<MessageRow>().Select(Forwarding.MostChatsFor).DefaultIfEmpty(Forwarding.MostChats).Min();

    /// <summary>
    /// The chats the user can forward to, newest first: the chat list (pinned ones first, as there),
    /// then the archive; and "Frequently contacted" among them. Locked chats aren't listed, as their
    /// names stay hidden.
    /// </summary>
    public async Task<ForwardTargets> ForwardTargetsAsync()
    {
        var targets = new List<ChatItemViewModel>();
        IReadOnlyList<long> frequent = [];
        try
        {
            foreach (var folder in new[] { ChatFolder.Chats, ChatFolder.Archived })
            {
                ChatPlace? after = null;
                while (targets.Count < MostTargets)
                {
                    var page = await _engine.ReadChatsAsync(folder, after, TargetPage);
                    targets.AddRange(page.Chats.Where(Forwarding.IsTarget).Select(row => new ChatItemViewModel(row, _avatars)));
                    if (page.Chats.Count < TargetPage) break;
                    after = page.Chats[^1].Place;
                }
            }
            frequent = await _engine.FrequentChatsAsync();
        }
        catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
        {
            _logger?.LogWarning("The chats to forward to couldn't be read: {Error}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
        }
        return new ForwardTargets(targets, frequent);
    }

    /// <summary>Forwards <paramref name="item"/> (a grid: all of it) to <paramref name="chats"/>; the bar says where it went, or that it couldn't.</summary>
    public async Task ForwardAsync(MessageItemViewModel item, IReadOnlyList<ChatItemViewModel> chats)
    {
        if (!CanForward(item) || chats.Count == 0 || chats.Count > MostChatsFor(item)) return;
        var rows = item.Members.Select(member => member.Row).OfType<MessageRow>().ToList();
        var went = new HashSet<long>();
        var missed = 0;
        MessageRow? gone = null;
        var ids = chats.Select(chat => chat.Id).ToList();
        foreach (var row in rows)
        {
            try
            {
                if (await ForwardOneAsync(row, ids) is not { } sent)
                {
                    gone ??= row;
                    missed++;
                    continue;
                }
                var here = sent.Where(one => !one.Refused).Select(one => one.Chat).ToList();
                if (here.Count < sent.Count) _logger?.LogInformation("A forward was refused in {Count} of {Total} chats", sent.Count - here.Count, sent.Count);
                if (here.Count == 0) missed++;
                went.UnionWith(here);
            }
            catch (Exception ex) when (ex is EngineException or ObjectDisposedException)
            {
                _logger?.LogWarning("A forward wasn't stored: {Error}", (ex as EngineException)?.Error.ToString() ?? ex.GetType().Name);
                missed++;
                if (ex is ObjectDisposedException) break;
            }
        }
        if (went.Count == 0)
        {
            ChangeNoticed?.Invoke(this, new ChangeNotice(Text(gone is not null && rows.Count == 1 ? Forwarding.Gone(gone.Kind) : Forwarding.Failed), IsError: true));
            return;
        }
        if (missed > 0)
        {
            ChangeNoticed?.Invoke(this, new ChangeNotice(Text(Forwarding.SomeFailed), IsError: true));
            return;
        }
        var to = chats.Where(chat => went.Contains(chat.Id)).Select(chat => (chat.Id, chat.Title)).ToList();
        if (Forwarding.Notice(to, ChatId, Text) is { } words) ChangeNoticed?.Invoke(this, new ChangeNotice(words));
    }

    /// <summary>
    /// One forward. The core refuses a file it would have to upload again but doesn't have: it is
    /// downloaded (the phone asked to send it again when the server lost it) and forwarded once more.
    /// Null when that download failed: nothing went.
    /// </summary>
    private async Task<IReadOnlyList<ForwardedTo>?> ForwardOneAsync(MessageRow row, IReadOnlyList<long> chats)
    {
        try
        {
            return await _engine.ForwardAsync(row.Id, chats);
        }
        catch (EngineException ex) when (ex.Error == EngineError.CantForward && row.Media is { State: not MediaState.Here })
        {
        }
        try
        {
            await Media.DownloadAsync(row.Id);
        }
        catch (EngineException ex)
        {
            _logger?.LogInformation("A file to forward couldn't be downloaded first: {Error}", ex.Error);
            return null;
        }
        return await _engine.ForwardAsync(row.Id, chats);
    }
}
