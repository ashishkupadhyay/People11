using System.Collections.ObjectModel;
using System.Collections.Specialized;
using People.Core.Helpers;

namespace People.Core.Tests;

/// <summary>Order changes of the chat list (UX-CHAT-46): right order, no Move, few rows touched.</summary>
[TestClass]
public class ListReorderTests
{
    private static (ObservableCollection<string> List, List<NotifyCollectionChangedAction> Events, int Moved) Run(string from, string to)
    {
        var items = from.Select(c => c.ToString()).ToDictionary(s => s);
        var list = new ObservableCollection<string>(from.Select(c => items[c.ToString()]));
        var events = new List<NotifyCollectionChangedAction>();
        list.CollectionChanged += (_, e) => events.Add(e.Action);
        int moved = ListReorder.Apply(list, to.Select(c => items[c.ToString()]).ToList());
        Assert.AreEqual(to, string.Concat(list));
        return (list, events, moved);
    }

    [TestMethod]
    [DataRow("abcdef", "abcdef", 0, DisplayName = "Already in order")]
    [DataRow("abcdef", "dabcef", 1, DisplayName = "One chat to the top")]
    [DataRow("abcdef", "bacdef", 1, DisplayName = "Second chat to the top")]
    [DataRow("abcdef", "febacd", 3, DisplayName = "Three chats to the top")]
    [DataRow("abcdef", "bcdeaf", 1, DisplayName = "One chat down")]
    [DataRow("abcdef", "bcdefa", 1, DisplayName = "One chat to the end")]
    public void TouchesOnlyTheChatsThatMoved(string from, string to, int expectedMoved)
    {
        var (_, events, moved) = Run(from, to);
        Assert.AreEqual(expectedMoved, moved);
        Assert.HasCount(expectedMoved * 2, events);
    }

    [TestMethod]
    public void NeverRaisesMove()
    {
        var (_, events, _) = Run("abcdef", "fedcba");
        Assert.DoesNotContain(NotifyCollectionChangedAction.Move, events);
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, events);
    }

    [TestMethod]
    public void EveryOrderOfSixIsReached()
    {
        static IEnumerable<string> Orders(string s) => s.Length <= 1
            ? [s]
            : s.SelectMany((c, i) => Orders(s.Remove(i, 1)).Select(rest => c + rest));
        int n = 0;
        foreach (var order in Orders("abcdef")) { Run("abcdef", order); n++; }
        Assert.AreEqual(720, n);
    }

    [TestMethod]
    public void AListWithOtherItemsIsRefused()
    {
        var list = new ObservableCollection<string> { "a", "b" };
        Assert.ThrowsExactly<ArgumentException>(() => ListReorder.Apply(list, ["a"]));
        Assert.ThrowsExactly<ArgumentException>(() => ListReorder.Apply(list, ["c", "a"]));
    }
}
