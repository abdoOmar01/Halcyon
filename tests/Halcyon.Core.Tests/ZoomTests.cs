using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class ZoomTests
{
    [Theory]
    [InlineData(100, true, 110)]
    [InlineData(100, false, 90)]
    [InlineData(105, true, 110)]   // between two steps
    [InlineData(105, false, 100)]
    [InlineData(500, true, 500)]
    [InlineData(25, false, 25)]
    [InlineData(9999, false, 500)]
    public void Steps(int from, bool larger, int to) => Assert.Equal(to, ZoomLevels.Next(from, larger));

    [Theory]
    [InlineData(-5, 25)]
    [InlineData(0, 25)]
    [InlineData(125, 125)]
    [InlineData(int.MaxValue, 500)]
    public void KeepsWithinTheLimits(int percent, int kept) => Assert.Equal(kept, ZoomLevels.Clamp(percent));

    [Theory]
    [InlineData("https://www.Example.com/page?x=1", "example.com")]
    [InlineData("http://example.com:8080/", "example.com")]
    [InlineData("https://docs.example.com/", "docs.example.com")]
    [InlineData("https://www./", "www")]
    [InlineData("halcyon://settings/", null)]
    [InlineData("file:///C:/page.html", null)]
    [InlineData("about:blank", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void RemembersBySite(string? url, string? site) => Assert.Equal(site, ZoomLevels.SiteOf(url));
}
