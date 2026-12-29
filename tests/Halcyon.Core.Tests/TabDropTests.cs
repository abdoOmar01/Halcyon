using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class TabDropTests
{
    private static readonly Box Strip = new(100, 50, 800, 38);

    [Theory]
    [InlineData(500, 70, false, false)]   // on the strip
    [InlineData(500, 110, false, false)]  // a little below: still reordering
    [InlineData(500, 119, false, true)]   // pulled away
    [InlineData(500, 19, false, true)]    // upwards too
    [InlineData(60, 70, false, true)]     // past the window's side
    [InlineData(931, 70, false, true)]
    [InlineData(500, 110, true, true)]    // once out, it has to come closer than that
    [InlineData(500, 95, true, false)]
    [InlineData(895, 90, true, false)]
    public void Lifts_out_and_drops_back(double x, double y, bool lifted, bool isOut) =>
        Assert.Equal(isOut, TabDrop.IsOut(Strip, x, y, lifted));

    // Two pinned tabs, then three others.
    private static readonly (double, double, bool)[] Tabs = [(0, 40, true), (40, 40, true), (80, 200, false), (280, 200, false), (480, 200, false)];

    [Theory]
    [InlineData(-50, false, 2)]  // never among the pinned ones
    [InlineData(10, false, 2)]
    [InlineData(170, false, 2)]
    [InlineData(190, false, 3)]
    [InlineData(400, false, 4)]
    [InlineData(5000, false, 5)]
    [InlineData(-50, true, 0)]
    [InlineData(30, true, 1)]
    [InlineData(5000, true, 2)]  // a pinned one never after them
    public void Finds_the_place_among_the_tabs(double x, bool pinned, int index) => Assert.Equal(index, TabDrop.Index(Tabs, x, pinned));

    [Fact]
    public void An_empty_strip_has_one_place() => Assert.Equal(0, TabDrop.Index([], 300, false));

    [Fact]
    public void A_new_window_opens_under_the_pointer() =>
        Assert.Equal(new Box(450, 280, 1000, 600), TabDrop.Place(new Box(0, 0, 1920, 1040), 500, 300, 50, 20, 1000, 600));

    [Theory]
    [InlineData(5, 5, 0, 0)]
    [InlineData(1915, 1035, 920, 440)]
    public void It_stays_on_the_screen(double x, double y, double left, double top) =>
        Assert.Equal(new Box(left, top, 1000, 600), TabDrop.Place(new Box(0, 0, 1920, 1040), x, y, 50, 20, 1000, 600));

    [Fact]
    public void It_shrinks_to_a_smaller_screen_left_of_the_main_one() =>
        Assert.Equal(new Box(-1280, 0, 1280, 680), TabDrop.Place(new Box(-1280, 0, 1280, 680), -600, 200, 50, 20, 1600, 900));
}
