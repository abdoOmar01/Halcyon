using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class LinkArgumentTests
{
    private static string? Link(params string[] after) => LinkArgument.From([LinkArgument.Option, .. after]);

    [Theory]
    [InlineData("https://example.com/a?b=c&d=%20%2F#e", "https://example.com/a?b=c&d=%20%2F#e")]
    [InlineData("http://example.com", "http://example.com/")]
    [InlineData("HTTPS://Example.com/Path", "https://example.com/Path")]
    [InlineData("https://example.com/two words", "https://example.com/two%20words")]              // not a search
    [InlineData("https://example.com/\"quoted\"", "https://example.com/%22quoted%22")]
    [InlineData("https://example.com/كتاب", "https://example.com/%D9%83%D8%AA%D8%A7%D8%A8")]
    [InlineData(@"C:\My pages\saved page.html", "file:///C:/My%20pages/saved%20page.html")]
    [InlineData(@"C:\100%20#1.HTM", "file:///C:/100%2520%231.HTM")]
    [InlineData("file:///C:/pages/a.html", "file:///C:/pages/a.html")]
    public void WebAddressesAndSavedPagesOpen(string link, string opens) => Assert.Equal(opens, Link(link));

    [Theory]
    [InlineData("halcyon://settings")]
    [InlineData("halcyon://passwords/")]
    [InlineData("surf://settings")]
    [InlineData("https://halcyon.local/passwords.html")]
    [InlineData("HTTPS://HALCYON.LOCAL:443/passwords.html")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,x")]
    [InlineData("about:blank")]
    [InlineData("edge://settings")]
    [InlineData("view-source:https://example.com")]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData("file:///C:/secret.txt")]
    [InlineData(@"\\server\share\page.html")]
    [InlineData("file://server/share/page.html")]
    [InlineData("two words")]
    [InlineData("--new-window")]
    [InlineData("https://example.com/\n--after-update")]
    [InlineData("")]
    public void NothingElseDoes(string link) => Assert.Null(Link(link));

    [Fact]
    public void WhatFollowsALinkIsIgnored()
    {
        Assert.Equal("https://example.com/", Link("https://example.com/", "--after-restore=4", "halcyon://passwords"));
        Assert.Null(Link("halcyon://settings", "https://example.com/"));
        Assert.Null(Link());
    }

    [Fact]
    public void APlainAddressWorksAsBefore()
    {
        Assert.Equal("halcyon://settings", LinkArgument.From(["halcyon://settings"]));
        Assert.Equal("example.com", LinkArgument.From(["--after-update", "example.com"]));
        Assert.Null(LinkArgument.From(["--new-window"]));
        Assert.Null(LinkArgument.From([]));
        Assert.False(LinkArgument.IsLink(["example.com", LinkArgument.Option]));
    }
}
