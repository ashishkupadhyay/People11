using People.Core.Engine;

namespace People.Interop.Engine;

/// <summary>Forwarding (plan-09 D5c, <c>engine/ffi/forwarding.rs</c>), Add to group (D6) and older messages from the phone (E3, <c>engine/ffi/members.rs</c>).</summary>
public sealed partial class EngineClient
{
    public async Task<IReadOnlyList<ForwardedTo>> ForwardAsync(long message, IReadOnlyList<long> chats, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(message);
        ArgumentNullException.ThrowIfNull(chats);
        if (chats.Count is 0 or > Forwarding.MostChats || chats.Any(chat => chat <= 0) || chats.Distinct().Count() != chats.Count)
        {
            throw new ArgumentException("One to five different chats.", nameof(chats));
        }
        var handle = Handle();
        var targets = chats.ToArray();
        var result = await BridgeRequests.StartAsync(id => Forward(handle, message, targets, id), ct).ConfigureAwait(false);
        return result.Status switch
        {
            BridgeStatus.Remote or BridgeStatus.NotFound or BridgeStatus.InvalidArgument => throw new EngineException(EngineError.CantForward, "forward"),
            _ => EngineJson.ReadForwarded(Payload(result, "forward")),
        };
    }

    public async Task<IReadOnlyList<long>> FrequentChatsAsync(CancellationToken ct = default)
    {
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_frequent_chats(handle, id), ct).ConfigureAwait(false);
        return EngineJson.ReadFrequent(Payload(result, "frequent chats"));
    }

    public async Task<bool> IsMemberAsync(long chat, string jid, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chat);
        ArgumentException.ThrowIfNullOrEmpty(jid);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_is_member(handle, chat, jid, id), ct).ConfigureAwait(false);
        return EngineJson.ReadMember(Payload(result, "is member"));
    }

    public async Task<MemberAdded> AddMemberAsync(long chat, string jid, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chat);
        ArgumentException.ThrowIfNullOrEmpty(jid);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_add_member(handle, chat, jid, id), ct).ConfigureAwait(false);
        return EngineJson.ReadAdded(Payload(result, "add member"));
    }

    public async Task<OlderAnswer> RequestOlderAsync(long chat, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chat);
        var handle = Handle();
        var result = await BridgeRequests.StartAsync(id => EngineNative.pe_request_older(handle, chat, id), ct).ConfigureAwait(false);
        return EngineJson.ReadOlder(Payload(result, "older"));
    }

    /// <summary>The bridge copies the chats before it returns, so they are pinned only for the call.</summary>
    private static unsafe int Forward(EngineHandle handle, long message, long[] chats, ulong id)
    {
        fixed (long* targets = chats)
        {
            return EngineNative.pe_forward(handle, message, targets, (nuint)chats.Length, id);
        }
    }
}
