using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class TabHistoryTests
{
    private static NavEntry E(string name) => new($"https://{name}.test/", name);
    private static List<NavEntry> L(params string[] names) => names.Select(E).ToList();
    private static string Urls(TabHistory h) => string.Join(",", h.Entries.Select(e => e.Title)) + $" @{h.Index}";

    [Fact]
    public void LiveBrowsingMirrorsTheBrowser()
    {
        var h = new TabHistory();
        h.OnBrowserHistory(L("a"), 0);
        h.OnBrowserHistory(L("a", "b"), 1);
        h.OnBrowserHistory(L("a", "b", "c"), 2);
        Assert.Equal("a,b,c @2", Urls(h));
        Assert.True(h.CanGoBack);
        Assert.False(h.CanGoForward);
        Assert.IsType<NavStep.Native>(h.Back());          // browser has it: native back
        h.OnBrowserHistory(L("a", "b", "c"), 1);
        Assert.True(h.CanGoForward);
        Assert.IsType<NavStep.Native>(h.Forward());
    }

    [Fact]
    public void RestoredHistoryNeedsLoadsAndStaysConsistent()
    {
        var h = new TabHistory();
        var start = h.Restore(L("a", "b", "c", "d"), 2);
        Assert.Equal("c", start!.Title);
        Assert.True(h.AwaitingLoad);
        Assert.Equal("a,b,c,d @2", Urls(h));                // a restored tab not opened yet still saves its whole history
        h.OnBrowserHistory(L("x", "c"), 1);                // snapshots during a load are ignored
        h.CompleteLoad(L("c"), 0);                         // browser history reset to just "c"
        Assert.Equal("a,b,c,d @2", Urls(h));
        Assert.True(h.CanGoBack);
        Assert.True(h.CanGoForward);

        var back = Assert.IsType<NavStep.Load>(h.Back()); // the browser doesn't know "b": load it
        Assert.Equal("b", back.Entry.Title);
        Assert.Equal("a,b,c,d @1", Urls(h));                // already consistent while "b" loads
        h.CompleteLoad(L("b"), 0);
        Assert.Equal("a,b,c,d @1", Urls(h));

        var fwd = Assert.IsType<NavStep.Load>(h.Forward());
        Assert.Equal("c", fwd.Entry.Title);
        h.CompleteLoad(L("c"), 0);
        Assert.Equal("a,b,c,d @2", Urls(h));
    }

    [Fact]
    public void NewNavigationDropsForwardHistory()
    {
        var h = new TabHistory();
        h.Restore(L("a", "b", "c"), 0);
        h.CompleteLoad(L("a"), 0);
        h.OnBrowserHistory(L("a", "z"), 1);                // user clicked a link on "a"
        Assert.Equal("a,z @1", Urls(h));
        Assert.False(h.CanGoForward);
    }

    [Fact]
    public void MixedNativeAndRememberedSteps()
    {
        var h = new TabHistory();
        h.Restore(L("a", "b"), 1);
        h.CompleteLoad(L("b"), 0);
        h.OnBrowserHistory(L("b", "c"), 1);                // browse on: b -> c
        Assert.Equal("a,b,c @2", Urls(h));
        Assert.IsType<NavStep.Native>(h.Back());           // c -> b is native
        h.OnBrowserHistory(L("b", "c"), 0);
        var step = Assert.IsType<NavStep.Load>(h.Back());  // b -> a is remembered
        Assert.Equal("a", step.Entry.Title);
        h.CompleteLoad(L("a"), 0);
        Assert.Equal("a,b,c @0", Urls(h));                  // forward keeps b and c
        Assert.IsType<NavStep.Load>(h.Forward());
        h.CompleteLoad(L("b"), 0);
        Assert.Equal("a,b,c @1", Urls(h));
    }

    [Fact]
    public void NothingToDo()
    {
        var h = new TabHistory();
        Assert.IsType<NavStep.Nothing>(h.Back());
        Assert.IsType<NavStep.Nothing>(h.Forward());
        Assert.Null(h.Restore([], 0));
    }
}
