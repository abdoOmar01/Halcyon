using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class SiteNameTests
{
    [Theory]
    [InlineData("en.wikipedia.org", "wikipedia.org")]
    [InlineData("en.m.wikipedia.org", "wikipedia.org")]
    [InlineData("www.bbc.co.uk", "bbc.co.uk")]
    [InlineData("bt.co.uk", "bt.co.uk")]
    [InlineData("pt-br.facebook.com", "facebook.com")]
    [InlineData("x.com", "x.com")]
    [InlineData("news.ycombinator.com", "news.ycombinator.com")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("localhost", "localhost")]
    [InlineData("", "")]
    public void SkipsLanguageAndMobilePrefixes(string host, string name) => Assert.Equal(name, SiteName.Of(host));

    [Fact]
    public void EveryPageOfHalcyonHasATitle()
    {
        Assert.Equal("Settings", InternalPages.Title("settings"));
        Assert.Equal("New Tab", InternalPages.Title(null));
        Assert.Equal(InternalPages.Names.Length, InternalPages.Names.Select(InternalPages.Title).Distinct().Count());
    }
}
