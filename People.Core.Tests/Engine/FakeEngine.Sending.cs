using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>The fake core's sending (plan D1), as <c>sends.rs</c> does it: stored at once, pending. Made-up data.</summary>
internal sealed partial class FakeEngine
{
    private readonly Dictionary<long, string> _drafts = [];
    private long _nextSent = 9_000_000;

    /// <summary>The texts sent, in order: chat and text.</summary>
    public List<(long Chat, string Text)> Sent { get; } = [];

    /// <summary>Try again (true) or Delete (false) on messages that weren't sent.</summary>
    public List<(long Message, bool Again)> Unsent { get; } = [];

    /// <summary>What each sent text answered, in the order of <see cref="Sent"/>: 0 nothing (D2).</summary>
    public List<long> SentQuoted { get; } = [];

    /// <summary>Drafts saved, in order: chat, text, the message the reply bar answers and whether the user left the chat (D2).</summary>
    public List<(long Chat, string Text, long Quoted, bool Leaving)> DraftsSaved { get; } = [];

    /// <summary>The next send fails with this.</summary>
    public EngineError? FailNextSend { get; set; }

    /// <summary>The time the fake stores a sent message at.</summary>
    public long SendTsMs { get; set; } = 1_800_000_000_000;

    public void SetDraft(long chat, string text)
    {
        lock (_chats) _drafts[chat] = text;
    }

    public string? DraftOf(long chat)
    {
        lock (_chats) return _drafts.GetValueOrDefault(chat);
    }

    /// <summary>While set, a send waits for it, as the core's store write takes its time.</summary>
    public TaskCompletionSource? HoldSends { get; set; }

    public async Task<long> SendTextAsync(long chat, string text, long quoted = 0, CancellationToken ct = default)
    {
        if (HoldSends is { } hold) await hold.Task;
        return Send(chat, text, quoted);
    }

    private long Send(long chat, string text, long quoted)
    {
        if (FailNextSend is { } error)
        {
            FailNextSend = null;
            throw new EngineException(error, "send");
        }
        long id;
        lock (_chats)
        {
            id = ++_nextSent;
            Sent.Add((chat, text));
            SentQuoted.Add(quoted);
            _drafts.Remove(chat);
        }
        var row = Msg(id, SendTsMs, sender: 0, text: text) with { Ack = MessageAck.Pending, TsSource = TimeSource.ThisPc };
        PutMessages(chat, tell: true, row);
        return id;
    }

    public Task<bool> UnsentAsync(long message, bool again, CancellationToken ct = default)
    {
        Unsent.Add((message, again));
        return Task.FromResult(true);
    }

    public Task SaveDraftAsync(long chat, string text, long quoted = 0, bool leaving = false, CancellationToken ct = default)
    {
        lock (_chats)
        {
            DraftsSaved.Add((chat, text, quoted, leaving));
            if (string.IsNullOrWhiteSpace(text) && quoted == 0) _drafts.Remove(chat);
            else _drafts[chat] = text;
        }
        return Task.CompletedTask;
    }
}
