using Microsoft.Data.Sqlite;
using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class MigrationTests
{
    [Fact]
    public void MovesTheSurfFolderAndRewritesInternalUrls()
    {
        var temp = Path.Combine(Path.GetTempPath(), "halcyon-migrate-" + Guid.NewGuid().ToString("N"));
        var legacy = Path.Combine(temp, "Surf");
        Directory.CreateDirectory(Path.Combine(legacy, "WebView"));
        File.WriteAllText(Path.Combine(legacy, "WebView", "cookie"), "kept");
        File.WriteAllText(Path.Combine(legacy, "session.json"),
            """{"Tabs":[{"Url":"https://surf.local/settings.html","History":[{"Url":"https://surf.local/newtab.html"},{"Url":"https://surf.local/settings.html"}]}]}""");
        File.WriteAllText(Path.Combine(legacy, "settings.json"), """{"HomePage":"surf://newtab"}""");
        using (var db = new SurfLikeDb(Path.Combine(legacy, "surf.db"))) { }

        var oldRoot = AppPaths.Root;
        try
        {
            AppPaths.Root = Path.Combine(temp, "Halcyon");
            Assert.True(AppPaths.MigrateFromSurf(legacy));

            Assert.False(Directory.Exists(legacy));
            Assert.Equal("kept", File.ReadAllText(Path.Combine(AppPaths.WebData, "cookie")));
            var session = File.ReadAllText(AppPaths.SessionFile);
            Assert.DoesNotContain("surf.local", session);
            Assert.Equal(3, session.Split("https://halcyon.local/").Length - 1);
            Assert.Contains("halcyon://newtab", File.ReadAllText(AppPaths.SettingsFile));
            Assert.False(File.Exists(Path.Combine(AppPaths.Root, "surf.db")));
            using (var db = new HalcyonDatabase(AppPaths.Database))
                Assert.Equal("https://halcyon.local/history.html", db.History.Recent().Single().Url);

            Assert.False(AppPaths.MigrateFromSurf(legacy)); // only once
        }
        finally
        {
            AppPaths.Root = oldRoot;
            SqliteConnection.ClearAllPools();
            Directory.Delete(temp, recursive: true);
        }
    }

    /// <summary>A database as Surf left it: one history row pointing at an internal page.</summary>
    private sealed class SurfLikeDb : IDisposable
    {
        private readonly HalcyonDatabase _db;
        public SurfLikeDb(string path)
        {
            _db = new HalcyonDatabase(path);
            _db.History.AddVisit("https://surf.local/history.html", "History");
        }
        public void Dispose() { _db.Dispose(); SqliteConnection.ClearAllPools(); }
    }
}
