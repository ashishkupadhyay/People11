using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>The fake core's forwarding (plan-09 D5c), as <c>forward.rs</c> does it. Made-up data.</summary>
internal sealed partial class FakeEngine
{
    /// <summary>Each forward asked for: the message and its chats.</summary>
    public List<(long Message, long[] Chats)> Forwards { get; } = [];

    /// <summary>Chats the fake refuses, as ones the user can't write in.</summary>
    public HashSet<long> RefuseForwardTo { get; } = [];

    /// <summary>The next forward fails with this.</summary>
    public EngineError? FailNextForward { get; set; }

    /// <summary>People in each group, as the fake knows them (D6).</summary>
    public HashSet<(long Chat, string Jid)> Members { get; } = [];

    /// <summary>What the next adds answer.</summary>
    public MemberAdded AddAnswer { get; set; } = MemberAdded.Done;

    public List<(long Chat, string Jid)> Adds { get; } = [];

    /// <summary>What "Frequently contacted" answers (fix 5).</summary>
    public List<long> Frequent { get; } = [];

    public Task<IReadOnlyList<long>> FrequentChatsAsync(CancellationToken ct = default)
    {
        lock (_chats) return Task.FromResult<IReadOnlyList<long>>(Frequent.ToList());
    }

    public Task<bool> IsMemberAsync(long chat, string jid, CancellationToken ct = default)
    {
        lock (_chats) return Task.FromResult(Members.Contains((chat, jid)));
    }

    public Task<MemberAdded> AddMemberAsync(long chat, string jid, CancellationToken ct = default)
    {
        lock (_chats)
        {
            Adds.Add((chat, jid));
            if (AddAnswer == MemberAdded.Done) Members.Add((chat, jid));
        }
        return Task.FromResult(AddAnswer);
    }

    /// <summary>What the phone answers to requests for older messages (E3), in order; the rows of a Got come into the chat first.</summary>
    public Queue<(OlderAnswer Answer, MessageRow[] Rows)> OlderAnswers { get; } = [];

    /// <summary>The chats older messages were asked for, in order.</summary>
    public List<long> OlderRequests { get; } = [];

    public Task<OlderAnswer> RequestOlderAsync(long chat, CancellationToken ct = default)
    {
        (OlderAnswer Answer, MessageRow[] Rows) next;
        lock (_chats)
        {
            OlderRequests.Add(chat);
            next = OlderAnswers.Count > 0 ? OlderAnswers.Dequeue() : (new OlderAnswer(OlderFromPhone.NoAnswer), []);
        }
        if (next.Rows.Length > 0) PutMessages(chat, true, next.Rows);
        return Task.FromResult(next.Answer);
    }

    public Task<IReadOnlyList<ForwardedTo>> ForwardAsync(long message, IReadOnlyList<long> chats, CancellationToken ct = default)
    {
        if (FailNextForward is { } error)
        {
            FailNextForward = null;
            throw new EngineException(error, "forward");
        }
        var sent = new List<ForwardedTo>(chats.Count);
        lock (_chats)
        {
            Forwards.Add((message, chats.ToArray()));
            foreach (var chat in chats) sent.Add(RefuseForwardTo.Contains(chat) ? new ForwardedTo(chat, 0, true) : new ForwardedTo(chat, ++_nextSent, false));
        }
        return Task.FromResult<IReadOnlyList<ForwardedTo>>(sent);
    }
}
