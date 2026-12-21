namespace People.Core.Helpers;

/// <summary>
/// Makes a bound list show a new snapshot of rows with as few changes as possible (UX-CHAT-03):
/// items whose row is gone are removed, the others get their new row in place, new rows get new
/// items, and the order is fixed with <see cref="ListReorder"/> (RemoveAt and Insert, never Move,
/// UX-CHAT-46). Never clears the list.
/// </summary>
public static class KeyedListSync
{
    /// <summary>Returns true when anything in <paramref name="list"/> changed.</summary>
    public static bool Apply<TItem, TRow>(
        IList<TItem> list,
        IReadOnlyList<TRow> rows,
        Func<TItem, long> itemKey,
        Func<TRow, long> rowKey,
        Func<TRow, TItem> create,
        Action<TItem, TRow> update)
        where TItem : class
    {
        var wanted = new Dictionary<long, TRow>(rows.Count);
        foreach (var row in rows) wanted[rowKey(row)] = row;

        bool changed = false;
        var existing = new Dictionary<long, TItem>(list.Count);
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var key = itemKey(list[i]);
            if (!wanted.ContainsKey(key) || !existing.TryAdd(key, list[i]))
            {
                list.RemoveAt(i);
                changed = true;
            }
        }

        var target = new List<TItem>(rows.Count);
        var placed = new HashSet<long>(rows.Count);
        foreach (var row in rows)
        {
            var key = rowKey(row);
            if (!placed.Add(key)) continue;
            if (existing.TryGetValue(key, out var item))
            {
                update(item, row);
            }
            else
            {
                item = create(row);
                existing[key] = item;
                // Where it belongs, as far as the list is in order already; ListReorder fixes the rest.
                list.Insert(Math.Min(target.Count, list.Count), item);
                changed = true;
            }
            target.Add(item);
        }

        return ListReorder.Apply(list, target) > 0 || changed;
    }
}
