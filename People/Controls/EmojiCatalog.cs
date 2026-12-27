using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace People.Controls;

/// <summary>One category of the full panel: its name, its tab's emoji and its emoji, in order.</summary>
[Microsoft.UI.Xaml.Data.Bindable]
public sealed class EmojiGroup(string name, string icon, IReadOnlyList<EmojiItem> items)
{
    public string Name { get; } = name;

    public string Icon { get; } = icon;

    public IReadOnlyList<EmojiItem> Items { get; } = items;
}

/// <summary>
/// The full panel's data, made once off the UI thread (D2b test): the categories in order, and each
/// emoji's search words in lower case. The panel's first open waits for it only if it isn't made yet.
/// </summary>
public sealed class EmojiCatalog
{
    private static Task<EmojiCatalog>? _loading;

    private readonly (EmojiItem Item, string Words)[] _search;

    private EmojiCatalog()
    {
        Groups = EmojiData.Categories
            .Select(name => new EmojiGroup(name, EmojiData.CategoryIcons.GetValueOrDefault(name, name[..1]),
                EmojiData.AllEmojis.Where(e => e.Category == name).ToArray()))
            .Where(group => group.Items.Count > 0)
            .ToArray();
        _search = EmojiData.AllEmojis.Select(e => (e, $"{e.Name} {e.Keywords}".ToLowerInvariant())).ToArray();
    }

    public IReadOnlyList<EmojiGroup> Groups { get; }

    /// <summary>Starts making the data on the thread pool, once; the conversation view calls it as it loads.</summary>
    public static Task<EmojiCatalog> LoadAsync() => _loading ??= Task.Run(() => new EmojiCatalog());

    /// <summary>
    /// The emoji whose name or keywords hold every word of <paramref name="query"/>, or the emoji typed
    /// itself; in the panel's order. About 500 emoji: well under a millisecond, so it runs as the user types.
    /// </summary>
    public List<EmojiItem> Search(string query)
    {
        var words = query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = new List<EmojiItem>();
        if (words.Length == 0) return found;
        foreach (var (item, text) in _search)
        {
            if (item.Emoji == query.Trim() || words.All(word => text.Contains(word, StringComparison.Ordinal))) found.Add(item);
        }
        return found;
    }
}
