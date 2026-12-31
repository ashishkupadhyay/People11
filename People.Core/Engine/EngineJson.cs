using System.Text.Json;
using System.Text.Json.Serialization;

namespace People.Core.Engine;

/// <summary>
/// Reads what the new core sends (<c>engine/ffi/rows.rs</c>): the answers to its queries and its
/// events. Everything from the bridge is checked (SEC-FFI-02): malformed JSON gives
/// <see cref="EngineException"/> with <see cref="EngineError.InvalidResponse"/>, never a half row.
/// Decoded off the UI thread by the callers (ARCH-THREAD-01).
/// </summary>
public static partial class EngineJson
{
    public static ChatPage ReadPage(string json) => Read(json, EngineJsonContext.Default.ChatPage);

    public static ChatChanges ReadChanges(string json) => Read(json, EngineJsonContext.Default.ChatChanges);

    public static UnreadCounts ReadUnread(string json) => Read(json, EngineJsonContext.Default.UnreadCounts);

    /// <summary>Counts below 0 are read as 0: the bridge is checked as everything else (SEC-FFI-02).</summary>
    public static StillSending ReadSending(string json)
    {
        var read = Read(json, EngineJsonContext.Default.StillSending);
        return new StillSending(Math.Max(0, read.Messages), Math.Max(0, read.Changes), Math.Max(0, read.Preparing));
    }

    /// <summary>A chat as it opens; <see langword="null"/> when there is no such chat (an empty answer).</summary>
    public static ChatOpening? ReadOpening(string json) =>
        json.Length == 0 ? null : Read(json, EngineJsonContext.Default.ChatOpening);

    /// <summary>
    /// A made-up chat with one message of every part, read once in the background after the chat list
    /// shows: the first read of messages in a run cost 100 to 190 ms of compiling (C2 test: the first
    /// chat opened after a start took up to 235 ms, against 100 ms; a fresh test process takes as long).
    /// </summary>
    private const string WarmUpSample = """
        {"rev":1,"read":{"tsMs":1,"id":1},"unread":0,"movedTo":null,"more":false,
         "members":[{"id":1,"jid":"1@s.whatsapp.net","name":"A","saved":true,"firstName":"A"}],
         "messages":[{"id":1,"waId":"W","tsMs":1,"tsSource":0,"kind":7,"text":"t","caption":null,
          "details":{"type":"add","values":["1@s.whatsapp.net"]},"named":[null],"forwarded":0,"ack":2,"sendError":null,
          "editedTsMs":0,"expiresMs":0,"revoked":false,"starred":false,"hasThumbnail":false,
          "sender":{"id":1,"jid":null,"name":null,"saved":false,"firstName":null},
          "quote":{"waId":"V","kind":1,"preview":"p","sender":{"id":1,"jid":null,"name":null,"saved":false,"firstName":null}},
          "media":{"state":0,"hd":false,"mime":"audio/ogg","fileName":null,"size":1,"width":null,"height":null,"durationMs":1,"waveform":"AQ==","localPath":null},"preview":{"state":0,"width":1,"height":1,"localPath":null},
          "reactions":[{"emoji":"x","tsMs":1,"sender":{"id":1,"jid":null,"name":null,"saved":false,"firstName":null}}]}]}
        """;

    /// <summary>Reads <see cref="WarmUpSample"/>; true when every part of its message was read. Off the UI thread.</summary>
    public static bool WarmUp() =>
        ReadOpening(WarmUpSample) is { Messages: [{ Quote: not null, Media: not null, Reactions.Count: 1 }] };

    public static MessagePage ReadMessagePage(string json) => Read(json, EngineJsonContext.Default.MessagePage);

    public static MessageChanges ReadMessageChanges(string json) => Read(json, EngineJsonContext.Default.MessageChanges);

    public static byte[]? ReadThumbnail(string json) => Read(json, EngineJsonContext.Default.ThumbnailAnswer).Data;

    public static bool ReadMarked(string json) => Read(json, EngineJsonContext.Default.MarkedAnswer).Marked;

    /// <summary>Whether a change to a message was made (D2b): false, it can't be.</summary>
    public static bool ReadDone(string json) => Read(json, EngineJsonContext.Default.DoneAnswer).Done;

    /// <summary>How an edit went (D2b): done, or why not.</summary>
    public static EditResult ReadEdited(string json) => Read(json, EngineJsonContext.Default.DoneAnswer) switch
    {
        { Done: true } => EditResult.Done,
        { Why: "tooLate" } => EditResult.TooLate,
        { Why: "badText" } => EditResult.BadText,
        _ => EditResult.NotEditable,
    };

    /// <summary>The ID of the message just stored for sending (D1): positive.</summary>
    /// <summary>Where a forward went (D5c), in the order asked: a chat refused has no message.</summary>
    public static IReadOnlyList<ForwardedTo> ReadForwarded(string json)
    {
        var sent = Read(json, EngineJsonContext.Default.ForwardAnswer).Sent ?? throw new EngineException(EngineError.InvalidResponse, "forward");
        return sent.Select(one => one switch
        {
            { Chat: > 0, Id: > 0, Refused: null } => new ForwardedTo(one.Chat, one.Id.Value, Refused: false),
            { Chat: > 0, Id: null, Refused: "no_chat" or "cant_write" } => new ForwardedTo(one.Chat, 0, Refused: true),
            _ => throw new EngineException(EngineError.InvalidResponse, "forward"),
        }).ToList();
    }

    /// <summary>Whether someone is in a group now (D6).</summary>
    /// <summary>The forward picker's "Frequently contacted" (fix 5): chat IDs, most first.</summary>
    public static IReadOnlyList<long> ReadFrequent(string json) =>
        Read(json, EngineJsonContext.Default.FrequentAnswer).Chats is { } chats && chats.All(chat => chat > 0)
            ? chats
            : throw new EngineException(EngineError.InvalidResponse, "frequent");

    public static bool ReadMember(string json) => Read(json, EngineJsonContext.Default.MemberAnswer).Member;

    /// <summary>What WhatsApp answered to "Add to group" (D6).</summary>
    public static MemberAdded ReadAdded(string json) => GroupAdding.Parse(Read(json, EngineJsonContext.Default.AddedAnswer).Added);

    public static OlderAnswer ReadOlder(string json) => Read(json, EngineJsonContext.Default.OlderJson) is var answer
        ? new OlderAnswer(OlderMessages.Parse(answer.Older), answer.Added)
        : throw new EngineException(EngineError.InvalidResponse, "older");

    public static long ReadSent(string json) =>
        Read(json, EngineJsonContext.Default.SentAnswer).Id is > 0 and var id ? id : throw new EngineException(EngineError.InvalidResponse, "sent");

    /// <summary>A sent link's words for the core (D2): its picture goes beside, as bytes.</summary>
    public static string WriteSentLink(SentLink link) =>
        JsonSerializer.Serialize(link.Picture is null
            ? new SentLinkWords(link.Link, link.Title, link.Description)
            : new SentLinkWords(link.Link, link.Title, link.Description, link.PictureWidth, link.PictureHeight), EngineJsonContext.Default.SentLinkWords);

    /// <summary>A message's info (D3); null for one that isn't the user's or isn't here.</summary>
    public static MessageInfo? ReadMessageInfo(string json) =>
        json.Trim() == "null" ? null : Read(json, EngineJsonContext.Default.MessageInfo) is { People: not null } info
            && info.People.All(got => got?.Person is not null)
            ? info
            : throw new EngineException(EngineError.InvalidResponse, "message info");

    /// <summary>A chat's downloaded files (Free up space, UX-CHAT-52).</summary>
    public static ChatMedia ReadChatMedia(string json) => Read(json, EngineJsonContext.Default.ChatMedia);

    /// <summary>A profile photo's full path, or null when there is none to show (C3b).</summary>
    public static string? ReadPicture(string json) => PicturePath(Read(json, EngineJsonContext.Default.PictureAnswer).Path, "picture");

    private static string? PicturePath(string? path, string what) => path switch
    {
        null => null,
        { Length: > 0 } when System.IO.Path.IsPathFullyQualified(path) => path,
        _ => throw new EngineException(EngineError.InvalidResponse, what),
    };

    /// <summary>A person's photo (C3c): as <see cref="ReadPicture"/>, with their chat, a positive ID or null.</summary>
    public static PersonPhoto ReadPersonPhoto(string json)
    {
        var answer = Read(json, EngineJsonContext.Default.PersonPhotoAnswer);
        if (answer.Chat is <= 0) throw new EngineException(EngineError.InvalidResponse, "person photo");
        return new PersonPhoto(PicturePath(answer.Path, "person photo"), answer.Chat);
    }

    /// <summary>A downloaded file's full path.</summary>
    public static string ReadDownloaded(string json) =>
        Read(json, EngineJsonContext.Default.DownloadAnswer).Path is { Length: > 0 } path && System.IO.Path.IsPathFullyQualified(path)
            ? path
            : throw new EngineException(EngineError.InvalidResponse, "download");

    /// <summary>
    /// The new core's events in one batch of the bridge's event stream. The batch can hold the old
    /// core's events too; they are skipped. A malformed event is skipped, not the batch.
    /// </summary>
    public static IReadOnlyList<EngineEvent> ReadEvents(ReadOnlySpan<byte> batch)
    {
        var events = new List<EngineEvent>();
        using var document = Parse(batch);
        if (document?.RootElement.ValueKind != JsonValueKind.Array) return events;

        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || !element.TryGetProperty("type", out var type)
                || type.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            switch (type.GetString())
            {
                case "engineRev" when element.TryGetProperty("rev", out var rev) && rev.TryGetInt64(out var value):
                    events.Add(new EngineEvent.Revision(value));
                    break;
                case "engineStatus" when ReadStatus(element) is { } status:
                    events.Add(new EngineEvent.StatusChanged(status));
                    break;
                case "engineTyping" when ReadTyping(element) is { } typing:
                    events.Add(new EngineEvent.Typing(typing));
                    break;
                case "engineRefused" when ReadRefused(element) is { Count: > 0 } refused:
                    events.Add(new EngineEvent.Refused(refused));
                    break;
                case "engineIncoming" when ReadIncoming(element) is { Count: > 0 } incoming:
                    events.Add(new EngineEvent.Incoming(incoming));
                    break;
                // The old core's event, which the new one sends too, with the store's ID as text.
                case "downloadProgress" when ReadProgress(element) is { } progress:
                    events.Add(new EngineEvent.Download(progress));
                    break;
                // The same for uploads (D4b): a message's copies come as one, under its ID; an ID that
                // isn't a number (the old core's) is skipped.
                case "uploadProgress" when ReadUpload(element) is { } upload:
                    events.Add(new EngineEvent.Upload(upload));
                    break;
            }
        }

        return events;
    }

    private static JsonDocument? Parse(ReadOnlySpan<byte> batch)
    {
        try
        {
            var reader = new Utf8JsonReader(batch);
            return JsonDocument.ParseValue(ref reader);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static EngineStatus? ReadStatus(JsonElement element)
    {
        EnginePhase? phase = Text(element, "phase") switch
        {
            "connecting" => EnginePhase.Connecting,
            "linking" => EnginePhase.Linking,
            "connected" => EnginePhase.Connected,
            "ended" => EnginePhase.Ended,
            _ => null,
        };
        if (phase is null) return null;

        var end = Text(element, "end") switch
        {
            null => EngineEnd.None,
            "notLinked" => EngineEnd.NotLinked,
            "loggedOut" => EngineEnd.LoggedOut,
            "replaced" => EngineEnd.Replaced,
            "banned" => EngineEnd.Banned,
            "outdated" => EngineEnd.Outdated,
            _ => EngineEnd.Refused,
        };
        var code = Text(element, "code");
        if (phase == EnginePhase.Linking && string.IsNullOrEmpty(code)) return null;

        return new EngineStatus(
            phase.Value,
            Number(element, "catchingUp"),
            code,
            Number(element, "validMs"),
            phase == EnginePhase.Ended ? end : EngineEnd.None,
            Number(element, "bannedForMs"),
            phase == EnginePhase.Ended && end == EngineEnd.LoggedOut && element.TryGetProperty("logoutCode", out _)
                ? new EngineLogout(Number(element, "logoutCode"), Flag(element, "onConnect"), Flag(element, "deviceRemoved"))
                : null);
    }

    /// <summary>Who types where (D2): every chat a positive ID, everyone a person; else the event is skipped.</summary>
    private static IReadOnlyList<ChatTyping>? ReadTyping(JsonElement element)
    {
        if (!element.TryGetProperty("chats", out var chats) || chats.ValueKind != JsonValueKind.Array) return null;
        var typing = new List<ChatTyping>(chats.GetArrayLength());
        try
        {
            foreach (var chat in chats.EnumerateArray())
            {
                var id = Number(chat, "id");
                if (id <= 0 || !chat.TryGetProperty("who", out var who) || who.ValueKind != JsonValueKind.Array) return null;
                var typists = new List<Typist>(who.GetArrayLength());
                foreach (var one in who.EnumerateArray())
                {
                    if (!one.TryGetProperty("person", out var person) || person.Deserialize(EngineJsonContext.Default.PersonRow) is not { } row) return null;
                    typists.Add(new Typist(row, Flag(one, "audio")));
                }
                typing.Add(new ChatTyping(id, typists));
            }
        }
        catch (JsonException)
        {
            return null;
        }
        return typing;
    }

    /// <summary>Changes WhatsApp refused (D2b); one with an unknown kind or without its IDs is left out.</summary>
    private static List<ChangeRefusal>? ReadRefused(JsonElement element)
    {
        if (!element.TryGetProperty("refused", out var refused) || refused.ValueKind != JsonValueKind.Array) return null;
        var list = new List<ChangeRefusal>(refused.GetArrayLength());
        foreach (var one in refused.EnumerateArray())
        {
            if (one.ValueKind != JsonValueKind.Object) continue;
            ChangeKind? kind = Text(one, "kind") switch
            {
                "react" => ChangeKind.React,
                "edit" => ChangeKind.Edit,
                "deleteForEveryone" => ChangeKind.DeleteForEveryone,
                "deleteForMe" => ChangeKind.DeleteForMe,
                "star" => ChangeKind.Star,
                "pin" => ChangeKind.Pin,
                "unpin" => ChangeKind.Unpin,
                "keep" => ChangeKind.Keep,
                "unkeep" => ChangeKind.Unkeep,
                "mute" => ChangeKind.Mute,
                "unmute" => ChangeKind.Unmute,
                _ => null,
            };
            var (chat, id) = (Number(one, "chat"), Number(one, "id"));
            // A change to a chat (E1) names no message; one to a message always does.
            if (kind is { } known && chat > 0 && (known is ChangeKind.Mute or ChangeKind.Unmute ? id == 0 : id > 0))
                list.Add(new ChangeRefusal(chat, id, known));
        }
        return list;
    }

    /// <summary>The messages a notification is for (D5a): every chat and message a positive ID; others are skipped.</summary>
    private static List<IncomingMessage>? ReadIncoming(JsonElement element)
    {
        if (!element.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array) return null;
        var list = new List<IncomingMessage>(Math.Min(messages.GetArrayLength(), 256));
        foreach (var one in messages.EnumerateArray())
        {
            if (one.ValueKind != JsonValueKind.Object) continue;
            var (chat, id) = (Number(one, "chat"), Number(one, "id"));
            var locked = one.TryGetProperty("locked", out var value) && value.ValueKind == JsonValueKind.True;
            if (chat <= 0 || id <= 0) continue;
            var message = new IncomingMessage(chat, id, Math.Max(0, Number(one, "tsMs")), locked);
            if (one.TryGetProperty("reactor", out _))
            {
                // A reaction to the user's message: a person and one emoji, else it isn't one (SEC-FFI-02).
                var (reactor, emoji) = (Number(one, "reactor"), Text(one, "emoji"));
                if (reactor <= 0 || string.IsNullOrEmpty(emoji) || emoji.Length > 32) continue;
                message = message with { Reactor = reactor, Emoji = emoji, AtMs = Math.Max(0, Number(one, "atMs")) };
            }
            list.Add(message);
        }
        return list;
    }

    private static DownloadProgress? ReadProgress(JsonElement element)
    {
        if (!long.TryParse(Text(element, "messageId"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) || id <= 0) return null;
        var written = Number(element, "written");
        var total = Number(element, "total");
        return written < 0 || total < 0 ? null : new DownloadProgress(id, written, total);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static long Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : 0;

    private static T Read<T>(string json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(json, type) ?? throw new EngineException(EngineError.InvalidResponse);
        }
        catch (JsonException)
        {
            // The text can hold names and messages: only the kind of the failure is kept (SEC-LOG-01).
            throw new EngineException(EngineError.InvalidResponse);
        }
    }
}

/// <summary>One event of the new core.</summary>
public abstract record EngineEvent
{
    /// <summary>The store has something newer than <paramref name="Rev"/>; only the newest one matters.</summary>
    public sealed record Revision(long Rev) : EngineEvent;

    public sealed record StatusChanged(EngineStatus Status) : EngineEvent;

    public sealed record Download(DownloadProgress Progress) : EngineEvent;

    /// <summary>How far one of the user's files got (D4b).</summary>
    public sealed record Upload(UploadProgress Progress) : EngineEvent;

    /// <summary>Who types where now (D2): the whole list.</summary>
    public sealed record Typing(IReadOnlyList<ChatTyping> Chats) : EngineEvent;

    /// <summary>Changes of the user's that WhatsApp refused, or that the core gave up on (D2b).</summary>
    public sealed record Refused(IReadOnlyList<ChangeRefusal> Changes) : EngineEvent;
    public sealed record Incoming(IReadOnlyList<IncomingMessage> Messages) : EngineEvent;
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(ChatPage))]
[JsonSerializable(typeof(ChatChanges))]
[JsonSerializable(typeof(UnreadCounts))]
[JsonSerializable(typeof(StillSending))]
[JsonSerializable(typeof(ChatOpening))]
[JsonSerializable(typeof(MessagePage))]
[JsonSerializable(typeof(MessageChanges))]
[JsonSerializable(typeof(ThumbnailAnswer))]
[JsonSerializable(typeof(MarkedAnswer))]
[JsonSerializable(typeof(SentAnswer))]
[JsonSerializable(typeof(DoneAnswer))]
[JsonSerializable(typeof(DownloadAnswer))]
[JsonSerializable(typeof(ChatMedia))]
[JsonSerializable(typeof(MessageInfo))]
[JsonSerializable(typeof(PictureAnswer))]
[JsonSerializable(typeof(PersonPhotoAnswer))]
[JsonSerializable(typeof(PersonRow))]
[JsonSerializable(typeof(SentLinkWords))]
[JsonSerializable(typeof(SendOptions))]
[JsonSerializable(typeof(AlbumAnswer))]
[JsonSerializable(typeof(StoppedAnswer))]
[JsonSerializable(typeof(StoredAnswer))]
[JsonSerializable(typeof(MediaLimits))]
[JsonSerializable(typeof(ForwardAnswer))]
[JsonSerializable(typeof(MemberAnswer))]
[JsonSerializable(typeof(AddedAnswer))]
[JsonSerializable(typeof(OlderJson))]
[JsonSerializable(typeof(FrequentAnswer))]
internal sealed partial class EngineJsonContext : JsonSerializerContext;

/// <param name="Width">The larger picture's sides (D2 test), left out without one.</param>
internal sealed record SentLinkWords(string Link, string? Title, string? Description,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Width = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Height = null);

internal sealed record ForwardAnswer(IReadOnlyList<ForwardOne>? Sent);

internal sealed record ForwardOne(long Chat, long? Id = null, string? Refused = null);

internal sealed record MemberAnswer(bool Member);

internal sealed record AddedAnswer(string Added);

internal sealed record OlderJson(string Older, long Added);

internal sealed record FrequentAnswer(IReadOnlyList<long>? Chats);
