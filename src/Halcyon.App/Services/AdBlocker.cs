using System.IO;
using System.Net.Http;
using Halcyon.Core;

namespace Halcyon.App.Services;

/// <summary>
/// Owns the FilterEngine. Starts instantly from the small bundled list, then (in the background)
/// loads cached EasyList/EasyPrivacy, refreshing them weekly.
/// </summary>
internal sealed class AdBlocker
{
    private static readonly (string File, string Url)[] Lists =
    [
        ("easylist.txt", "https://easylist.to/easylist/easylist.txt"),
        ("easyprivacy.txt", "https://easylist.to/easylist/easyprivacy.txt"),
    ];
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

    private readonly SettingsStore _settings;
    private volatile FilterEngine _engine = new();
    private readonly Dictionary<string, string> _cssCache = new(StringComparer.OrdinalIgnoreCase);

    public string CacheFolder { get; } = Path.Combine(AppPaths.Root, "Filters");
    public bool Enabled => _settings.Current.AdBlock;
    public int RuleCount => _engine.NetworkRuleCount + _engine.CosmeticRuleCount;
    public DateTime? ListsUpdated { get; private set; }
    public event Action? Reloaded;

    public AdBlocker(SettingsStore settings)
    {
        _settings = settings;
        var starter = Path.Combine(AppServices.FiltersFolder, "starter.txt");
        if (File.Exists(starter)) _engine.Load(File.ReadLines(starter));
    }

    public bool IsAllowedSite(string? host) =>
        host is not null && _settings.Current.AdBlockAllowList.Any(h => h.Equals(host, StringComparison.OrdinalIgnoreCase));

    public void SetSiteAllowed(string host, bool allowed) => _settings.Update(s =>
    {
        s.AdBlockAllowList.RemoveAll(h => h.Equals(host, StringComparison.OrdinalIgnoreCase));
        if (allowed) s.AdBlockAllowList.Add(host);
    });

    public bool ShouldBlock(string url, string? pageHost, RequestType type) =>
        Enabled && !IsAllowedSite(pageHost) && _engine.ShouldBlock(url, pageHost, type);

    public string CosmeticCss(string host)
    {
        if (!Enabled || IsAllowedSite(host)) return "";
        lock (_cssCache)
        {
            if (_cssCache.TryGetValue(host, out var css)) return css;
            css = _engine.CosmeticCss(host);
            if (_cssCache.Count > 200) _cssCache.Clear();
            _cssCache[host] = css;
            return css;
        }
    }

    /// <summary>Load cached lists now; download any that are missing or stale.</summary>
    public async Task LoadAndRefreshAsync(bool force = false)
    {
        Directory.CreateDirectory(CacheFolder);
        if (Lists.Any(l => File.Exists(Path.Combine(CacheFolder, l.File)))) await RebuildAsync();

        var stale = Lists.Where(l =>
        {
            var p = Path.Combine(CacheFolder, l.File);
            return force || !File.Exists(p) || DateTime.UtcNow - File.GetLastWriteTimeUtc(p) > MaxAge;
        }).ToList();
        if (stale.Count == 0) return;

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Halcyon");
        var any = false;
        foreach (var (file, url) in stale)
        {
            try
            {
                var text = await http.GetStringAsync(url);
                if (!text.Contains("[Adblock") && !text.StartsWith('!')) continue; // not a filter list (captive portal etc.)
                var path = Path.Combine(CacheFolder, file);
                await File.WriteAllTextAsync(path + ".tmp", text);
                File.Move(path + ".tmp", path, overwrite: true);
                any = true;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException) { /* offline: keep old copy */ }
        }
        if (any) await RebuildAsync();
    }

    private async Task RebuildAsync()
    {
        var engine = await Task.Run(() =>
        {
            var e = new FilterEngine();
            var starter = Path.Combine(AppServices.FiltersFolder, "starter.txt");
            if (File.Exists(starter)) e.Load(File.ReadLines(starter));
            foreach (var (file, _) in Lists)
            {
                var p = Path.Combine(CacheFolder, file);
                if (File.Exists(p)) e.Load(File.ReadLines(p));
            }
            return e;
        });
        _engine = engine;
        lock (_cssCache) _cssCache.Clear();
        ListsUpdated = Lists.Select(l => Path.Combine(CacheFolder, l.File)).Where(File.Exists)
            .Select(File.GetLastWriteTime).DefaultIfEmpty().Max();
        Reloaded?.Invoke();
    }
}
