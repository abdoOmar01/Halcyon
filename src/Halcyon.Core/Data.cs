using Microsoft.Data.Sqlite;

namespace Halcyon.Core;

public sealed record Bookmark(long Id, string Url, string Title, long Created);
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
                position INTEGER NOT NULL DEFAULT 0, created INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS history(
                id INTEGER PRIMARY KEY, url TEXT NOT NULL, title TEXT NOT NULL DEFAULT '', visited INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_history_visited ON history(visited);
            CREATE INDEX IF NOT EXISTS ix_history_url ON history(url);
            CREATE TABLE IF NOT EXISTS downloads(
                id INTEGER PRIMARY KEY, url TEXT NOT NULL, path TEXT NOT NULL, total INTEGER NOT NULL DEFAULT 0,
                state TEXT NOT NULL, started INTEGER NOT NULL);
            """);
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

    internal static string Like(string q) =>
        "%" + q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    public void Dispose() => _db.Dispose();
}

public sealed class BookmarkRepo(HalcyonDatabase db)
{
    public event Action? Changed;

    public List<Bookmark> All() => db.Query(
        "SELECT id,url,title,created FROM bookmarks ORDER BY position, id",
        r => new Bookmark(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3)));

    public Bookmark? Find(string url) => db.Query(
        "SELECT id,url,title,created FROM bookmarks WHERE url=$u LIMIT 1",
        r => new Bookmark(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3)), ("$u", url)).FirstOrDefault();

    public long Add(string url, string title)
    {
        if (Find(url) is { } existing) return existing.Id;
        var pos = db.Scalar("SELECT COALESCE(MAX(position),0)+1 FROM bookmarks");
        db.Exec("INSERT INTO bookmarks(url,title,position,created) VALUES($u,$t,$p,$c)",
            ("$u", url), ("$t", title), ("$p", pos), ("$c", HalcyonDatabase.Now));
        Changed?.Invoke();
        return db.Scalar("SELECT last_insert_rowid()");
    }

    public void Rename(long id, string title)
    {
        db.Exec("UPDATE bookmarks SET title=$t WHERE id=$id", ("$t", title), ("$id", id));
        Changed?.Invoke();
    }

    public void Remove(long id)
    {
        db.Exec("DELETE FROM bookmarks WHERE id=$id", ("$id", id));
        Changed?.Invoke();
    }

    public List<Suggestion> Search(string q, int limit) => db.Query(
        @"SELECT url,title FROM bookmarks WHERE url LIKE $q ESCAPE '\' OR title LIKE $q ESCAPE '\' ORDER BY position LIMIT $n",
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
