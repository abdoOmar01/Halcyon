using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class TabLabelTests
{
    [Fact]
    public void A_plain_tab_is_its_title() => Assert.Equal("Wikipedia", TabLabel.For("Wikipedia"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void A_tab_without_a_title_still_has_a_name(string? title) => Assert.Equal("Untitled", TabLabel.For(title));

    [Fact]
    public void States_follow_the_title() =>
        Assert.Equal("Radio, pinned, playing audio", TabLabel.For(" Radio ", pinned: true, audible: true));

    [Fact]
    public void A_muted_tab_is_not_also_playing() => Assert.Equal("Radio, muted", TabLabel.For("Radio", audible: true, muted: true));

    [Fact]
    public void A_sleeping_tab_says_so() => Assert.Equal("News, asleep", TabLabel.For("News", asleep: true));
}
