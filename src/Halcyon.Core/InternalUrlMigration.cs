using System.Text.RegularExpressions;

namespace Halcyon.Core;

/// <summary>
/// Halcyon's pages moved from https://halcyon.local/settings.html to halcyon://settings/. This rewrites the old
/// addresses where Halcyon keeps them: open tabs and their back/forward lists (session.json), history and bookmarks.
/// Run once, when <see cref="Settings.DataVersion"/> is older than <see cref="Version"/> (a restored old backup runs it again).
/// </summary>
public static partial class InternalUrlMigration
{
    /// <summary>The <see cref="Settings.DataVersion"/> this migration brings data up to.</summary>
    public const int Version = 1;

    // Up to ".html" only: whatever follows (?query#section, however the JSON escaped it) carries over as it is.
    [GeneratedRegex(@"https://halcyon\.local/[A-Za-z0-9_-]+\.html", RegexOptions.IgnoreCase)]
    private static partial Regex LegacyUrl();

    /// <summary>Every old internal address in a JSON or text file's contents, rewritten.</summary>
    public static string RewriteText(string text) => LegacyUrl().Replace(text, m => InternalPages.FromLegacy(m.Value));

    public static void Run(HalcyonDatabase db, string sessionFile)
    {
        try
        {
            if (File.Exists(sessionFile))
            {
                var text = File.ReadAllText(sessionFile);
                var updated = RewriteText(text);
                if (updated != text) File.WriteAllText(sessionFile, updated);
            }
        }
        catch (IOException) { } // the tabs reopen at their old addresses, which still lead to the right pages
        db.InTransaction(() =>
        {
            foreach (var table in new[] { "history", "bookmarks" })
                foreach (var (id, url) in db.Query($"SELECT id, url FROM {table} WHERE url LIKE 'https://halcyon.local/%'",
                             r => (r.GetInt64(0), r.GetString(1))))
                {
                    var now = InternalPages.FromLegacy(url);
                    if (now != url) db.Exec($"UPDATE {table} SET url = $u WHERE id = $id", ("$u", now), ("$id", id));
                }
            return 0;
        });
    }
}
