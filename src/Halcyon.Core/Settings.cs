using System.Text.Json;
using System.Text.Json.Serialization;

namespace Halcyon.Core;

public static class AppPaths
{
    public static readonly string DefaultRoot =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Halcyon");
    public static string Root { get; set; } = DefaultRoot;
    public static bool IsDefaultRoot => string.Equals(Path.GetFullPath(Root).TrimEnd('\\'), DefaultRoot, StringComparison.OrdinalIgnoreCase);

    public static string WebData => Path.Combine(Root, "WebView");
    public static string Database => Path.Combine(Root, "halcyon.db");
    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string SessionFile => Path.Combine(Root, "session.json");

    /// <summary>
    /// This browser used to be called Surf. On the first run as Halcyon, move the old data folder over (same drive,
    /// so it's instant and keeps the WebView2 profile: cookies, logins, permissions) and point saved internal-page
    /// addresses at the new host. If anything fails (e.g. the old Surf is still running), start fresh and leave
    /// the old folder untouched.
    /// </summary>
    public static bool MigrateFromSurf(string? legacyRoot = null)
    {
        legacyRoot ??= Path.Combine(Path.GetDirectoryName(Root)!, "Surf");
        if (Directory.Exists(Root) || !Directory.Exists(legacyRoot)) return false;
        try { Directory.Move(legacyRoot, Root); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }

        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var old = Path.Combine(Root, "surf.db" + suffix);
            if (File.Exists(old)) File.Move(old, Database + suffix);
        }
        const string OldOrigin = "https://surf.local/", OldScheme = "surf://";
        foreach (var file in new[] { SessionFile, SettingsFile })
        {
            try
            {
                if (!File.Exists(file)) continue;
                var text = File.ReadAllText(file);
                // To the address of the time; InternalUrlMigration then moves it on to halcyon://.
                var updated = text.Replace(OldOrigin, InternalPages.LegacyOrigin).Replace(OldScheme, InternalPages.Prefix);
                if (updated != text) File.WriteAllText(file, updated);
            }
            catch (IOException) { }
        }
        try
        {
            if (File.Exists(Database))
            {
                using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Database}");
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = """
                    UPDATE history SET url = replace(url, $old, $new) WHERE url LIKE 'https://surf.local/%';
                    UPDATE bookmarks SET url = replace(url, $old, $new) WHERE url LIKE 'https://surf.local/%';
                    """;
                cmd.Parameters.AddWithValue("$old", OldOrigin);
                cmd.Parameters.AddWithValue("$new", InternalPages.LegacyOrigin);
                cmd.ExecuteNonQuery();
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); // release the file
        return true;
    }
}

/// <param name="SuggestTemplate">Where the engine's search suggestions come from (OpenSearch JSON), or null if it has none.</param>
public sealed record SearchEngine(string Name, string Template, string? SuggestTemplate = null)
{
    public static readonly SearchEngine[] All =
    [
        new("DuckDuckGo", "https://duckduckgo.com/?q={0}", "https://duckduckgo.com/ac/?q={0}&type=list"),
        new("Google", "https://www.google.com/search?q={0}", "https://suggestqueries.google.com/complete/search?client=firefox&ie=utf-8&oe=utf-8&q={0}"),
        new("Bing", "https://www.bing.com/search?q={0}", "https://api.bing.com/osjson.aspx?query={0}"),
        new("Brave", "https://search.brave.com/search?q={0}", "https://search.brave.com/api/suggest?q={0}"),
        new("Startpage", "https://www.startpage.com/do/search?q={0}"),
    ];

    public static SearchEngine ByName(string? name) =>
        All.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? All[0];
}

public sealed class Settings
{
    public string SearchEngine { get; set; } = "DuckDuckGo";
    /// <summary>"halcyon://newtab" or any URL.</summary>
    public string HomePage { get; set; } = InternalPages.NewTabDisplay;
    /// <summary>One of <see cref="Themes"/>.</summary>
    public string Theme { get; set; } = "Sky";
    /// <summary>Glossy scrollbars, accent-coloured form controls and selection colour on websites.</summary>
    public bool AeroWebTouches { get; set; } = true;
    /// <summary>"theme": sites render dark under dark Halcyon themes, light otherwise. "system": follow Windows.</summary>
    public string ColorScheme { get; set; } = "theme";
    /// <summary>"classic": tab strip in the title bar. "compact": one bar; tabs live in the Tab Overview (Halcyon orb).</summary>
    public string TabLayout { get; set; } = "classic";
    /// <summary>Ask the search engine for suggestions while typing (what you type is sent to it).</summary>
    public bool SearchSuggestions { get; set; } = true;

    /// <summary>Soft sounds for popping bubbles, finished downloads, the tab overview and closing tabs.</summary>
    public bool SoundEffects { get; set; } = true;

    /// <summary>Fill a site's login by itself when the vault has exactly one for it (and is unlocked).</summary>
    public bool VaultAutoFill { get; set; } = true;

    /// <summary>Lock the vault after this many minutes without using it; 0 = stay unlocked until Halcyon closes.</summary>
    public int VaultAutoLockMinutes { get; set; }

    /// <summary>Lock the vault when Windows locks, the user signs out or switches, or the PC goes to sleep.</summary>
    public bool VaultLockWithWindows { get; set; } = true;

    /// <summary>The logins the engine saved before the vault existed have been brought over (done once).</summary>
    public bool EdgePasswordsImported { get; set; }

    /// <summary>The question whether to delete the engine's old copies of them has been answered (it's asked once).</summary>
    public bool EngineCopiesAsked { get; set; }

    /// <summary>The engine's own autofill of addresses and other form fields (kept in its profile; not exportable).</summary>
    public bool AddressAutofill { get; set; } = true;
    /// <summary>Load plain http:// sites over HTTPS, and warn before any that can't be.</summary>
    public bool HttpsOnly { get; set; } = true;
    /// <summary>Hosts you chose "Continue to the insecure site" for.</summary>
    public List<string> HttpsOnlyExceptions { get; set; } = [];

    /// <summary>
    /// Microsoft Defender SmartScreen checks sites and downloads against Microsoft's lists of phishing and malware.
    /// It sends Microsoft the addresses it can't check locally, and what you download.
    /// </summary>
    public bool SmartScreen { get; set; } = true;

    /// <summary>The engine's tracking prevention: "balanced" or "strict".</summary>
    public string TrackingPrevention { get; set; } = "balanced";

    /// <summary>Let sites ask to show notifications. Off: such requests are turned down quietly.</summary>
    public bool NotificationPrompts { get; set; }

    /// <summary>What's cleared when the last Halcyon window closes. The password vault never is.</summary>
    public bool ClearHistoryOnExit { get; set; }
    public bool ClearCookiesOnExit { get; set; }
    public bool ClearCacheOnExit { get; set; }
    public bool ClearDownloadsOnExit { get; set; }
    [JsonIgnore] public bool ClearsAnythingOnExit => ClearHistoryOnExit || ClearCookiesOnExit || ClearCacheOnExit || ClearDownloadsOnExit;

    public bool AdBlock { get; set; } = true;
    public List<string> AdBlockAllowList { get; set; } = [];
    /// <summary>Sites that may open popups by themselves ("Always allow" on the blocked-popup bar).</summary>
    public List<string> PopupAllowList { get; set; } = [];
    /// <summary>Page zoom in percent, by site; sites at 100% aren't in it (<see cref="ZoomLevels"/>).</summary>
    public SortedDictionary<string, int> SiteZoom { get; set; } = [];
    public bool RestoreSession { get; set; } = true;
    /// <summary>Look for a new Halcyon once a day, download it, and install it on closing (installed copies only).</summary>
    public bool AutoUpdate { get; set; } = true;
    public bool ShowBookmarksBar { get; set; } = true;
    public int SuspendTabsAfterMinutes { get; set; } = 5;
    public string? DownloadFolder { get; set; }

    /// <summary>A new profile that hasn't been shown halcyon://welcome yet. Never set on one that was already in use.</summary>
    public bool WelcomePending { get; set; }

    /// <summary>Which of the one-time data changes have been made (<see cref="InternalUrlMigration.Version"/>).</summary>
    public int DataVersion { get; set; }

    [JsonIgnore] public string SearchTemplate => Core.SearchEngine.ByName(SearchEngine).Template;
    [JsonIgnore] public string HomeUrl => Omnibox.Resolve(HomePage, SearchTemplate) ?? InternalPages.Url("newtab");
    [JsonIgnore] public string DownloadDirectory => string.IsNullOrWhiteSpace(DownloadFolder)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
        : DownloadFolder;

    public static readonly string[] Themes = ["Sky", "Aqua", "Amethyst", "Night"];
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;

    public Settings Current { get; private set; }
    public event Action<Settings>? Changed;

    public SettingsStore(string? path = null)
    {
        _path = path ?? AppPaths.SettingsFile;
        Current = Load();
    }

    private Settings Load()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(_path), Json) ?? new Settings();
        }
        catch (JsonException) { /* corrupt file: fall back to defaults */ }
        return new Settings();
    }

    public void Update(Action<Settings> change)
    {
        change(Current);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
        File.Move(tmp, _path, overwrite: true);
        Changed?.Invoke(Current);
    }
}
