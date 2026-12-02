using Halcyon.Core;

namespace Halcyon.App.Services;

/// <summary>
/// The suggestion list shared by the address bar and the New Tab page's search box: "Search …" / "Go to …" first,
/// then the search engine's suggestions (when they arrive), then bookmarks and history.
/// </summary>
internal static class SuggestionBuilder
{
    public const int MaxRows = 9;
    public const int MaxWeb = 4;

    /// <summary>What can be shown at once, without asking the network.</summary>
    public static List<SuggestionItem> Local(string text)
    {
        var list = new List<SuggestionItem>();
        text = text.Trim();
        if (text.Length == 0) return list;

        var search = SearchEngine.ByName(AppServices.Settings.Current.SearchEngine);
        var resolved = Omnibox.Resolve(text, search.Template)!;
        list.Add(SuggestService.IsSearch(text, search)
            ? new SuggestionItem(text, $"Search {search.Name}", resolved, "search")
            : new SuggestionItem(text, "Go to address", resolved, "url"));

        var db = AppServices.Db;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { resolved };
        foreach (var s in db.Bookmarks.Search(text, 3).Concat(db.History.Suggest(text, 7)))
        {
            if (!seen.Add(s.Url) || InternalPages.IsInternal(s.Url)) continue;
            list.Add(new SuggestionItem(string.IsNullOrWhiteSpace(s.Title) ? s.Url : s.Title, s.Url, s.Url,
                s.IsBookmark ? "bookmark" : "history"));
            if (list.Count >= MaxRows - MaxWeb) break;
        }
        return list;
    }

    /// <summary>The full list: the first local row, the engine's suggestions, then the rest of the local rows.</summary>
    public static List<SuggestionItem> Merge(List<SuggestionItem> local, List<SuggestionItem> web)
    {
        if (local.Count == 0) return local;
        var seen = local.Select(s => s.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [local[0], .. web.Where(r => seen.Add(r.Url)), .. local.Skip(1)];
    }

    /// <summary>The engine's suggestions as rows, minus the one that's already the first row.</summary>
    public static List<SuggestionItem> Web(string text, IReadOnlyList<string> web)
    {
        var search = SearchEngine.ByName(AppServices.Settings.Current.SearchEngine);
        return web.Where(s => !s.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase))
            .Take(MaxWeb)
            .Select(s => new SuggestionItem(s, $"Search {search.Name}", string.Format(search.Template, Uri.EscapeDataString(s)), "suggest"))
            .ToList();
    }
}
