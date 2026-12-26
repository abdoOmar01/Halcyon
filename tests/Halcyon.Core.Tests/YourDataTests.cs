using System.IO.Compression;
using System.Text;
using Halcyon.Core;
using Microsoft.Data.Sqlite;

namespace Halcyon.Core.Tests;

/// <summary>Bookmark folders, bookmark files, importing from other browsers, exports and backups.</summary>
public sealed class YourDataTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "halcyon-data-tests-" + Guid.NewGuid().ToString("N"));

    public YourDataTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ---- Folders ----------------------------------------------------------------------------------

    [Fact]
    public void FoldersHoldBookmarksAndTheBarShowsTheTopLevel()
    {
        using var db = new HalcyonDatabase(":memory:");
        var a = db.Bookmarks.Add("https://a.example/", "A");
        var news = db.Bookmarks.AddFolder("News");
        var b = db.Bookmarks.Add("https://b.example/", "B", news);
        var deep = db.Bookmarks.AddFolder("Deep", news);
        db.Bookmarks.Add("https://c.example/", "C", deep);

        Assert.Equal([a, news], db.Bookmarks.Children(null).Select(x => x.Id));
        Assert.Equal([b, deep], db.Bookmarks.Children(news).Select(x => x.Id));
        Assert.True(db.Bookmarks.Get(news)!.IsFolder);
        Assert.Equal(news, db.Bookmarks.Get(b)!.ParentId);
        Assert.Equal(2, db.Bookmarks.CountInside(news));
        Assert.Equal(3, db.Bookmarks.Links().Count);
        Assert.DoesNotContain(db.Bookmarks.Search("e", 10), s => s.Url == ""); // folders aren't suggestions
        Assert.Throws<ArgumentException>(() => db.Bookmarks.Add("https://x.example/", "X", a)); // a bookmark isn't a folder
    }

    [Fact]
    public void RemovingAFolderRemovesWhatsInIt()
    {
        using var db = new HalcyonDatabase(":memory:");
        var keep = db.Bookmarks.Add("https://keep.example/", "Keep");
        var f = db.Bookmarks.AddFolder("F");
        var sub = db.Bookmarks.AddFolder("Sub", f);
        db.Bookmarks.Add("https://in.example/", "In", f);
        db.Bookmarks.Add("https://deeper.example/", "Deeper", sub);
        db.Bookmarks.Remove(f);
        Assert.Equal([keep], db.Bookmarks.All().Select(x => x.Id));
    }

    [Fact]
    public void MovingReordersAndRefusesToPutAFolderInsideItself()
    {
        using var db = new HalcyonDatabase(":memory:");
        var a = db.Bookmarks.Add("https://a.example/", "A");
        var b = db.Bookmarks.Add("https://b.example/", "B");
        var c = db.Bookmarks.Add("https://c.example/", "C");
        Assert.True(db.Bookmarks.Move(c, null, a));
        Assert.Equal([c, a, b], db.Bookmarks.Children(null).Select(x => x.Id));

        var f = db.Bookmarks.AddFolder("F");
        var g = db.Bookmarks.AddFolder("G", f);
        Assert.True(db.Bookmarks.Move(a, g));
        Assert.Equal([a], db.Bookmarks.Children(g).Select(x => x.Id));
        Assert.False(db.Bookmarks.Move(f, g)); // into its own subfolder
        Assert.False(db.Bookmarks.Move(f, f));
        Assert.Null(db.Bookmarks.Get(f)!.ParentId);
        Assert.True(db.Bookmarks.Move(g, null)); // back out to the bar, at the end
        Assert.Equal(g, db.Bookmarks.Children(null).Last().Id);
    }

    [Fact]
    public void OlderDatabasesGetFolderSupportAndKeepTheirBookmarks()
    {
        var path = Path.Combine(_dir, "old.db");
        using (var c = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE bookmarks(id INTEGER PRIMARY KEY, url TEXT NOT NULL, title TEXT NOT NULL DEFAULT '',
                    position INTEGER NOT NULL DEFAULT 0, created INTEGER NOT NULL);
                INSERT INTO bookmarks(url,title,position,created) VALUES('https://old.example/','Old',1,1);
                """;
            cmd.ExecuteNonQuery();
        }
        using var db = new HalcyonDatabase(path);
        var old = Assert.Single(db.Bookmarks.Children(null));
        Assert.Equal("Old", old.Title);
        Assert.False(old.IsFolder);
        var f = db.Bookmarks.AddFolder("New");
        Assert.True(db.Bookmarks.Move(old.Id, f));
    }

    [Fact]
    public void UpdatingABookmarkOnlyAcceptsWebAddresses()
    {
        using var db = new HalcyonDatabase(":memory:");
        var a = db.Bookmarks.Add("https://a.example/", "A");
        db.Bookmarks.Update(a, "Renamed", "https://b.example/");
        Assert.Equal(("Renamed", "https://b.example/"), (db.Bookmarks.Get(a)!.Title, db.Bookmarks.Get(a)!.Url));
        Assert.Throws<ArgumentException>(() => db.Bookmarks.Update(a, "Evil", "javascript:alert(1)"));
    }

    // ---- Bookmark files -----------------------------------------------------------------------------

    [Fact]
    public void ExportThenImportKeepsFoldersNamesAndDates()
    {
        using var db = new HalcyonDatabase(":memory:");
        db.Bookmarks.Add("https://a.example/?x=1&y=2", "A & \"quotes\" <b>");
        var f = db.Bookmarks.AddFolder("Ünïcode folder");
        db.Bookmarks.Add("https://b.example/", "B", f);
        db.Bookmarks.AddFolder("Empty");

        var html = BookmarkHtml.Write(db.Bookmarks.Tree());
        Assert.StartsWith("<!DOCTYPE NETSCAPE-Bookmark-file-1>", html);
        Assert.Contains("PERSONAL_TOOLBAR_FOLDER=\"true\"", html);

        var (root, skipped) = BookmarkHtml.Parse(html);
        Assert.Equal(0, skipped);
        var bar = Assert.Single(root.Children);
        Assert.True(bar.IsToolbar);
        var hoisted = root.HoistToolbar();
        Assert.Equal(["A & \"quotes\" <b>", "Ünïcode folder", "Empty"], hoisted.Children.Select(c => c.Title));
        Assert.Equal("https://a.example/?x=1&y=2", hoisted.Children[0].Url);
        Assert.True(hoisted.Children[0].Added > 0);

        using var other = new HalcyonDatabase(":memory:");
        Assert.Equal(2, other.Bookmarks.Import(hoisted, "Imported bookmarks"));
        var folder = Assert.Single(other.Bookmarks.Children(null));
        Assert.Equal("Imported bookmarks", folder.Title);
        Assert.Equal(["A & \"quotes\" <b>", "Ünïcode folder"], other.Bookmarks.Children(folder.Id).Select(x => x.Title)); // empty folders aren't brought over
    }

    [Fact]
    public void ReadsOtherBrowsersBookmarkFilesAndLeavesOutScripts()
    {
        const string firefox = """
            <!DOCTYPE NETSCAPE-Bookmark-file-1>
            <meta http-equiv="Content-Type" content="text/html; charset=UTF-8">
            <h1>Bookmarks Menu</h1>
            <dl><p>
                <dt><h3 add_date="1700000000" personal_toolbar_folder="true">Bookmarks Toolbar</h3>
                <dl><p>
                    <dt><a href="https://toolbar.example/" add_date="1700000001" icon="data:image/png;base64,xx">On the toolbar</a>
                    <dt><a href="javascript:alert(document.cookie)">Bookmarklet</a>
                </dl><p>
                <dt><h3>Reading</h3>
                <dl><p>
                    <dt><a href='https://read.example/'>Single quotes</a>
                    <dd>A description, ignored
                    <dt><a href="place:sort=8">Recent tags</a>
                </dl><p>
                <dt><a href="https://loose.example/">Loose</a>
            </dl>
            """;
        var (root, skipped) = BookmarkHtml.Parse(firefox);
        Assert.Equal(2, skipped);
        var top = root.HoistToolbar();
        Assert.Equal(["On the toolbar", "Reading", "Loose"], top.Children.Select(c => c.Title));
        Assert.Equal(1_700_000_001_000, top.Children[0].Added);
        Assert.Equal("https://read.example/", Assert.Single(top.Children[1].Children).Url);
        Assert.Equal(3, top.CountLinks());
    }

    [Fact]
    public void ImportingAgainMakesANumberedFolder()
    {
        using var db = new HalcyonDatabase(":memory:");
        var tree = BookmarkNode.Folder("x");
        tree.Children.Add(BookmarkNode.Link("A", "https://a.example/"));
        db.Bookmarks.Import(tree, "Imported from Firefox");
        db.Bookmarks.Import(tree, "Imported from Firefox");
        db.Bookmarks.Import(tree, "Imported from Firefox");
        Assert.Equal(["Imported from Firefox", "Imported from Firefox (2)", "Imported from Firefox (3)"], db.Bookmarks.Children(null).Select(b => b.Title));
    }

    [Fact]
    public void ImportingNothingAddsNoFolder()
    {
        using var db = new HalcyonDatabase(":memory:");
        var (root, _) = BookmarkHtml.Parse("<dl><dt><a href=\"javascript:x\">x</a></dl>");
        Assert.Equal(0, db.Bookmarks.Import(root, "Imported"));
        Assert.Empty(db.Bookmarks.All());
    }

    // ---- Other browsers -------------------------------------------------------------------------------

    [Fact]
    public void ReadsChromiumBookmarks()
    {
        const string json = """
            {"roots": {
              "bookmark_bar": {"children": [
                {"type": "url", "name": "Bar link", "url": "https://bar.example/", "date_added": "13350000000000000"},
                {"type": "folder", "name": "Work", "children": [
                  {"type": "url", "name": "", "url": "https://work.example/"},
                  {"type": "url", "name": "Script", "url": "javascript:void(0)"}]}]},
              "other": {"name": "Other bookmarks", "children": [{"type": "url", "name": "Other", "url": "https://other.example/"}]},
              "synced": {"name": "Mobile bookmarks", "children": []}}}
            """;
        var root = BrowserImport.ReadChromiumBookmarks(json);
        Assert.Equal(["Bar link", "Work", "Other bookmarks"], root.Children.Select(c => c.Title));
        Assert.Equal("https://work.example/", Assert.Single(root.Children[1].Children).Title); // no name: the address
        // Chromium counts microseconds from 1601, as Windows' FILETIME does (in 100 ns steps).
        Assert.Equal(DateTimeOffset.FromFileTime(13350000000000000 * 10).ToUnixTimeMilliseconds(), root.Children[0].Added);
    }

    [Fact]
    public void ReadsChromiumHistory()
    {
        var path = Path.Combine(_dir, "History");
        Sql(path, """
            CREATE TABLE urls(id INTEGER PRIMARY KEY, url TEXT, title TEXT, visit_count INTEGER, last_visit_time INTEGER, hidden INTEGER);
            INSERT INTO urls VALUES(1,'https://new.example/','New',1,13350000000000000,0);
            INSERT INTO urls VALUES(2,'https://old.example/','Old',1,13340000000000000,0);
            INSERT INTO urls VALUES(3,'https://hidden.example/','Hidden',1,13360000000000000,1);
            INSERT INTO urls VALUES(4,'chrome://settings/','Settings',1,13355000000000000,0);
            """);
        var h = BrowserImport.ReadChromiumHistory(path);
        Assert.Equal(["https://new.example/", "https://old.example/"], h.Select(x => x.Url));
        Assert.Equal(BrowserImport.FromWebKit(13350000000000000), h[0].Visited);

        using var db = new HalcyonDatabase(":memory:");
        Assert.Equal(2, db.History.Import(h));
        Assert.Equal(0, db.History.Import(h)); // a second import adds nothing
    }

    [Fact]
    public void ReadsFirefoxBookmarksAndHistory()
    {
        var path = Path.Combine(_dir, "places.sqlite");
        Sql(path, """
            CREATE TABLE moz_places(id INTEGER PRIMARY KEY, url TEXT, title TEXT, last_visit_date INTEGER, hidden INTEGER DEFAULT 0);
            CREATE TABLE moz_bookmarks(id INTEGER PRIMARY KEY, type INTEGER, fk INTEGER, parent INTEGER, position INTEGER,
                title TEXT, dateAdded INTEGER, guid TEXT);
            INSERT INTO moz_places VALUES(1,'https://tool.example/','Tool',1700000000000000,0);
            INSERT INTO moz_places VALUES(2,'https://menu.example/','Menu',NULL,0);
            INSERT INTO moz_places VALUES(3,'place:tag=x',NULL,NULL,0);
            INSERT INTO moz_bookmarks VALUES(1,2,NULL,0,0,'','0','root________');
            INSERT INTO moz_bookmarks VALUES(2,2,NULL,1,0,'menu','0','menu________');
            INSERT INTO moz_bookmarks VALUES(3,2,NULL,1,1,'toolbar','0','toolbar_____');
            INSERT INTO moz_bookmarks VALUES(4,2,NULL,1,2,'tags','0','tags________');
            INSERT INTO moz_bookmarks VALUES(5,2,NULL,1,3,'unfiled','0','unfiled_____');
            INSERT INTO moz_bookmarks VALUES(10,1,1,3,0,'Tool',1700000000000000,'a');
            INSERT INTO moz_bookmarks VALUES(11,3,NULL,3,1,NULL,0,'sep');
            INSERT INTO moz_bookmarks VALUES(12,2,NULL,2,0,'Menu folder',0,'b');
            INSERT INTO moz_bookmarks VALUES(13,1,2,12,0,'Menu',0,'c');
            INSERT INTO moz_bookmarks VALUES(14,2,NULL,4,0,'a-tag',0,'d');
            INSERT INTO moz_bookmarks VALUES(15,1,1,14,0,'Tagged',0,'e');
            INSERT INTO moz_bookmarks VALUES(16,1,3,5,0,'Query',0,'f');
            """);
        var root = BrowserImport.ReadFirefoxBookmarks(path);
        Assert.Equal(["Tool", "Bookmarks menu"], root.Children.Select(c => c.Title)); // tags, separators, queries left out
        Assert.Equal(1_700_000_000_000, root.Children[0].Added);
        Assert.Equal("https://menu.example/", root.Children[1].Children.Single().Children.Single().Url);

        var h = BrowserImport.ReadFirefoxHistory(path);
        Assert.Equal(("https://tool.example/", 1_700_000_000_000L), (Assert.Single(h).Url, h[0].Visited));
    }

    [Fact]
    public void FindsOtherBrowsersProfiles()
    {
        var local = Path.Combine(_dir, "Local");
        var roaming = Path.Combine(_dir, "Roaming");
        var chrome = Path.Combine(local, @"Google\Chrome\User Data");
        Directory.CreateDirectory(Path.Combine(chrome, "Default"));
        Directory.CreateDirectory(Path.Combine(chrome, "Profile 2"));
        Directory.CreateDirectory(Path.Combine(chrome, "System Profile"));
        File.WriteAllText(Path.Combine(chrome, @"Default\Bookmarks"), "{}");
        File.WriteAllText(Path.Combine(chrome, @"Profile 2\History"), "");
        File.WriteAllText(Path.Combine(chrome, "Local State"), """{"profile":{"info_cache":{"Default":{"name":"Personal"},"Profile 2":{"name":"Work"}}}}""");
        var edge = Path.Combine(local, @"Microsoft\Edge\User Data\Default");
        Directory.CreateDirectory(edge);
        File.WriteAllText(Path.Combine(edge, "Bookmarks"), "{}");
        Directory.CreateDirectory(Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data\Default")); // nothing in it
        var ff = Path.Combine(roaming, @"Mozilla\Firefox");
        Directory.CreateDirectory(Path.Combine(ff, @"Profiles\abc.default-release"));
        File.WriteAllText(Path.Combine(ff, @"Profiles\abc.default-release\places.sqlite"), "");
        File.WriteAllText(Path.Combine(ff, "profiles.ini"), "[General]\nStartWithLastProfile=1\n\n[Profile0]\nName=default-release\nIsRelative=1\nPath=Profiles/abc.default-release\n\n[Profile1]\nName=gone\nIsRelative=1\nPath=Profiles/missing\n");

        var found = BrowserImport.Detect(local, roaming);
        Assert.Equal(["Google Chrome (Personal)", "Google Chrome (Work)", "Microsoft Edge", "Firefox"], found.Select(p => p.DisplayName));
        Assert.True(found[0].HasBookmarks);
        Assert.False(found[0].HasHistory);
        Assert.Equal(BrowserFamily.Firefox, found[3].Family);
    }

    [Fact]
    public void CopiesADatabaseTheBrowserHasOpen()
    {
        var path = Path.Combine(_dir, "open.db");
        Sql(path, "CREATE TABLE t(x); INSERT INTO t VALUES(1);");
        using var holder = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        var copy = BrowserImport.CopyDatabase(path, Path.Combine(_dir, "copy"));
        Assert.Equal(File.ReadAllBytes(copy), ReadShared(path));
    }

    // ---- Exports and backups ----------------------------------------------------------------------------

    [Fact]
    public void HistoryCsvDefusesFormulasInPageTitles()
    {
        var csv = DataExport.HistoryCsv([
            new HistoryEntry(1, "https://a.example/", "=HYPERLINK(\"http://evil\",\"click\")", 0),
            new HistoryEntry(2, "https://b.example/", "Plain, with comma", 0),
        ]);
        var lines = csv.Split("\r\n");
        Assert.Equal("visited,title,url", lines[0]);
        Assert.Contains(",\"'=HYPERLINK(\"\"http://evil\"\",\"\"click\"\")\",", lines[1]);
        Assert.Contains(",\"Plain, with comma\",https://b.example/", lines[2]);
    }

    [Fact]
    public void BackupRestoresTheDataAndKeepsWhatItReplaced()
    {
        var root = Path.Combine(_dir, "root");
        Directory.CreateDirectory(root);
        using (var db = new HalcyonDatabase(Path.Combine(root, "halcyon.db")))
        {
            db.Bookmarks.Add("https://saved.example/", "Saved");
            db.SnapshotTo(Path.Combine(_dir, "snap.db"));
        }
        File.WriteAllText(Path.Combine(root, "settings.json"), """{"Theme":"Aqua"}""");
        File.WriteAllText(Path.Combine(root, "vault.hcv"), "vault-v1");
        var zip = Path.Combine(_dir, "my" + Backup.Extension);
        var made = Backup.Create(zip, new Dictionary<string, string>
        {
            ["halcyon.db"] = Path.Combine(_dir, "snap.db"),
            ["settings.json"] = Path.Combine(root, "settings.json"),
            ["vault.hcv"] = Path.Combine(root, "vault.hcv"),
            ["session.json"] = Path.Combine(root, "no-such-file.json"),
        }, "0.1.0");
        Assert.Equal(["settings.json", "halcyon.db", "vault.hcv"], made.Files);
        Assert.Equal(made.Files, Backup.Inspect(zip).Files);

        // Things change after the backup...
        SqliteConnection.ClearAllPools();
        File.Delete(Path.Combine(root, "halcyon.db"));
        using (var db = new HalcyonDatabase(Path.Combine(root, "halcyon.db"))) db.Bookmarks.Add("https://later.example/", "Later");
        SqliteConnection.ClearAllPools();
        File.WriteAllText(Path.Combine(root, "settings.json"), """{"Theme":"Night"}""");
        File.WriteAllText(Path.Combine(root, "session.json"), "[]");

        // ...then the backup is restored.
        Backup.Stage(zip, root);
        Assert.True(Backup.ApplyPending(root));
        Assert.False(Directory.Exists(Backup.PendingDir(root)));
        using (var db = new HalcyonDatabase(Path.Combine(root, "halcyon.db")))
            Assert.Equal(["https://saved.example/"], db.Bookmarks.Links().Select(b => b.Url));
        Assert.Contains("Aqua", File.ReadAllText(Path.Combine(root, "settings.json")));
        Assert.Equal("[]", File.ReadAllText(Path.Combine(root, "session.json"))); // not in the backup: left alone
        Assert.Contains("Night", File.ReadAllText(Path.Combine(Backup.KeptDir(root), "settings.json")));
        Assert.False(Backup.ApplyPending(root)); // nothing waiting any more
    }

    [Fact]
    public void RestoreRejectsFilesThatArentBackupsAndIgnoresStrangeEntries()
    {
        var root = Path.Combine(_dir, "root2");
        Directory.CreateDirectory(root);
        var notZip = Path.Combine(_dir, "photo.halcyon-backup");
        File.WriteAllText(notZip, "not a zip");
        Assert.Throws<InvalidDataException>(() => Backup.Inspect(notZip));
        Assert.Throws<InvalidDataException>(() => Backup.Stage(notZip, root));
        Assert.False(Directory.Exists(Backup.PendingDir(root)));

        // A crafted backup naming a file outside the data folder.
        var evil = Path.Combine(_dir, "evil.halcyon-backup");
        using (var z = ZipFile.Open(evil, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("manifest.json").Open()))
                w.Write("""{"app":"Halcyon","format":1,"created":"2026-01-01T00:00:00Z","version":"x","files":["../../evil.txt","settings.json"]}""");
            using (var w = new StreamWriter(z.CreateEntry("../../evil.txt").Open())) w.Write("x");
            using (var w = new StreamWriter(z.CreateEntry("settings.json").Open())) w.Write("{}");
        }
        var m = Backup.Stage(evil, root);
        Assert.Equal(["settings.json"], m.Files);
        Assert.True(Backup.ApplyPending(root));
        Assert.False(File.Exists(Path.Combine(_dir, "evil.txt")));
        Assert.Equal(["settings.json"], Directory.GetFiles(root).Select(Path.GetFileName));

        // A damaged database is caught before anything is replaced.
        var bad = Path.Combine(_dir, "bad.halcyon-backup");
        File.WriteAllText(Path.Combine(_dir, "bad.db"), "garbage, not sqlite");
        Backup.Create(bad, new Dictionary<string, string> { ["halcyon.db"] = Path.Combine(_dir, "bad.db") }, "x");
        Assert.Throws<InvalidDataException>(() => Backup.Stage(bad, root));
    }

    [Fact]
    public void AnUnfinishedUnpackIsIgnored()
    {
        var root = Path.Combine(_dir, "root3");
        Directory.CreateDirectory(Backup.PendingDir(root));
        File.WriteAllText(Path.Combine(Backup.PendingDir(root), "settings.json"), "{}"); // no manifest: interrupted
        File.WriteAllText(Path.Combine(root, "settings.json"), "mine");
        Assert.False(Backup.ApplyPending(root));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(root, "settings.json")));
    }

    [Theory]
    [InlineData(false)] // Halcyon is used, then the restore carries on...
    [InlineData(true)]  // ...or a restore is picked again (which then works after a first try with a bad file)
    public void AfterARestoreWasCutOffNothingKeptIsLost(bool pickedAgain)
    {
        var root = Path.Combine(_dir, "root5");
        Directory.CreateDirectory(root);
        string[] names = ["settings.json", "halcyon.db", "vault.hcv"];
        string At(string n) => Path.Combine(root, n);
        string Kept(string n) => File.ReadAllText(Path.Combine(Backup.KeptDir(root), n));
        void Write(string who) { foreach (var n in names) File.WriteAllText(At(n), n == "halcyon.db" ? "SQLite format 3\0" + who : $"\"{who}\""); }
        Write("backup");
        var zip = Path.Combine(_dir, "used" + Backup.Extension);
        Backup.Create(zip, names.ToDictionary(n => n, At), "x");
        Write("mine");
        File.WriteAllText(At("halcyon.db-wal"), "my log");

        // It stops at the vault, which something has open; the settings and database are swapped already.
        Backup.Stage(zip, root);
        using (new FileStream(At("vault.hcv"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => Backup.ApplyPending(root));
        File.WriteAllText(At("vault.hcv"), "\"mine, newer\"");
        File.WriteAllText(At("settings.json"), "\"used since\"");

        if (pickedAgain)
        {
            var bad = Path.Combine(_dir, "bad" + Backup.Extension);
            File.WriteAllText(bad, "not a zip");
            Assert.Throws<InvalidDataException>(() => Backup.Stage(bad, root));
            Assert.False(Backup.ApplyPending(root));
            Backup.Stage(zip, root);
        }
        Assert.True(Backup.ApplyPending(root));

        Assert.Equal("\"mine\"", Kept("settings.json"));
        Assert.EndsWith("mine", Kept("halcyon.db"));
        Assert.Equal("my log", Kept("halcyon.db-wal"));
        Assert.Equal("\"mine, newer\"", Kept("vault.hcv"));
        if (pickedAgain) Assert.Equal("\"used since\"", Kept("settings.json.2"));
        Assert.Equal("\"backup\"", File.ReadAllText(At("vault.hcv")));
        Assert.False(File.Exists(At("halcyon.db-wal")));

        // Finished, so the next restore starts with an empty folder again.
        Backup.Stage(zip, root);
        Assert.True(Backup.ApplyPending(root));
        Assert.Equal(pickedAgain ? "\"backup\"" : "\"used since\"", Kept("settings.json")); // what the last restore replaced
        Assert.False(File.Exists(Path.Combine(Backup.KeptDir(root), "settings.json.2")));
        Assert.False(File.Exists(Path.Combine(Backup.KeptDir(root), "unfinished")));
    }

    [Theory]
    [InlineData("settings.json", false)] // stopped before the first file...
    [InlineData("settings.json", true)]  // ...with the first file moved away and nothing in its place yet...
    [InlineData("vault.hcv", false)]     // ...between the two files...
    [InlineData("vault.hcv", true)]      // ...with the vault moved away
    public void ARestoreThatWasCutOffCarriesOnAndKeepsWhatWasThere(string stoppedAt, bool movedAway)
    {
        var root = Path.Combine(_dir, "root4");
        Directory.CreateDirectory(root);
        string[] names = ["settings.json", "vault.hcv"];
        foreach (var n in names) File.WriteAllText(Path.Combine(root, n), "\"backup\"");
        var zip = Path.Combine(_dir, "cut" + Backup.Extension);
        Backup.Create(zip, names.ToDictionary(n => n, n => Path.Combine(root, n)), "x");
        foreach (var n in names) File.WriteAllText(Path.Combine(root, n), "\"mine\"");
        Directory.CreateDirectory(Backup.KeptDir(root));
        File.WriteAllText(Path.Combine(Backup.KeptDir(root), "session.json"), "from an earlier restore");

        // Something holds one of the files open (the current one, or the backup's), so the restore stops there.
        Backup.Stage(zip, root);
        var stuck = Path.Combine(movedAway ? Backup.PendingDir(root) : root, stoppedAt);
        using (new FileStream(stuck, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => Backup.ApplyPending(root));

        Assert.True(Backup.ApplyPending(root));
        foreach (var n in names)
        {
            Assert.Equal("\"backup\"", File.ReadAllText(Path.Combine(root, n)));
            Assert.Equal("\"mine\"", File.ReadAllText(Path.Combine(Backup.KeptDir(root), n)));
        }
        Assert.False(File.Exists(Path.Combine(Backup.KeptDir(root), "session.json")));
        Assert.False(Directory.Exists(Backup.PendingDir(root)));
    }

    [Fact]
    public void ABackupThatFailsLeavesNothingBehindAndDoesntStopTheNext()
    {
        var file = Path.Combine(_dir, "settings.json");
        File.WriteAllText(file, "{}");
        var zip = Path.Combine(_dir, "again" + Backup.Extension);
        File.WriteAllText(zip + ".partial", "left by a crash");
        var sources = new Dictionary<string, string> { ["settings.json"] = file };
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => Backup.Create(zip, sources, "x"));
        Assert.False(File.Exists(zip + ".partial"));
        Assert.Equal(["settings.json"], Backup.Create(zip, sources, "x").Files);
    }

    private static void Sql(string path, string sql)
    {
        using var c = new SqliteConnection($"Data Source={path};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static byte[] ReadShared(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var m = new MemoryStream();
        f.CopyTo(m);
        return m.ToArray();
    }
}

public class InternalPageSectionTests
{
    [Theory]
    [InlineData("halcyon://settings#data", "halcyon://settings/#data")]
    [InlineData("halcyon://bookmarks#f12", "halcyon://bookmarks/#f12")]
    [InlineData("halcyon://settings#", "halcyon://settings/")]
    public void SectionsOfInternalPagesResolve(string typed, string url)
    {
        Assert.True(InternalPages.TryMap(typed, out var mapped));
        Assert.Equal(url, mapped);
    }

    [Fact]
    public void StrangeSectionsDontResolve() => Assert.False(InternalPages.TryMap("halcyon://settings#<script>", out _));

    [Fact]
    public void TheAddressBarShowsTheSection()
    {
        Assert.True(InternalPages.TryUnmap("halcyon://settings/#data", out var shown));
        Assert.Equal("halcyon://settings#data", shown);
        Assert.True(InternalPages.TryUnmap("halcyon://history/", out shown));
        Assert.Equal("halcyon://history", shown);
        Assert.True(InternalPages.TryUnmap("halcyon://bookmarks/#", out shown));
        Assert.Equal("halcyon://bookmarks", shown); // an empty section isn't shown
    }
}
