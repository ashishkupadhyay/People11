using System.Text;
using People.Core.Engine;
using People.Core.Interfaces;

namespace People.Core.Tests.Engine;

/// <summary>Settings in memory, for the tests.</summary>
internal sealed class FakeSettings : ISettingsService
{
    private readonly Dictionary<string, object?> _values = [];

    public event EventHandler<string>? SettingChanged { add { } remove { } }

    public T? GetValue<T>(string key, T? defaultValue = default) => _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;

    public void SetValue<T>(string key, T value) => _values[key] = value;

    public bool ContainsKey(string key) => _values.ContainsKey(key);

    public void Remove(string key) => _values.Remove(key);
}

/// <summary>Others' "typing…" and the user's "online" (plan-09 D2), with made-up people.</summary>
[TestClass]
public sealed class EngineTypingTests
{
    private static readonly PersonRow Ana = new(11, "491111@s.whatsapp.net", "Ana Made Up", Saved: true, FirstName: "Ana");
    private static readonly PersonRow Ben = new(12, "492222@s.whatsapp.net", "Ben", Saved: false);
    private static readonly PersonRow Cy = new(13, "493333@s.whatsapp.net", "Cy", Saved: true);

    private static string Text(string key) => key switch
    {
        "EngineTyping" => "typing…",
        "EngineRecording" => "recording audio…",
        "EngineTypingOne" => "{0} is typing…",
        "EngineRecordingOne" => "{0} is recording audio…",
        "EngineTypingTwo" => "{0} and {1} are typing…",
        "EngineTypingMany" => "{0} people are typing…",
        _ => key,
    };

    [TestMethod]
    public void Line_SaysWhoAsThePhoneDoes()
    {
        Assert.AreEqual("typing…", EngineTyping.Line(new ChatTyping(1, [new Typist(Ben, false)]), group: false, Text));
        Assert.AreEqual("recording audio…", EngineTyping.Line(new ChatTyping(1, [new Typist(Ben, true)]), group: false, Text));
        Assert.AreEqual("Ana is typing…", EngineTyping.Line(new ChatTyping(2, [new Typist(Ana, false)]), group: true, Text), "a saved contact by first name");
        Assert.AreEqual("~Ben is recording audio…", EngineTyping.Line(new ChatTyping(2, [new Typist(Ben, true)]), group: true, Text), "a name they chose, with ~");
        Assert.AreEqual("Ana and ~Ben are typing…", EngineTyping.Line(new ChatTyping(2, [new Typist(Ana, false), new Typist(Ben, false)]), group: true, Text));
        Assert.AreEqual("3 people are typing…", EngineTyping.Line(new ChatTyping(2, [new Typist(Ana, false), new Typist(Ben, false), new Typist(Cy, false)]), group: true, Text));
    }

    [TestMethod]
    public void Heard_TellsOnlyTheChatsThatChanged()
    {
        var engine = new FakeEngine();
        var typing = new EngineTyping(engine);
        var told = new List<long[]>();
        typing.Changed += (_, chats) => told.Add([.. chats.Order()]);

        engine.Typists(new ChatTyping(1, [new Typist(Ben, false)]), new ChatTyping(2, [new Typist(Ana, false)]));
        engine.Typists(new ChatTyping(1, [new Typist(Ben, false)]), new ChatTyping(2, [new Typist(Ana, true)]));
        engine.Typists(new ChatTyping(2, [new Typist(Ana, true)]));
        engine.Typists(new ChatTyping(2, [new Typist(Ana, true)]));

        Assert.HasCount(3, told, "the same list again is no change");
        CollectionAssert.AreEqual(new long[] { 1, 2 }, told[0]);
        CollectionAssert.AreEqual(new long[] { 2 }, told[1], "Ana records now");
        CollectionAssert.AreEqual(new long[] { 1 }, told[2], "Ben stopped");
        Assert.IsNull(typing.In(1));
        Assert.IsTrue(typing.In(2)!.Who[0].Audio);
    }

    [TestMethod]
    public async Task Presence_OnlineWhileActive_AwayAfterAMoment()
    {
        EnginePresence.AwayAfter = TimeSpan.FromMilliseconds(60);
        var engine = new FakeEngine();
        var presence = new EnginePresence(engine);
        presence.WindowActive(true);
        presence.ChatOpen(7);
        presence.WindowActive(false);
        presence.WindowActive(true);
        await Task.Delay(150);
        CollectionAssert.AreEqual(new[] { (true, 0L), (true, 7L), (true, 7L) }, engine.Presence, "a quick look away isn't away");

        presence.WindowActive(false);
        for (var tries = 0; tries < 50 && engine.Presence.Count < 4; tries++) await Task.Delay(20);
        Assert.AreEqual((false, 7L), engine.Presence[^1], "minimised, in the tray or behind another window");
        presence.ChatOpen(0);
        Assert.AreEqual((false, 0L), engine.Presence[^1]);
    }

    [TestMethod]
    public void ReadEvents_ReadsWhoTypes_AndSkipsAMalformedList()
    {
        var batch = Encoding.UTF8.GetBytes("""
            [{"type":"engineTyping","chats":[{"id":4,"who":[{"person":{"id":11,"jid":"491111@s.whatsapp.net","name":"Ana","saved":true,"firstName":"Ana","hiddenNumber":null,"verified":false},"audio":true}]}]},
             {"type":"engineTyping","chats":[{"id":0,"who":[]}]},
             {"type":"engineTyping","chats":[{"id":5,"who":[{"audio":false}]}]},
             {"type":"engineTyping","chats":[]}]
            """);
        var events = EngineJson.ReadEvents(batch).OfType<EngineEvent.Typing>().ToList();
        Assert.HasCount(2, events, "the two malformed ones are skipped");
        var who = events[0].Chats.Single().Who.Single();
        Assert.AreEqual((4L, 11L, true), (events[0].Chats[0].Chat, who.Person.Id, who.Audio));
        Assert.IsEmpty(events[1].Chats, "nobody types any more");
    }

    [TestMethod]
    public void WriteSentLink_GivesTheCoreTheWordsOnly()
    {
        var json = EngineJson.WriteSentLink(new SentLink("https://example.com/a", "Made up", null, [1, 2, 3]));
        Assert.AreEqual("""{"link":"https://example.com/a","title":"Made up","description":null}""", json);
    }

    [TestMethod]
    public void WriteSentLink_GivesTheLargerPicturesSides()
    {
        var json = EngineJson.WriteSentLink(new SentLink("https://example.com/a", "Made up", null, [1, 2, 3], [4, 5, 6], 1024, 576));
        Assert.AreEqual("""{"link":"https://example.com/a","title":"Made up","description":null,"width":1024,"height":576}""", json);
    }
}
