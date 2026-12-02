using Microsoft.Data.Sqlite;

namespace Halcyon.Core;

/// <param name="ParentId">The folder it's in; null for the bookmarks bar itself.</param>
/// <param name="IsFolder">A folder has no URL; its contents have it as their parent.</param>
public sealed record Bookmark(long Id, string Url, string Title, long Created, long? ParentId = null, bool IsFolder = false)
{
    /// <summary>What hovering shows: a bookmark's address, a folder's name.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Hint => IsFolder ? Title : Url;
}
public sealed record HistoryEntry(long Id, string Url, string Title, long Visited);
public sealed record Suggestion(string Url, string Title, bool IsBookmark);
public sealed record DownloadRecord(long Id, string Url, string Path, long TotalBytes, string State, long Started);

/// <summary>One SQLite file holding bookmarks, history and downloads. Not thread-safe: use from the UI thread.</summary>
public sealed class HalcyonDatabase : IDisposable
{
    private readonly SqliteConnection _db;

    public BookmarkRepo Bookmarks { get; }
    public HistoryRepo History { get; }
    public DownloadRepo Downloads { get; }

    public HalcyonDatabase(string path)
    {
        if (path != ":memory:") Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        _db = new SqliteConnection($"Data Source={path}");
        _db.Open();
        Exec("""
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            CREATE TABLE IF NOT EXISTS bookmarks(
                id INTEGER PRIMARY KEY, url TEXT NOT NULL, title TEXT NOT NULL DEFAULT '',
                position INTEGER NOT NULL DEFAULT 0, created INTEGER NOT NULL,
                parent_id INTEGER, is_folder INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS history(
                id INTEGER PRIMARY KEY, url TEXT NOT NULL, title TEXT NOT NULL DEFAULT '', visited INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_history_visited ON history(visited);
            CREATE INDEX IF NOT EXISTS ix_history_url ON history(url);
            CREATE TABLE IF NOT EXISTS downloads(
                id INTEGER PRIMARY KEY, url TEXT NOT NULL, path TEXT NOT NULL, total INTEGER NOT NULL DEFAULT 0,
                state TEXT NOT NULL, started INTEGER NOT NULL);
            """);
        // Bookmark folders came later: add their columns to older databases.
        if (!Query("PRAGMA table_info(bookmarks)", r => r.GetString(1)).Contains("parent_id"))
            Exec("ALTER TABLE bookmarks ADD COLUMN parent_id INTEGER; ALTER TABLE bookmarks ADD COLUMN is_folder INTEGER NOT NULL DEFAULT 0;");
        Exec("CREATE INDEX IF NOT EXISTS ix_bookmarks_parent ON bookmarks(parent_id, position)");
        Bookmarks = new BookmarkRepo(this);
        History = new HistoryRepo(this);
        Downloads = new DownloadRepo(this);
    }

    internal static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    internal SqliteCommand Cmd(string sql, params (string name, object? value)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    internal int Exec(string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(sql, args);
        return cmd.ExecuteNonQuery();
    }

    internal long Scalar(string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(sql, args);
        var r = cmd.ExecuteScalar();
        return r is null or DBNull ? 0 : Convert.ToInt64(r);
    }

    internal List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] args)
    {
        using var cmd = Cmd(sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    /// <summary>Runs it all or nothing (and much faster than one write at a time, for imports).</summary>
    internal T InTransaction<T>(Func<T> work)
    {
        Exec("BEGIN");
        try { var r = work(); Exec("COMMIT"); return r; }
        catch { Exec("ROLLBACK"); throw; }
    }

    /// <summary>A consistent copy of the whole database in one file (for backups), while it stays in use.</summary>
    public void SnapshotTo(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        Exec("VACUUM INTO $p", ("$p", path));
    }

    internal static string Like(string q) =>
        "%" + q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    public void Dispose() => _db.Dispose();
}

public sealed class BookmarkRepo(HalcyonDatabase db)
{
    public event Action? Changed;

    private const string Cols = "id,url,title,created,parent_id,is_folder";

    private static Bookmark Map(SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.IsDBNull(4) ? null : r.GetInt64(4), r.GetInt64(5) != 0);

    /// <summary>Everything, folders included, in each folder's order.</summary>
    public List<Bookmark> All() => db.Query($"SELECT {Cols} FROM bookmarks ORDER BY position, id", Map);

    /// <summary>Just the bookmarks (no folders), wherever they are.</summary>
    public List<Bookmark> Links() => db.Query($"SELECT {Cols} FROM bookmarks WHERE is_folder=0 ORDER BY position, id", Map);

    /// <summary>What's in a folder, in order; null for the bookmarks bar.</summary>
    public List<Bookmark> Children(long? parentId) =>
        db.Query($"SELECT {Cols} FROM bookmarks WHERE parent_id IS $p ORDER BY position, id", Map, ("$p", parentId));

    public Bookmark? Get(long id) => db.Query($"SELECT {Cols} FROM bookmarks WHERE id=$id", Map, ("$id", id)).FirstOrDefault();

    public Bookmark? Find(string url) =>
        db.Query($"SELECT {Cols} FROM bookmarks WHERE url=$u AND is_folder=0 LIMIT 1", Map, ("$u", url)).FirstOrDefault();

    /// <summary>Bookmarks a page (on the bar unless a folder is given). Already bookmarked: returns that one.</summary>
    public long Add(string url, string title, long? parentId = null)
    {
        if (Find(url) is { } existing) return existing.Id;
        var id = Insert(url, title, CheckFolder(parentId), false, HalcyonDatabase.Now);
        Changed?.Invoke();
        return id;
    }

    public long AddFolder(string title, long? parentId = null)
    {
        var id = Insert("", string.IsNullOrWhiteSpace(title) ? "New folder" : title.Trim(), CheckFolder(parentId), true, HalcyonDatabase.Now);
        Changed?.Invoke();
        return id;
    }

    private long Insert(string url, string title, long? parentId, bool folder, long created)
    {
        var pos = db.Scalar("SELECT COALESCE(MAX(position),0)+1 FROM bookmarks WHERE parent_id IS $p", ("$p", parentId));
        db.Exec("INSERT INTO bookmarks(url,title,position,created,parent_id,is_folder) VALUES($u,$t,$pos,$c,$p,$f)",
            ("$u", url), ("$t", title), ("$pos", pos), ("$c", created), ("$p", parentId), ("$f", folder ? 1 : 0));
        return db.Scalar("SELECT last_insert_rowid()");
    }

    private long? CheckFolder(long? parentId) =>
        parentId is null || Get(parentId.Value) is { IsFolder: true } ? parentId : throw new ArgumentException("That folder doesn't exist.");

    public void Rename(long id, string title)
    {
        db.Exec("UPDATE bookmarks SET title=$t WHERE id=$id", ("$t", title), ("$id", id));
        Changed?.Invoke();
    }

    /// <summary>Changes a bookmark's name and address (only web, file and FTP addresses).</summary>
    public void Update(long id, string title, string url)
    {
        if (Get(id) is not { IsFolder: false }) return;
        if (!BookmarkNode.IsImportable(url)) throw new ArgumentException("That isn't a web address.");
        db.Exec("UPDATE bookmarks SET title=$t, url=$u WHERE id=$id", ("$t", title), ("$u", url), ("$id", id));
        Changed?.Invoke();
    }

    /// <summary>Removes a bookmark, or a folder and everything in it.</summary>
    public void Remove(long id)
    {
        db.Exec("""
            WITH RECURSIVE t(id) AS (SELECT $id UNION ALL SELECT b.id FROM bookmarks b JOIN t ON b.parent_id=t.id)
            DELETE FROM bookmarks WHERE id IN (SELECT id FROM t)
            """, ("$id", id));
        Changed?.Invoke();
    }

    /// <summary>How many bookmarks a folder holds, counting its subfolders' too.</summary>
    public long CountInside(long folderId) => db.Scalar("""
        WITH RECURSIVE t(id) AS (SELECT id FROM bookmarks WHERE parent_id=$id UNION ALL SELECT b.id FROM bookmarks b JOIN t ON b.parent_id=t.id)
        SELECT COUNT(*) FROM bookmarks WHERE id IN (SELECT id FROM t) AND is_folder=0
        """, ("$id", folderId));

    /// <summary>
    /// Moves an item into a folder (null: the bar), before another item there (null: at the end).
    /// A folder can't go inside itself; returns false then.
    /// </summary>
    public bool Move(long id, long? parentId, long? beforeId = null)
    {
        if (Get(id) is not { } item) return false;
        for (var p = parentId; p is not null; p = Get(p.Value)?.ParentId)
            if (p == id) return false;
        CheckFolder(parentId);
        var order = Children(parentId).Select(b => b.Id).Where(x => x != id).ToList();
        var at = beforeId is { } before && order.IndexOf(before) is >= 0 and var i ? i : order.Count;
        order.Insert(at, item.Id);
        db.InTransaction(() =>
        {
            db.Exec("UPDATE bookmarks SET parent_id=$p WHERE id=$id", ("$p", parentId), ("$id", id));
            for (var n = 0; n < order.Count; n++)
                db.Exec("UPDATE bookmarks SET position=$n WHERE id=$id", ("$n", n + 1), ("$id", order[n]));
            return 0;
        });
        Changed?.Invoke();
        return true;
    }

    /// <summary>All bookmarks as a tree: the root's children are the bookmarks bar.</summary>
    public BookmarkNode Tree()
    {
        var all = All();
        var byParent = all.ToLookup(b => b.ParentId);
        BookmarkNode Build(Bookmark b)
        {
            var node = b.IsFolder ? BookmarkNode.Folder(b.Title, b.Created) : BookmarkNode.Link(b.Title, b.Url, b.Created);
            if (b.IsFolder) node.Children.AddRange(byParent[b.Id].Select(Build));
            return node;
        }
        var root = BookmarkNode.Folder("Bookmarks bar");
        root.Children.AddRange(byParent[null].Select(Build));
        return root;
    }

    /// <summary>
    /// Adds an imported tree as a new folder on the bar (e.g. "Imported from Chrome"; a second import from the same
    /// place gets "(2)" and so on), keeping its folders.
    /// Returns how many bookmarks came in; nothing is added if there were none.
    /// </summary>
    public int Import(BookmarkNode root, string folderTitle)
    {
        if (root.CountLinks() == 0) return 0;
        var taken = Children(null).Where(b => b.IsFolder).Select(b => b.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var title = folderTitle;
        for (var n = 2; taken.Contains(title); n++) title = $"{folderTitle} ({n})";
        var count = db.InTransaction(() =>
        {
            var n = 0;
            void Add(BookmarkNode node, long parent)
            {
                foreach (var c in node.Children)
                {
                    var created = c.Added > 0 ? c.Added : HalcyonDatabase.Now;
                    if (c.IsFolder)
                    {
                        if (c.CountLinks() == 0) continue;
                        Add(c, Insert("", string.IsNullOrWhiteSpace(c.Title) ? "Folder" : c.Title, parent, true, created));
                    }
                    else if (BookmarkNode.IsImportable(c.Url!))
                    {
                        Insert(c.Url!, string.IsNullOrWhiteSpace(c.Title) ? c.Url! : c.Title, parent, false, created);
                        n++;
                    }
                }
            }
            Add(root, Insert("", title, null, true, HalcyonDatabase.Now));
            return n;
        });
        Changed?.Invoke();
        return count;
    }

    public List<Suggestion> Search(string q, int limit) => db.Query(
        @"SELECT url,title FROM bookmarks WHERE is_folder=0 AND (url LIKE $q ESCAPE '\' OR title LIKE $q ESCAPE '\') ORDER BY position LIMIT $n",
        r => new Suggestion(r.GetString(0), r.GetString(1), true), ("$q", HalcyonDatabase.Like(q)), ("$n", limit));
}

public sealed class HistoryRepo(HalcyonDatabase db)
{
    /// <summary>Revisits within this window update the existing row instead of adding a new one.</summary>
    private const long MergeWindowMs = 30 * 60 * 1000;

    public void AddVisit(string url, string title)
    {
        var now = HalcyonDatabase.Now;
        var recent = db.Scalar("SELECT id FROM history WHERE url=$u AND visited>$since ORDER BY visited DESC LIMIT 1",
            ("$u", url), ("$since", now - MergeWindowMs));
        if (recent != 0)
            db.Exec("UPDATE history SET visited=$v, title=CASE WHEN $t='' THEN title ELSE $t END WHERE id=$id",
                ("$v", now), ("$t", title), ("$id", recent));
        else
            db.Exec("INSERT INTO history(url,title,visited) VALUES($u,$t,$v)", ("$u", url), ("$t", title), ("$v", now));
    }

    public void UpdateTitle(string url, string title) => db.Exec(
        "UPDATE history SET title=$t WHERE id=(SELECT id FROM history WHERE url=$u ORDER BY visited DESC LIMIT 1)",
        ("$t", title), ("$u", url));

    public List<HistoryEntry> Recent(string? query = null, int limit = 200, int offset = 0) => db.Query(
        @"SELECT id,url,title,visited FROM history
          WHERE $q IS NULL OR url LIKE $q ESCAPE '\' OR title LIKE $q ESCAPE '\'
          ORDER BY visited DESC LIMIT $n OFFSET $o",
        r => new HistoryEntry(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3)),
        ("$q", string.IsNullOrWhiteSpace(query) ? null : HalcyonDatabase.Like(query.Trim())), ("$n", limit), ("$o", offset));

    /// <summary>Most-visited URLs matching the query, for omnibox suggestions.</summary>
    public List<Suggestion> Suggest(string q, int limit) => db.Query(
        @"SELECT url, MAX(title), COUNT(*) AS n, MAX(visited) AS last FROM history
          WHERE url LIKE $q ESCAPE '\' OR title LIKE $q ESCAPE '\'
          GROUP BY url ORDER BY n DESC, last DESC LIMIT $n",
        r => new Suggestion(r.GetString(0), r.GetString(1), false), ("$q", HalcyonDatabase.Like(q)), ("$n", limit));

    public List<Suggestion> TopSites(int limit) => db.Query(
        @"SELECT url, MAX(title), COUNT(*) AS n FROM history
          WHERE url NOT LIKE 'https://halcyon.local/%'
          GROUP BY url ORDER BY n DESC, MAX(visited) DESC LIMIT $n",
        r => new Suggestion(r.GetString(0), r.GetString(1), false), ("$n", limit));

    public void Delete(long id) => db.Exec("DELETE FROM history WHERE id=$id", ("$id", id));
    public void Clear() => db.Exec("DELETE FROM history");
    public long Count() => db.Scalar("SELECT COUNT(*) FROM history");

    /// <summary>Everything, newest first (for exporting).</summary>
    public List<HistoryEntry> All() => db.Query("SELECT id,url,title,visited FROM history ORDER BY visited DESC",
        r => new HistoryEntry(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3)));

    /// <summary>Adds visits from another browser; ones already here (same address, same time) are skipped. Returns how many were new.</summary>
    public int Import(IEnumerable<(string Url, string Title, long Visited)> visits) => db.InTransaction(() =>
    {
        var n = 0;
        foreach (var (url, title, visited) in visits)
            if (BookmarkNode.IsWebAddress(url))
                n += db.Exec("""
                    INSERT INTO history(url,title,visited) SELECT $u,$t,$v
                    WHERE NOT EXISTS (SELECT 1 FROM history WHERE url=$u AND visited=$v)
                    """, ("$u", url), ("$t", title ?? ""), ("$v", visited));
        return n;
    });
}

public sealed class DownloadRepo(HalcyonDatabase db)
{
    public long Add(string url, string path, long total) =>
        db.Exec("INSERT INTO downloads(url,path,total,state,started) VALUES($u,$p,$t,'InProgress',$s)",
            ("$u", url), ("$p", path), ("$t", total), ("$s", HalcyonDatabase.Now)) > 0
            ? db.Scalar("SELECT last_insert_rowid()") : 0;

    public void Update(long id, string state, long total) =>
        db.Exec("UPDATE downloads SET state=$s, total=$t WHERE id=$id", ("$s", state), ("$t", total), ("$id", id));

    public List<DownloadRecord> All(int limit = 100) => db.Query(
        "SELECT id,url,path,total,state,started FROM downloads ORDER BY started DESC LIMIT $n",
        r => new DownloadRecord(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetString(4), r.GetInt64(5)),
        ("$n", limit));

    public void Delete(long id) => db.Exec("DELETE FROM downloads WHERE id=$id", ("$id", id));
    public void ClearFinished() => db.Exec("DELETE FROM downloads WHERE state<>'InProgress'");
    public void Clear() => db.Exec("DELETE FROM downloads");
}
