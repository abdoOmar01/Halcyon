using Microsoft.Data.Sqlite;
using Halcyon.Core;

namespace Halcyon.Core.Tests;

/// <summary>Halcyon's pages on their own halcyon: scheme, and moving old https://halcyon.local addresses over.</summary>
public class InternalSchemeTests
{
    [Theory]
    [InlineData("https://halcyon.local/settings.html", "halcyon://settings/")]
    [InlineData("https://halcyon.local/settings.html#data", "halcyon://settings/#data")]
    [InlineData("https://halcyon.local/history.html?q=x#y", "halcyon://history/?q=x#y")]
    [InlineData("https://halcyon.local/reader.html?url=https%3A%2F%2Fa.test", "halcyon://reader/?url=https%3A%2F%2Fa.test")]
    [InlineData("https://HALCYON.local/Passwords.html", "halcyon://passwords/")]
    [InlineData("https://halcyon.local/aero.css", "https://halcyon.local/aero.css")]       // not a page
    [InlineData("https://halcyon.local/evil.html", "https://halcyon.local/evil.html")]     // not one of ours
    [InlineData("https://example.com/settings.html", "https://example.com/settings.html")]
    public void OldAddressesMoveToTheScheme(string old, string now) => Assert.Equal(now, InternalPages.FromLegacy(old));

    [Theory]
    [InlineData("halcyon://evil/", null)]
    [InlineData("halcyon://settings", "settings")]
    [InlineData("HALCYON://Settings/#data", "settings")]
    [InlineData("halcyon://settings/passwords.html", null)]
    [InlineData("https://settings/", null)]
    public void PageNames(string url, string? name) => Assert.Equal(name, InternalPages.PageName(url));

    [Fact]
    public void TypingAnOldAddressOpensThePage() =>
        Assert.Equal("halcyon://settings/#data", Omnibox.Resolve("https://halcyon.local/settings.html#data"));

    [Fact]
    public void SectionsSurviveTheRoundTrip()
    {
        Assert.True(InternalPages.TryMap("halcyon://settings#data", out var url));
        Assert.Equal("halcyon://settings#data", Omnibox.Display(url));
    }

    [Fact]
    public void RewritesSessionsHistoryAndBookmarks()
    {
        var temp = Path.Combine(Path.GetTempPath(), "halcyon-scheme-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var session = Path.Combine(temp, "session.json");
        // As System.Text.Json writes it: & escaped as \u0026.
        File.WriteAllText(session, """
            {"Tabs":[{"Url":"https://halcyon.local/settings.html#data",
              "History":[{"Url":"https://halcyon.local/newtab.html"},{"Url":"https://halcyon.local/history.html?q=a\u0026b"},
                         {"Url":"https://example.com/"}]}]}
            """);
        try
        {
            using (var db = new HalcyonDatabase(Path.Combine(temp, "halcyon.db")))
            {
                db.History.AddVisit("https://halcyon.local/bookmarks.html", "Bookmarks");
                db.History.AddVisit("https://example.com/", "Example");
                db.Bookmarks.Add("https://halcyon.local/passwords.html", "Passwords");

                InternalUrlMigration.Run(db, session);

                Assert.Equal(["halcyon://bookmarks/", "https://example.com/"], db.History.Recent().Select(h => h.Url).Order());
                Assert.Equal("halcyon://passwords/", db.Bookmarks.Find("halcyon://passwords/")?.Url);
            }
            var text = File.ReadAllText(session);
            Assert.DoesNotContain("halcyon.local", text);
            Assert.Contains("\"halcyon://settings/#data\"", text);
            Assert.Contains("\"halcyon://newtab/\"", text);
            Assert.Contains(@"""halcyon://history/?q=a\u0026b""", text);
            Assert.Contains("\"https://example.com/\"", text);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(temp, recursive: true);
        }
    }

    [Theory]
    [InlineData("javascript:alert(1)", true)]
    [InlineData("  JavaScript:alert(1)", true)]
    [InlineData("java\nscript\t:alert(1)", true)]
    [InlineData("\u0001javascript:alert(1)", true)]
    [InlineData("https://example.com/javascript:x", false)]
    [InlineData("halcyon://passwords", false)]
    public void KnowsScriptAddresses(string url, bool script) => Assert.Equal(script, InternalPages.IsScript(url));
}
