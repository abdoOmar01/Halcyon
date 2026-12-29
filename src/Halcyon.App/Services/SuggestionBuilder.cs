using Halcyon.App.Browser;
using Halcyon.Core;

namespace Halcyon.App.Services;

/// <summary>
/// The suggestion list shared by the address bar and the New Tab page's search box: "Search …" / "Go to …" first,
/// then open tabs that match, then the search engine's suggestions (when they arrive), then bookmarks and history.
/// </summary>
internal static class SuggestionBuilder
{
    public const int MaxRows = 10;
    public const int MaxTabs = 3;
    private const int MaxLocal = 5;
    public const int MaxWeb = 4;

    /// <summary>What can be shown at once, without asking the network.</summary>
    /// <param name="from">The tab you're searching from: it isn't offered itself, and it decides which windows count.</param>
    public static List<SuggestionItem> Local(string text, BrowserTab? from)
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
        foreach (var tab in OpenTabs(text, from))
        {
            seen.Add(tab.Url); // not again from history
            var host = tab.IsInternal || !Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) ? "" : u.Host.StartsWith("www.") ? u.Host[4..] : u.Host;
            list.Add(new SuggestionItem(string.IsNullOrWhiteSpace(tab.Title) ? tab.Url : tab.Title,
                host.Length > 0 ? $"Switch to tab · {host}" : "Switch to tab", tab.Url, "tab", tab));
        }

        var most = Math.Max(MaxLocal, list.Count + 2); // some history, however many tabs match
        foreach (var s in db.Bookmarks.Search(text, 3).Concat(db.History.Suggest(text, 7)))
        {
            if (!seen.Add(s.Url) || InternalPages.IsInternal(s.Url)) continue;
            list.Add(new SuggestionItem(string.IsNullOrWhiteSpace(s.Title) ? s.Url : s.Title, s.Url, s.Url,
                s.IsBookmark ? "bookmark" : "history"));
            if (list.Count >= most) break;
        }
        return list;
    }

    private static IEnumerable<BrowserTab> OpenTabs(string text, BrowserTab? from) =>
        WindowManager.TabsInReach(from).Where(t => t != from && t.InternalPage != "newtab")
            .Select(t => (Tab: t, Rank: TabSearch.Rank(text, t.Title, t.Url)))
            .Where(m => m.Rank is not null).OrderBy(m => m.Rank).Take(MaxTabs).Select(m => m.Tab);

    /// <summary>Where the engine's suggestions go: after the first row and the open tabs.</summary>
    public static int WebIndex(IReadOnlyList<SuggestionItem> rows) => rows.Count == 0 ? 0 : 1 + rows.Skip(1).TakeWhile(r => r.Tab is not null).Count();

    /// <summary>The full list: the local rows, with the engine's suggestions in their place among them.</summary>
    public static List<SuggestionItem> Merge(List<SuggestionItem> local, List<SuggestionItem> web)
    {
        if (local.Count == 0) return local;
        var seen = local.Select(s => s.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var at = WebIndex(local);
        return [.. local.Take(at), .. web.Where(r => seen.Add(r.Url)), .. local.Skip(at)];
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
