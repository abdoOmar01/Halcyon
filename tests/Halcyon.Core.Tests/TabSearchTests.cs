using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class TabSearchTests
{
    private const string Title = "Cats – Wikipedia", Url = "https://en.wikipedia.org/wiki/Cat";

    [Theory]
    [InlineData("cats", 0)]
    [InlineData("CATS", 0)]
    [InlineData("en.wiki", 0)]                       // the site starts with it
    [InlineData("https://en.wikipedia.org/wiki", 0)]
    [InlineData("wiki cats", 1)]                     // any order
    [InlineData("  org   wikipedia ", 1)]
    [InlineData("pedia", 2)]
    [InlineData("dogs", null)]
    [InlineData("cats dogs", null)]                  // every word has to be there
    [InlineData("http", null)]                       // or every tab would match
    [InlineData("https://", null)]
    [InlineData("www.", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    public void FindsByTitleAndAddress(string search, int? rank) => Assert.Equal(rank, TabSearch.Rank(search, Title, Url));

    [Theory]
    [InlineData("cafe", "Café Zürich", "https://example.com/")]
    [InlineData("CAFÉ zurich", "Cafe Zürich", "https://example.com/")]
    [InlineData("zürich", "Hotels", "https://example.com/z%C3%BCrich")] // as the address bar would show it
    [InlineData("bbc", "Home", "https://www.bbc.co.uk/")]
    [InlineData("www.bbc", "Home", "https://bbc.co.uk/")]
    [InlineData("settings", "Settings", "halcyon://settings/")]
    [InlineData("مكتبة", "مكتبة القاهرة", "https://example.com/")]
    public void IgnoresAccentsAndPrefixes(string search, string title, string url) => Assert.NotNull(TabSearch.Rank(search, title, url));

    [Fact]
    public void OddInputIsFine()
    {
        Assert.Null(TabSearch.Rank("x", null, null));
        Assert.Null(TabSearch.Rank("x", "", "about:blank"));
        Assert.NotNull(TabSearch.Rank("ok", "\ud83d ok", "https://example.com/%ZZ%")); // half an emoji, a bad escape
        Assert.Null(TabSearch.Rank("\ud83d", "title", "https://example.com/"));
        Assert.Null(TabSearch.Rank("needle", "page", "data:text/html," + new string('x', 5_000_000) + "needle"));
        Assert.NotNull(TabSearch.Rank("a.b*[c", "a.b*[c", null)); // not a pattern
    }
}
