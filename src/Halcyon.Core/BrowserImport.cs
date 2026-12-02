using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Halcyon.Core;

public enum BrowserFamily { Chromium, Firefox }

/// <summary>One profile of another browser installed on this PC.</summary>
/// <param name="Profile">The profile's name, or empty when the browser has just one.</param>
public sealed record BrowserProfile(string Browser, string Profile, string Path, BrowserFamily Family)
{
    public string DisplayName => Profile.Length == 0 ? Browser : $"{Browser} ({Profile})";

    public string BookmarksFile => System.IO.Path.Combine(Path, Family == BrowserFamily.Chromium ? "Bookmarks" : "places.sqlite");
    public string HistoryFile => System.IO.Path.Combine(Path, Family == BrowserFamily.Chromium ? "History" : "places.sqlite");
    public bool HasBookmarks => File.Exists(BookmarksFile);
    public bool HasHistory => File.Exists(HistoryFile);
}

/// <summary>
/// Finds other browsers' profiles and reads their bookmarks and history. Their files are only read, never
/// changed: databases are copied first (the browser may have them open) and the copies are read.
/// </summary>
public static class BrowserImport
{
    /// <summary>How many of the most recent history entries an import brings over.</summary>
    public const int HistoryLimit = 20_000;

    private static readonly (string Name, string Dir, bool Roaming, bool Single)[] ChromiumBrowsers =
    [
        ("Google Chrome", @"Google\Chrome\User Data", false, false),
        ("Microsoft Edge", @"Microsoft\Edge\User Data", false, false),
        ("Brave", @"BraveSoftware\Brave-Browser\User Data", false, false),
        ("Vivaldi", @"Vivaldi\User Data", false, false),
        ("Chromium", @"Chromium\User Data", false, false),
        ("Opera", @"Opera Software\Opera Stable", true, true),
        ("Opera GX", @"Opera Software\Opera GX Stable", true, true),
    ];

    private static readonly (string Name, string Dir)[] FirefoxBrowsers =
    [
        ("Firefox", @"Mozilla\Firefox"),
        ("LibreWolf", "librewolf"),
        ("Waterfox", "Waterfox"),
        ("Floorp", "Floorp"),
    ];

    /// <summary>The profiles that have bookmarks or history, in the user's AppData folders.</summary>
    public static List<BrowserProfile> Detect(string localAppData, string roamingAppData)
    {
        var found = new List<BrowserProfile>();
        foreach (var (name, dir, roaming, single) in ChromiumBrowsers)
        {
            var root = Path.Combine(roaming ? roamingAppData : localAppData, dir);
            if (!Directory.Exists(root)) continue;
            var profiles = new List<BrowserProfile>();
            if (single)
            {
                var p = new BrowserProfile(name, "", root, BrowserFamily.Chromium);
                // Newer Opera versions keep the profile in a Default folder.
                var inner = p with { Path = Path.Combine(root, "Default") };
                profiles.Add(inner.HasBookmarks || inner.HasHistory ? inner : p);
            }
            else
            {
                var names = ChromiumProfileNames(Path.Combine(root, "Local State"));
                foreach (var d in Directory.EnumerateDirectories(root).Order(StringComparer.OrdinalIgnoreCase))
                {
                    var folder = Path.GetFileName(d);
                    if (folder != "Default" && !folder.StartsWith("Profile ", StringComparison.Ordinal)) continue;
                    profiles.Add(new BrowserProfile(name, names.GetValueOrDefault(folder, folder), d, BrowserFamily.Chromium));
                }
            }
            profiles.RemoveAll(p => !p.HasBookmarks && !p.HasHistory);
            if (profiles.Count == 1) profiles[0] = profiles[0] with { Profile = "" };
            found.AddRange(profiles);
        }

        foreach (var (name, dir) in FirefoxBrowsers)
        {
            var root = Path.Combine(roamingAppData, dir);
            var profiles = FirefoxProfiles(root).Select(p => new BrowserProfile(name, p.Name, p.Path, BrowserFamily.Firefox))
                .Where(p => p.HasBookmarks).ToList();
            if (profiles.Count == 1) profiles[0] = profiles[0] with { Profile = "" };
            found.AddRange(profiles);
        }
        return found;
    }

    private static Dictionary<string, string> ChromiumProfileNames(string localState)
    {
        var names = new Dictionary<string, string>();
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(localState));
            if (doc.RootElement.TryGetProperty("profile", out var p) && p.TryGetProperty("info_cache", out var cache))
                foreach (var e in cache.EnumerateObject())
                    if (e.Value.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } s) names[e.Name] = s;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { }
        return names;
    }

    /// <summary>Profiles listed in a Firefox-family browser's profiles.ini.</summary>
    internal static List<(string Name, string Path)> FirefoxProfiles(string root)
    {
        var list = new List<(string, string)>();
        string[] lines;
        try { lines = File.ReadAllLines(Path.Combine(root, "profiles.ini")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return list; }

        Dictionary<string, string>? section = null;
        void Flush()
        {
            if (section is null || !section.TryGetValue("path", out var p)) return;
            var full = section.GetValueOrDefault("isrelative", "1") == "1" ? Path.Combine(root, p.Replace('/', '\\')) : p;
            list.Add((section.GetValueOrDefault("name", Path.GetFileName(full)), full));
        }
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                Flush();
                section = line.StartsWith("[Profile", StringComparison.OrdinalIgnoreCase) ? new(StringComparer.OrdinalIgnoreCase) : null;
            }
            else if (section is not null && line.IndexOf('=') is > 0 and var eq)
                section[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        Flush();
        return list;
    }

    // ---- Chromium (Chrome, Edge, Brave, Vivaldi, Opera) -----------------------------------------

    /// <summary>A Chromium "Bookmarks" file: the bar's contents, then "Other bookmarks" and "Mobile bookmarks" as folders.</summary>
    public static BookmarkNode ReadChromiumBookmarks(string json)
    {
        var root = BookmarkNode.Folder("Bookmarks");
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("roots", out var roots)) return root;
        if (roots.TryGetProperty("bookmark_bar", out var bar)) root.Children.AddRange(ChromiumChildren(bar, 0));
        foreach (var (key, fallback) in new[] { ("other", "Other bookmarks"), ("synced", "Mobile bookmarks") })
        {
            if (!roots.TryGetProperty(key, out var node)) continue;
            var folder = BookmarkNode.Folder(Name(node) is { Length: > 0 } n ? n : fallback);
            folder.Children.AddRange(ChromiumChildren(node, 0));
            if (folder.CountLinks() > 0) root.Children.Add(folder);
        }
        return root;
    }

    private static IEnumerable<BookmarkNode> ChromiumChildren(JsonElement folder, int depth)
    {
        if (depth > 64 || !folder.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array) yield break;
        foreach (var c in children.EnumerateArray())
        {
            var type = c.TryGetProperty("type", out var t) ? t.GetString() : null;
            var added = c.TryGetProperty("date_added", out var d) && long.TryParse(d.GetString(), out var us) ? FromWebKit(us) : 0;
            if (type == "folder")
            {
                var f = BookmarkNode.Folder(Name(c), added);
                f.Children.AddRange(ChromiumChildren(c, depth + 1));
                yield return f;
            }
            else if (type == "url" && c.TryGetProperty("url", out var u) && u.GetString() is { } url && BookmarkNode.IsImportable(url))
                yield return BookmarkNode.Link(Name(c) is { Length: > 0 } n ? n : url, url, added);
        }
    }

    private static string Name(JsonElement e) => e.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";

    /// <summary>Chromium's time: microseconds since 1601. Returns Unix milliseconds.</summary>
    public static long FromWebKit(long microseconds) => microseconds <= 0 ? 0 : microseconds / 1000 - 11_644_473_600_000;

    /// <summary>The most recent pages from a copy of a Chromium "History" database.</summary>
    public static List<(string Url, string Title, long Visited)> ReadChromiumHistory(string dbCopy, int limit = HistoryLimit) =>
        Query(dbCopy, "SELECT url, title, last_visit_time FROM urls WHERE hidden=0 AND last_visit_time>0 ORDER BY last_visit_time DESC LIMIT $n",
            r => (r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), FromWebKit(r.GetInt64(2))), limit)
        .Where(v => BookmarkNode.IsWebAddress(v.Item1)).ToList();

    // ---- Firefox family ---------------------------------------------------------------------------

    /// <summary>
    /// Bookmarks from a copy of Firefox's places.sqlite: the toolbar's contents, then "Bookmarks menu",
    /// "Other bookmarks" and "Mobile bookmarks" as folders. Tags and separators are left out.
    /// </summary>
    public static BookmarkNode ReadFirefoxBookmarks(string dbCopy)
    {
        var rows = Query(dbCopy, """
            SELECT b.id, b.type, b.parent, COALESCE(b.title,''), p.url, COALESCE(b.dateAdded,0), COALESCE(b.guid,'')
            FROM moz_bookmarks b LEFT JOIN moz_places p ON p.id=b.fk ORDER BY b.parent, b.position
            """,
            r => (Id: r.GetInt64(0), Type: r.GetInt32(1), Parent: r.GetInt64(2), Title: r.GetString(3),
                  Url: r.IsDBNull(4) ? null : r.GetString(4), Added: r.GetInt64(5) / 1000, Guid: r.GetString(6)), int.MaxValue);
        var byParent = rows.ToLookup(r => r.Parent);
        var byGuid = rows.GroupBy(r => r.Guid).ToDictionary(g => g.Key, g => g.First());

        IEnumerable<BookmarkNode> Children(long id, int depth)
        {
            if (depth > 64) yield break;
            foreach (var r in byParent[id])
            {
                if (r.Type == 2)
                {
                    var f = BookmarkNode.Folder(r.Title, r.Added);
                    f.Children.AddRange(Children(r.Id, depth + 1));
                    yield return f;
                }
                else if (r.Type == 1 && r.Url is { } url && BookmarkNode.IsImportable(url))
                    yield return BookmarkNode.Link(r.Title.Length > 0 ? r.Title : url, url, r.Added);
            }
        }

        var root = BookmarkNode.Folder("Bookmarks");
        if (byGuid.TryGetValue("toolbar_____", out var toolbar)) root.Children.AddRange(Children(toolbar.Id, 0));
        foreach (var (guid, title) in new[] { ("menu________", "Bookmarks menu"), ("unfiled_____", "Other bookmarks"), ("mobile______", "Mobile bookmarks") })
        {
            if (!byGuid.TryGetValue(guid, out var node)) continue;
            var folder = BookmarkNode.Folder(title);
            folder.Children.AddRange(Children(node.Id, 0));
            if (folder.CountLinks() > 0) root.Children.Add(folder);
        }
        return root;
    }

    /// <summary>The most recent pages from a copy of Firefox's places.sqlite.</summary>
    public static List<(string Url, string Title, long Visited)> ReadFirefoxHistory(string dbCopy, int limit = HistoryLimit) =>
        Query(dbCopy, """
            SELECT url, COALESCE(title,''), last_visit_date FROM moz_places
            WHERE last_visit_date IS NOT NULL AND hidden=0 ORDER BY last_visit_date DESC LIMIT $n
            """,
            r => (r.GetString(0), r.GetString(1), r.GetInt64(2) / 1000), limit)
        .Where(v => BookmarkNode.IsWebAddress(v.Item1)).ToList();

    // ---- Files ------------------------------------------------------------------------------------

    /// <summary>
    /// Copies a database the other browser may have open (with its write-ahead log, if any) into a folder of
    /// Halcyon's, so it can be read without touching the original. Throws IOException if the browser has it locked.
    /// </summary>
    public static string CopyDatabase(string source, string intoFolder)
    {
        Directory.CreateDirectory(intoFolder);
        var target = Path.Combine(intoFolder, Path.GetFileName(source));
        foreach (var suffix in new[] { "", "-wal" })
        {
            if (!File.Exists(source + suffix)) continue;
            using var from = new FileStream(source + suffix, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var to = File.Create(target + suffix);
            from.CopyTo(to);
        }
        return target;
    }

    private static List<T> Query<T>(string db, string sql, Func<SqliteDataReader, T> map, int limit)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$n", limit);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }
}
