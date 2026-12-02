using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class SessionTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "halcyon-session-" + Guid.NewGuid().ToString("N") + ".json");

    public void Dispose()
    {
        File.Delete(_file);
        File.Delete(_file + ".tmp");
    }

    [Fact]
    public void WindowsRoundTrip()
    {
        SessionStore.Save(_file,
        [
            new SessionWindow([new SessionTab("https://a.test/", "A", [new NavEntry("https://z.test/", "Z"), new NavEntry("https://a.test/", "A")], 1)], 0,
                new SessionBounds(10, 20, 900, 700), Maximized: false),
            new SessionWindow([new SessionTab("https://b.test/", "B"), new SessionTab("https://c.test/", "C")], 1, null, Maximized: true),
        ]);
        var windows = SessionStore.Load(_file);
        Assert.Equal(2, windows.Count);
        Assert.Equal("https://z.test/", windows[0].Tabs[0].History![0].Url);
        Assert.Equal(1, windows[0].Tabs[0].HistoryIndex);
        Assert.Equal(new SessionBounds(10, 20, 900, 700), windows[0].Bounds);
        Assert.True(windows[1].Maximized);
        Assert.Equal(1, windows[1].Selected);
        Assert.False(File.Exists(_file + ".tmp"));
    }

    [Fact]
    public void PinnedTabsRoundTrip()
    {
        SessionStore.Save(_file, [new SessionWindow([new SessionTab("https://a.test/", "A", Pinned: true), new SessionTab("https://b.test/", "B")], 1)]);
        var w = Assert.Single(SessionStore.Load(_file));
        Assert.True(w.Tabs[0].Pinned);
        Assert.False(w.Tabs[1].Pinned);
    }

    [Fact]
    public void ReadsTheSingleWindowFormat()
    {
        File.WriteAllText(_file, """{"Tabs":[{"Url":"https://a.test/","Title":"A"},{"Url":"https://b.test/","Title":"B"}],"Selected":1}""");
        var w = Assert.Single(SessionStore.Load(_file));
        Assert.Equal(2, w.Tabs.Count);
        Assert.Equal(1, w.Selected);
        Assert.Null(w.Bounds);
    }

    [Fact]
    public void MissingOrBrokenFilesGiveNothing()
    {
        Assert.Empty(SessionStore.Load(_file));
        File.WriteAllText(_file, "{ not json");
        Assert.Empty(SessionStore.Load(_file));
        File.WriteAllText(_file, """{"Windows":[{"Tabs":[],"Selected":0}]}""");
        Assert.Empty(SessionStore.Load(_file)); // empty windows are dropped
    }
}
