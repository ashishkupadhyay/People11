using Microsoft.Extensions.Logging.Abstractions;
using People.Services;

namespace People.AppTests;

/// <summary>
/// The tray's Quit asks once at a time (d16 log: the menu item raises its Command and its Click, the second
/// ask came while the first waited for the core, and its dialog failed with 0x80000019 three times).
/// </summary>
[TestClass]
public sealed class QuitAskTests
{
    private static TrayIconService Tray() => new(null!, NullLogger<TrayIconService>.Instance);

    [TestMethod]
    public async Task AskAsync_ASecondAskWhileTheFirstWaitsForTheCore_AsksNothing()
    {
        var tray = Tray();
        var core = new TaskCompletionSource<string?>();
        var reads = 0;
        var shown = 0;
        Task<string?> Read() { reads++; return core.Task; }
        Task<bool> Show(string content) { shown++; return Task.FromResult(true); }

        var first = tray.AskAsync(Read, Show);
        var second = tray.AskAsync(Read, Show);
        Assert.IsTrue(second.IsCompleted, "the second ask doesn't wait");
        Assert.IsFalse(await second, "and doesn't quit");

        core.SetResult("A message is still being sent.");
        Assert.IsTrue(await first);
        Assert.AreEqual(1, reads, "the core is asked once");
        Assert.AreEqual(1, shown, "one question");
    }

    [TestMethod]
    public async Task AskAsync_AfterAnAnswer_AsksAgain_AndNothingSendingQuitsWithoutAQuestion()
    {
        var tray = Tray();
        var shown = 0;
        Task<bool> Stay(string content) { shown++; return Task.FromResult(false); }

        Assert.IsFalse(await tray.AskAsync(() => Task.FromResult<string?>("A message is still being sent."), Stay), "Cancel: People stays");
        Assert.IsTrue(await tray.AskAsync(() => Task.FromResult<string?>(null), Stay), "nothing sending: quits at once");
        Assert.AreEqual(1, shown);
    }
}
