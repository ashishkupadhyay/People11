namespace People.Core.Helpers;

/// <summary>
/// Puts a bound list into a new order with RemoveAt and Insert, never Move, and touches only
/// the items that changed place (UX-CHAT-46).
/// WinUI's ItemsStackPanel scrolls along with a row that gets an ObservableCollection.Move, in
/// every ItemsUpdatingScrollMode: a list at the top ended up one row down, with the chat that
/// had the new message out of sight above it. With a remove and an insert, a list at the top
/// stays at the top, and a scrolled list keeps its visible rows still (measured 2026-12-18).
/// </summary>
public static class ListReorder
{
    /// <summary>
    /// Reorders <paramref name="list"/> to match <paramref name="target"/>, which must hold the
    /// same items. Returns how many items were taken out and put back.
    /// </summary>
    public static int Apply<T>(IList<T> list, IReadOnlyList<T> target) where T : class
    {
        if (list.Count != target.Count)
            throw new ArgumentException("The target must hold the same items as the list.", nameof(target));

        int moved = 0;
        for (int i = 0; i < target.Count; i++)
        {
            // An item that belongs further down, with the right one just below it, goes down
            // itself; otherwise every item it passes would be moved up one by one.
            while (!ReferenceEquals(list[i], target[i]))
            {
                var current = list[i];
                int to;
                if (i + 1 < list.Count && ReferenceEquals(list[i + 1], target[i]) &&
                    (to = IndexOf(target, current, i + 1)) > i + 1)
                {
                    list.RemoveAt(i);
                    list.Insert(to, current);
                }
                else
                {
                    int from = IndexOf(list, target[i], i + 1);
                    if (from < 0)
                        throw new ArgumentException("The target must hold the same items as the list.", nameof(target));
                    var item = list[from];
                    list.RemoveAt(from);
                    list.Insert(i, item);
                }
                moved++;
            }
        }
        return moved;
    }

    private static int IndexOf<T>(IEnumerable<T> items, T item, int start) where T : class
    {
        int i = 0;
        foreach (var x in items)
        {
            if (i >= start && ReferenceEquals(x, item)) return i;
            i++;
        }
        return -1;
    }
}
