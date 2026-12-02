using System.Net.Http;
using Halcyon.Core;

namespace Halcyon.App.Services;

/// <summary>
/// Search suggestions from the search engine chosen in Settings. Plain GETs without cookies; a short cache;
/// any failure (offline, slow, odd reply) just means no suggestions.
/// </summary>
internal static class SuggestService
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly Dictionary<string, IReadOnlyList<string>> Cache = [];
    private static readonly Queue<string> CacheOrder = new();
    private const int CacheSize = 50;

    private static HttpClient CreateClient()
    {
        var http = new HttpClient(new SocketsHttpHandler { UseCookies = false, AutomaticDecompression = System.Net.DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(3),
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Halcyon/0.1");
        return http;
    }

    /// <summary>Suggestions for <paramref name="text"/>, or none if they're off, the engine has none, or it's an address.</summary>
    public static async Task<IReadOnlyList<string>> GetAsync(string text, CancellationToken ct)
    {
        text = text.Trim();
        var settings = AppServices.Settings.Current;
        var engine = SearchEngine.ByName(settings.SearchEngine);
        if (!settings.SearchSuggestions || text.Length == 0 || !IsSearch(text, engine)) return [];
        if (SearchSuggestions.Url(engine, text) is not { } url) return [];
        if (Cache.TryGetValue(url, out var cached)) return cached;
        try
        {
            var json = await Http.GetStringAsync(url, ct);
            var list = SearchSuggestions.Parse(json);
            Remember(url, list);
            return list;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return [];
        }
    }

    /// <summary>True when the omnibox would search for this text rather than go to it as an address.</summary>
    public static bool IsSearch(string text, SearchEngine engine)
    {
        var resolved = Omnibox.Resolve(text, engine.Template);
        return resolved is not null && resolved.StartsWith(string.Format(engine.Template, ""), StringComparison.Ordinal);
    }

    private static void Remember(string url, IReadOnlyList<string> list)
    {
        if (Cache.ContainsKey(url)) return;
        Cache[url] = list;
        CacheOrder.Enqueue(url);
        while (CacheOrder.Count > CacheSize) Cache.Remove(CacheOrder.Dequeue());
    }
}
