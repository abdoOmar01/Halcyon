using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class OmniboxTests
{
    private const string T = "https://s.test/?q={0}";

    [Theory]
    [InlineData("example.com", "https://example.com")]
    [InlineData("  sub.example.co.uk/path?x=1 ", "https://sub.example.co.uk/path?x=1")]
    [InlineData("https://example.com/a", "https://example.com/a")]
    [InlineData("http://plain.test", "http://plain.test")]
    [InlineData("localhost:5173", "http://localhost:5173")]
    [InlineData("localhost", "http://localhost")]
    [InlineData("192.168.1.1", "http://192.168.1.1")]
    [InlineData("10.0.0.2:8080/admin", "http://10.0.0.2:8080/admin")]
    [InlineData("about:blank", "about:blank")]
    [InlineData("halcyon://history", "halcyon://history/")]
    [InlineData("halcyon://settings/", "halcyon://settings/")]
    [InlineData("surf://settings", "halcyon://settings/")] // the old name still works
    public void Urls(string input, string expected) => Assert.Equal(expected, Omnibox.Resolve(input, T));

    [Theory]
    [InlineData("frutiger aero", "https://s.test/?q=frutiger%20aero")]
    [InlineData("wpf", "https://s.test/?q=wpf")]
    [InlineData("what is 1.5", "https://s.test/?q=what%20is%201.5")]
    [InlineData("c# & .net", "https://s.test/?q=c%23%20%26%20.net")]
    [InlineData("file.txt is here", "https://s.test/?q=file.txt%20is%20here")]
    public void Searches(string input, string expected) => Assert.Equal(expected, Omnibox.Resolve(input, T));

    [Fact]
    public void BlankIsNull() => Assert.Null(Omnibox.Resolve("   ", T));

    [Fact]
    public void WindowsPathBecomesFileUrl() =>
        Assert.Equal("file:///C:/Users/x/a.html", Omnibox.Resolve(@"C:\Users\x\a.html", T));

    [Theory]
    [InlineData("halcyon://newtab/", "")]
    [InlineData("halcyon://history/?q=x", "halcyon://history")]
    [InlineData("https://example.com/", "https://example.com/")]
    [InlineData("halcyon://reader/?url=https%3A%2F%2Fnews.test%2Fa%3Fb%3D1", "https://news.test/a?b=1")]
    [InlineData("halcyon://reader/?url=javascript%3Aalert(1)", "halcyon://reader")]
    public void Display(string url, string expected) => Assert.Equal(expected, Omnibox.Display(url));

    [Theory]
    [InlineData("halcyon://settings/", "settings")]
    [InlineData("halcyon://reader/?url=https%3A%2F%2Fa.test", "reader")]
    [InlineData("halcyon://settings/aero.css", null)]
    [InlineData("halcyon://unknown/", null)]
    [InlineData("https://example.com/settings.html", null)]
    [InlineData(null, null)]
    public void PageName(string? url, string? expected) => Assert.Equal(expected, InternalPages.PageName(url));
}

public class FilterEngineTests
{
    private static FilterEngine Engine(params string[] rules)
    {
        var e = new FilterEngine();
        e.Load(rules);
        return e;
    }

    [Fact]
    public void BlocksDomainAndSubdomains()
    {
        var e = Engine("||ads.example^");
        Assert.True(e.ShouldBlock("https://ads.example/x.js", "news.test"));
        Assert.True(e.ShouldBlock("https://cdn.ads.example/x.js", "news.test"));
        Assert.False(e.ShouldBlock("https://notads.example/x.js", "news.test"));
        Assert.False(e.ShouldBlock("https://example/x.js", "news.test"));
    }

    [Fact]
    public void ExceptionsWin()
    {
        var e = Engine("||tracker.test^", "@@||ok.tracker.test^");
        Assert.True(e.ShouldBlock("https://a.tracker.test/", "x.test"));
        Assert.False(e.ShouldBlock("https://ok.tracker.test/pixel", "x.test"));
    }

    [Fact]
    public void PathPrefixRules()
    {
        var e = Engine("||site.test/ads/");
        Assert.True(e.ShouldBlock("https://site.test/ads/banner.png", "other.test"));
        Assert.False(e.ShouldBlock("https://site.test/news/", "other.test"));
    }

    [Fact]
    public void WildcardInThePath()
    {
        // Real EasyPrivacy rule: blocks one tracking pixel. Truncating it at '*' used to block the whole host
        // (all googleusercontent.com images, incl. Google profile pictures).
        var e = Engine("||googleusercontent.com/*/wf/open?upn=$image", "||cdn.test/a^b|");
        Assert.False(e.ShouldBlock("https://lh3.googleusercontent.com/a/ACg8oc=s128", "www.google.com", RequestType.Image));
        Assert.True(e.ShouldBlock("https://lh3.googleusercontent.com/x/wf/open?upn=1", "www.google.com", RequestType.Image));
        Assert.True(e.ShouldBlock("https://cdn.test/a/b", "x.test"));
        Assert.False(e.ShouldBlock("https://cdn.test/a/bc", "x.test"));
        Assert.False(e.ShouldBlock("https://cdn.test/a-b", "x.test")); // '-' isn't a separator
        Assert.Equal(2, e.NetworkRuleCount);
    }

    [Theory]
    [InlineData("/ads.js", "https://a.test/ads.js?v=1", true)]
    [InlineData("/ads.js", "https://a.test/loads.js", false)]
    [InlineData("/ads.js|", "https://a.test/ads.js?v=1", false)]
    [InlineData("/ads.js|", "https://a.test/x/ads.js", true)]
    [InlineData("&ad_box_", "https://a.test/?x=1&AD_BOX_2=3", true)]
    [InlineData("-banner-*/top^", "https://a.test/big-banner-1/x/top?q", true)]
    [InlineData("-banner-*/top^", "https://a.test/big-banner-1/x/topic", false)]
    [InlineData("/track/view^", "https://a.test/track/view", true)] // the end counts as a separator
    [InlineData("|https://ads.", "https://ads.a.test/", true)]
    [InlineData("|https://ads.", "https://a.test/?u=https://ads.b.test", false)]
    [InlineData("||ads.*/show^", "https://www.ads.b.test/show?1", true)]
    [InlineData("||ads.*/show^", "https://loads.b.test/show?1", false)]
    [InlineData("||ads-", "https://x.ads-one.test/", true)]
    [InlineData("||ads-", "https://a.test/ads-one", false)]
    [InlineData("||a.test:8080^", "https://a.test:8080/x", true)]
    [InlineData("||a.test:8080^", "https://a.test/x", false)]
    [InlineData("||a.test/|", "https://a.test/", true)]
    [InlineData("||a.test/|", "https://a.test/x", false)]
    [InlineData("||a.test^*?ad=", "https://a.test/x/y?ad=1", true)]
    [InlineData("||a.test^", "https://b.test/?u=https://a.test/", false)]
    [InlineData("||a.test^", "https://a.test@b.test/", false)] // a name before the host, not the host
    [InlineData("*/pixel.gif?*&uid=", "https://a.test/pixel.gif?a=1&uid=2", true)]
    public void Patterns(string rule, string url, bool blocked)
    {
        var e = Engine(rule);
        Assert.Equal(1, e.NetworkRuleCount);
        Assert.Equal(blocked, e.ShouldBlock(url, "news.test"));
    }

    [Fact]
    public void PatternsThatWouldMatchNearlyEverythingAreSkipped()
    {
        var e = Engine("*", "||", "|", "^", "/a", "$script", "*$image");
        Assert.Equal((0, 7), (e.NetworkRuleCount, e.SkippedCount));
        Assert.True(Engine("|https://$script,domain=ads.test").ShouldBlock("https://x.test/", "ads.test", RequestType.Script));
    }

    [Fact]
    public void TrailingWildcardAndQueryPrefixes()
    {
        var e = Engine("||site.test/ads/*", "||track.test/p?id=");
        Assert.True(e.ShouldBlock("https://site.test/ads/x.js", "o.test"));
        Assert.False(e.ShouldBlock("https://site.test/news/", "o.test"));
        Assert.True(e.ShouldBlock("https://track.test/p?id=42", "o.test"));   // query is part of the match
        Assert.False(e.ShouldBlock("https://track.test/p?other=1", "o.test"));
    }

    [Fact]
    public void ThirdPartyOnly()
    {
        var e = Engine("||cdn.widgets.test^$third-party");
        Assert.True(e.ShouldBlock("https://cdn.widgets.test/w.js", "blog.test"));
        Assert.False(e.ShouldBlock("https://cdn.widgets.test/w.js", "www.widgets.test"));
    }

    [Fact]
    public void SkipsUnsupportedSyntax()
    {
        var e = Engine("||a.test^$removeparam=x", "||a.test^$script,madeup", "/ad[0-9]+/", "||c.test^$document", "||d.test^$generichide",
            "||e.test^$domain=~shop.*", "||f.test^$domain=shop.*", "! comment", "[Adblock Plus 2.0]");
        Assert.Equal(0, e.NetworkRuleCount);
        Assert.Equal(7, e.SkippedCount);
    }

    [Fact]
    public void OnlyOnTheNamedSites()
    {
        var e = Engine("||ads.test^$domain=news.test|~quiet.news.test");
        Assert.True(e.ShouldBlock("https://ads.test/x", "www.news.test"));
        Assert.False(e.ShouldBlock("https://ads.test/x", "quiet.news.test"));
        Assert.False(e.ShouldBlock("https://ads.test/x", "a.quiet.news.test"));
        Assert.False(e.ShouldBlock("https://ads.test/x", "fakenews.test"));
        Assert.False(e.ShouldBlock("https://ads.test/x", null));
    }

    [Fact]
    public void NotOnTheExcludedSites()
    {
        var e = Engine("||ads.test^$domain=~shop.test|~quiet.test");
        Assert.True(e.ShouldBlock("https://ads.test/x", "news.test"));
        Assert.True(e.ShouldBlock("https://ads.test/x", null));
        Assert.False(e.ShouldBlock("https://ads.test/x", "www.shop.test"));
    }

    [Fact]
    public void ASiteInsideAnExcludedOneCanBeNamedAgain()
    {
        var e = Engine("||ads.test^$domain=news.test|~blog.news.test|x.blog.news.test");
        Assert.False(e.ShouldBlock("https://ads.test/x", "blog.news.test"));
        Assert.True(e.ShouldBlock("https://ads.test/x", "x.blog.news.test"));
    }

    [Fact]
    public void OnlyTheNamedKindsOfRequest()
    {
        var e = Engine("||a.test^$script,xmlhttprequest", "||b.test^$~image", "||c.test^");
        Assert.True(e.ShouldBlock("https://a.test/x", "news.test", RequestType.Script));
        Assert.True(e.ShouldBlock("https://a.test/x", "news.test", RequestType.XHR));
        Assert.False(e.ShouldBlock("https://a.test/x", "news.test", RequestType.Image));
        Assert.False(e.ShouldBlock("https://b.test/x", "news.test", RequestType.Image));
        Assert.True(e.ShouldBlock("https://b.test/x", "news.test", RequestType.Font));
        Assert.True(e.ShouldBlock("https://c.test/x", "news.test", RequestType.Subdocument));
        Assert.False(e.ShouldBlock("https://c.test/x", "news.test", RequestType.Popup)); // only rules that say so
    }

    [Fact]
    public void PopupRulesAreOnlyForPopups()
    {
        var e = Engine("||ads.test^$popup,third-party", "/popunder?$popup", "@@||login.ads.test^$popup");
        Assert.True(e.ShouldBlock("https://ads.test/x", "news.test", RequestType.Popup));
        Assert.False(e.ShouldBlock("https://ads.test/x", "news.test", RequestType.Script));
        Assert.False(e.ShouldBlock("https://login.ads.test/x", "news.test", RequestType.Popup));
        Assert.False(e.ShouldBlock("https://ads.test/x", "www.ads.test", RequestType.Popup));
        Assert.True(e.ShouldBlock("https://a.test/popunder?1", "news.test", RequestType.Popup));
    }

    [Fact]
    public void ExceptionsWithConditions()
    {
        var e = Engine("||video.test/ads/", "@@||video.test/ads/player.js$script,domain=tv.test", "@@||video.test^$~third-party");
        Assert.False(e.ShouldBlock("https://video.test/ads/player.js", "tv.test", RequestType.Script));
        Assert.True(e.ShouldBlock("https://video.test/ads/player.js", "tv.test", RequestType.Image));
        Assert.True(e.ShouldBlock("https://video.test/ads/player.js", "news.test", RequestType.Script));
        Assert.False(e.ShouldBlock("https://cdn.video.test/ads/x.js", "www.video.test", RequestType.Script)); // its own files
        Assert.Equal((1, 2, 0), (e.NetworkRuleCount, e.ExceptionCount, e.SkippedCount));
    }

    [Fact]
    public void HidingTurnedOffForASite()
    {
        var e = Engine("##.ad-banner", "news.test,plain.test##.sponsored", "@@||news.test^$generichide", "@@||plain.test^$elemhide", "@@||blog.test/page$generichide");
        Assert.DoesNotContain(".ad-banner", e.CosmeticCss("www.news.test"));
        Assert.Contains(".sponsored", e.CosmeticCss("www.news.test"));
        Assert.Equal("", e.CosmeticCss("plain.test"));
        Assert.Contains(".ad-banner", e.CosmeticCss("blog.test")); // only for one page: the site keeps it
        Assert.False(e.ShouldBlock("https://news.test/x", "news.test"));
    }

    [Fact]
    public void HostsFileLines()
    {
        var e = Engine("0.0.0.0 bad.test", "127.0.0.1 localhost", "# comment");
        Assert.True(e.ShouldBlock("http://bad.test/", null));
        Assert.Equal(1, e.NetworkRuleCount);
    }

    [Fact]
    public void NonHttpIgnored() => Assert.False(Engine("||x.test^").ShouldBlock("data:text/plain,x.test", null));

    [Fact]
    public void Cosmetic()
    {
        var e = Engine("##.ad-banner", "news.test##.sponsored", "shop.test#@#.ad-banner", "##+js(foo)", "x.test#?#div:has-text(Ad)");
        Assert.Contains(".ad-banner", e.CosmeticCss("blog.test"));
        Assert.DoesNotContain(".sponsored", e.CosmeticCss("blog.test"));
        Assert.Contains(".sponsored", e.CosmeticCss("www.news.test"));
        Assert.Equal("", e.CosmeticCss("shop.test"));
    }

    [Theory]
    [InlineData("a.example.com", "b.example.com", true)]
    [InlineData("example.com", "www.example.com", true)]
    [InlineData("a.co.uk", "b.co.uk", false)]
    [InlineData("x.com", "y.com", false)]
    public void SameSite(string a, string b, bool expected) => Assert.Equal(expected, FilterEngine.SameSite(a, b));
}

public class DataTests : IDisposable
{
    private readonly HalcyonDatabase _db = new(":memory:");
    public void Dispose() => _db.Dispose();

    [Fact]
    public void BookmarksAddFindRemove()
    {
        var id = _db.Bookmarks.Add("https://a.test/", "A");
        Assert.Equal(id, _db.Bookmarks.Add("https://a.test/", "A again")); // no duplicates
        _db.Bookmarks.Add("https://b.test/", "B");
        Assert.Equal(["A", "B"], _db.Bookmarks.All().Select(b => b.Title));
        _db.Bookmarks.Remove(id);
        Assert.Null(_db.Bookmarks.Find("https://a.test/"));
    }

    [Fact]
    public void HistoryMergesRecentRevisitsAndSuggests()
    {
        _db.History.AddVisit("https://a.test/", "Alpha");
        _db.History.AddVisit("https://a.test/", "");
        _db.History.AddVisit("https://b.test/", "Beta 100%");
        Assert.Equal(2, _db.History.Recent().Count);
        Assert.Equal("Alpha", _db.History.Recent().Single(h => h.Url == "https://a.test/").Title);
        Assert.Single(_db.History.Suggest("beta", 5));
        Assert.Single(_db.History.Suggest("100%", 5));     // % is literal, not a wildcard
        Assert.Empty(_db.History.Suggest("_", 5));
        Assert.Single(_db.History.Recent("alpha"));
    }

    [Fact]
    public void Downloads()
    {
        var id = _db.Downloads.Add("https://a.test/f.zip", @"C:\f.zip", 10);
        _db.Downloads.Update(id, "Completed", 10);
        Assert.Equal("Completed", _db.Downloads.All().Single().State);
        _db.Downloads.ClearFinished();
        Assert.Empty(_db.Downloads.All());
    }
}
