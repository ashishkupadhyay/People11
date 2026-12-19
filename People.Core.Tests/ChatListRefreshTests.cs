using People.Core.Helpers;
using People.Core.Models;

namespace People.Core.Tests;

/// <summary>
/// The chat list kept showing a message deleted on the phone until People restarted (Ashish,
/// 2026-12-19): its reload ran before the new preview arrived, and the next request was lost.
/// </summary>
[TestClass]
public sealed class ChatListRefreshTests
{
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMilliseconds(500);

    private readonly ManualTime _time = new();
    private int _refreshes;

    private CoalescedRefresh NewRefresh() => new(() => _refreshes++, MaxDelay, _time);

    [TestMethod]
    public void EveryLoneRequestIsFollowedByARefresh()
    {
        var refresh = NewRefresh();

        for (var i = 1; i <= 3; i++)
        {
            refresh.Request(Delay);
            _time.Advance(Delay);
            Assert.AreEqual(i, _refreshes);
            _time.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.AreEqual(3, _refreshes, "Nothing runs without a request.");
    }

    [TestMethod]
    public void ABurstRefreshesOnceAndCannotPushTheRefreshBack()
    {
        var refresh = NewRefresh();

        for (var i = 0; i < 9; i++)
        {
            refresh.Request(Delay);
            _time.Advance(TimeSpan.FromMilliseconds(50));
        }

        Assert.AreEqual(1, _refreshes);
    }

    [TestMethod]
    public void AShorterDelayBringsTheRefreshForwardAndALongOneIsCapped()
    {
        var refresh = NewRefresh();

        refresh.Request(TimeSpan.FromMilliseconds(1500));
        refresh.Request(TimeSpan.FromMilliseconds(100));
        _time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.AreEqual(1, _refreshes);

        refresh.Request(TimeSpan.FromMilliseconds(1500));
        _time.Advance(MaxDelay);
        Assert.AreEqual(2, _refreshes);
    }

    [TestMethod]
    public void ARequestMadeWhileTheRefreshRunsGetsItsOwn()
    {
        CoalescedRefresh? refresh = null;
        refresh = new CoalescedRefresh(
            () =>
            {
                if (++_refreshes == 1) refresh!.Request(Delay);
            },
            MaxDelay,
            _time);

        refresh.Request(Delay);
        _time.Advance(Delay);
        _time.Advance(Delay);

        Assert.AreEqual(2, _refreshes);
    }

    [TestMethod]
    public void ADeletedPreviewGivesWayToTheOlderMessageAndNeverComesBack()
    {
        var deleted = new DeletedMessages();
        deleted.Add("deleted");
        var withDeleted = NewChat("deleted", second: 200);
        var corrected = NewChat("older", second: 100);

        Assert.IsTrue(ChatPreviewRules.ShouldReplace(withDeleted, corrected, deleted), "Back to the message before it.");
        Assert.IsTrue(ChatPreviewRules.ShouldReplace(withDeleted, NewChat(null, second: 200), deleted), "Or to none.");
        Assert.IsFalse(ChatPreviewRules.ShouldReplace(corrected, withDeleted, deleted), "A list read before the delete.");
        Assert.IsFalse(ChatPreviewRules.ShouldReplace(NewChat(null, second: 200), withDeleted, deleted), "Also for an emptied chat.");
    }

    [TestMethod]
    [DataRow("a", 100, "b", 200, false, true, DisplayName = "Newer")]
    [DataRow("a", 200, "b", 100, false, false, DisplayName = "Older")]
    [DataRow("a", 100, "b", 100, false, true, DisplayName = "Same second")]
    [DataRow("pending_1", 100, "b", 100, false, false, DisplayName = "Same second, the user's message still pending")]
    [DataRow("pending_1", 100, "b", 100, true, true, DisplayName = "Same second, the user's newer message")]
    [DataRow(null, 100, "b", 50, false, true, DisplayName = "Nothing shown yet")]
    public void OtherwiseTheNewerPreviewWins(string? shown, int shownAt, string incoming, int incomingAt, bool outgoing, bool expected)
    {
        var next = NewChat(incoming, incomingAt);
        next.LastMessage!.IsOutgoing = outgoing;

        Assert.AreEqual(expected, ChatPreviewRules.ShouldReplace(NewChat(shown, shownAt), next, new DeletedMessages()));
    }

    private static Chat NewChat(string? lastMessageId, int second) => new()
    {
        Id = "15550000000@s.whatsapp.net",
        LastMessage = lastMessageId == null ? null : new Message { Id = lastMessageId },
        LastMessageTime = DateTimeOffset.FromUnixTimeSeconds(second),
    };

    /// <summary>A clock the test moves by hand, with one-shot timers.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            _now += by;
            foreach (var timer in _timers.ToList()) timer.FireIfDue();
        }

        private sealed class ManualTimer(ManualTime time, Action fire) : ITimer
        {
            private DateTimeOffset? _due;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                _due = dueTime == Timeout.InfiniteTimeSpan ? null : time._now + dueTime;
                return true;
            }

            public void FireIfDue()
            {
                if (_due is not { } due || due > time._now) return;
                _due = null;
                fire();
            }

            public void Dispose() => _due = null;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
