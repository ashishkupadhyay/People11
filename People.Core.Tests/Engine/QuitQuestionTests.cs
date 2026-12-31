using People.Core.Engine;

namespace People.Core.Tests.Engine;

/// <summary>The question before quitting while something is sending (plan-09 D5b, UX-NOTIF-15).</summary>
[TestClass]
public sealed class QuitQuestionTests
{
    private static readonly Dictionary<string, string> Strings = new()
    {
        ["QuitSendingMessage"] = "A message is still being sent.",
        ["QuitSendingMessages"] = "{0} messages are still being sent.",
        ["QuitSendingChange"] = "A change you made is still being sent.",
        ["QuitSendingChanges"] = "{0} changes you made are still being sent.",
        ["QuitSendingLaterOne"] = "It will be sent the next time People runs.",
        ["QuitSendingLaterMany"] = "They will be sent the next time People runs.",
        ["QuitPreparingOne"] = "A photo or video is still being prepared for sending. If you quit now, it won't be sent.",
        ["QuitPreparingMany"] = "{0} photos or videos are still being prepared for sending. If you quit now, they won't be sent.",
    };

    private static string Text(string key) => Strings[key];

    [TestMethod]
    public void Content_NothingSendingAsksNothing() => Assert.IsNull(QuitQuestion.Content(StillSending.None, Text));

    [TestMethod]
    [DataRow(1L, 0L, "A message is still being sent. It will be sent the next time People runs.")]
    [DataRow(3L, 2L, "3 messages are still being sent. They will be sent the next time People runs.")]
    [DataRow(0L, 1L, "A change you made is still being sent. It will be sent the next time People runs.")]
    [DataRow(0L, 4L, "4 changes you made are still being sent. They will be sent the next time People runs.")]
    public void Content_SaysWhatGoesAtTheNextStart(long messages, long changes, string expected) =>
        Assert.AreEqual(expected, QuitQuestion.Content(new StillSending(messages, changes), Text));

    /// <summary>d15: a video being prepared is lost by a quit, and the dialog says so, not that it goes later.</summary>
    [TestMethod]
    [DataRow(0L, 0L, 1L, "A photo or video is still being prepared for sending. If you quit now, it won't be sent.")]
    [DataRow(0L, 0L, 2L, "2 photos or videos are still being prepared for sending. If you quit now, they won't be sent.")]
    [DataRow(1L, 0L, 1L, "A photo or video is still being prepared for sending. If you quit now, it won't be sent. A message is still being sent. It will be sent the next time People runs.")]
    public void Content_SaysAFileBeingPreparedIsLost(long messages, long changes, long preparing, string expected) =>
        Assert.AreEqual(expected, QuitQuestion.Content(new StillSending(messages, changes, preparing), Text));

    [TestMethod]
    public void ReadSending_ReadsTheCountsAndNoNegativeOnes()
    {
        Assert.AreEqual(new StillSending(2, 1), EngineJson.ReadSending("""{"messages":2,"changes":1}"""));
        Assert.AreEqual(new StillSending(2, 1, 1), EngineJson.ReadSending("""{"messages":2,"changes":1,"preparing":1}"""));
        Assert.AreEqual(StillSending.None, EngineJson.ReadSending("""{"messages":-5,"changes":-1}"""));
    }

    [TestMethod]
    public async Task StillSendingAsync_NothingBeforeTheCoreStarted()
    {
        var engine = new FakeEngine { StillSending = new StillSending(1, 0) };
        using var store = new ChatListStore(engine);
        var lifetime = new EngineLifetime(engine, store, Path.GetTempPath());

        Assert.AreEqual(StillSending.None, await lifetime.StillSendingAsync(TimeSpan.FromSeconds(1)));
        await lifetime.StartAsync();
        Assert.AreEqual(new StillSending(1, 0), await lifetime.StillSendingAsync(TimeSpan.FromSeconds(1)));
    }
}
