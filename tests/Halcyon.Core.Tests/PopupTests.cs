using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class PopupTests
{
    private static bool Allows(bool clicked, string? page, params string[] allowed) =>
        PopupPolicy.Allows(clicked, page, site => HttpsOnly.IsExcepted(site, allowed));

    [Fact]
    public void ClickedPopupsOpenAndOthersDont()
    {
        Assert.True(Allows(true, "https://news.example/"));
        Assert.False(Allows(false, "https://news.example/"));
        Assert.False(Allows(false, "about:blank"));
        Assert.False(Allows(false, null));
    }

    [Theory]
    [InlineData("https://bank.example/pay", true)]
    [InlineData("https://BANK.example:8443/", true)]
    [InlineData("https://login.bank.example/", true)]   // subdomains of an allowed site count
    [InlineData("https://notbank.example/", false)]
    [InlineData("https://example/", false)]             // but not the other way round
    public void AllowedSitesOpenPopups(string page, bool opens) => Assert.Equal(opens, Allows(false, page, "bank.example"));

    [Theory]
    [InlineData("https://news.example/", false)]
    [InlineData("https://bank.example/", true)]          // you allowed this site
    [InlineData("halcyon://bookmarks/", true)]
    public void AClickDoesntOpenAnAd(string page, bool opens) =>
        Assert.Equal(opens, PopupPolicy.Allows(true, page, site => site == "bank.example", isAd: true));

    [Fact]
    public void HalcyonsOwnPagesArentBlocked() => Assert.True(Allows(false, "halcyon://settings/"));

    [Theory]
    [InlineData("https://shop.example/offer", true)]
    [InlineData("http://shop.example/", true)]
    [InlineData("halcyon://passwords/", false)]          // a page can't reach these itself, so not through the bar either
    [InlineData("https://halcyon.local/passwords.html", false)] // their old address, which Halcyon still translates
    [InlineData("file:///C:/Windows/win.ini", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("about:blank", false)]
    [InlineData("", false)]
    public void OnlyWebAddressesCanBeOpenedLater(string url, bool can) => Assert.Equal(can, PopupPolicy.CanOpenLater(url));
}
