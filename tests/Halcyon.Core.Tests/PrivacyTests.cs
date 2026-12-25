using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class PrivacyTests
{
    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("https://192.168.1.1", true)]
    [InlineData("http://localhost:8080", true)]
    [InlineData("http://app.localhost", true)]
    [InlineData("http://127.0.0.1", true)]
    [InlineData("http://[::1]:3000", true)]
    [InlineData("http://192.168.1.1", false)]
    [InlineData("http://router.local", false)]
    [InlineData("http://nas", false)]
    [InlineData("http://example.com", false)]
    [InlineData("http://localhost.example.com", false)]
    [InlineData("http://127.0.0.1.example.com", false)]
    [InlineData("not an address", false)]
    public void OnlyHttpsAndThisPcAreProven(string url, bool proven) => Assert.Equal(proven, HttpsOnly.IsProven(url));

    private static readonly Func<string, bool> NoExceptions = _ => false;

    [Theory]
    [InlineData("http://example.com/", HttpsDecision.Upgrade)]
    [InlineData("http://example.com:80/a?b=c", HttpsDecision.Upgrade)]
    [InlineData("http://203.0.113.9/", HttpsDecision.Upgrade)]
    [InlineData("http://example.com:8080/", HttpsDecision.Warn)]
    [InlineData("https://example.com/", HttpsDecision.Allow)]
    [InlineData("halcyon://settings/", HttpsDecision.Allow)]
    [InlineData("ftp://example.com/", HttpsDecision.Allow)]
    [InlineData("about:blank", HttpsDecision.Allow)]
    [InlineData("not a url", HttpsDecision.Allow)]
    public void DecidesWhatToDoWithAnAddress(string url, HttpsDecision expected) =>
        Assert.Equal(expected, HttpsOnly.Decide(url, NoExceptions));

    [Theory]
    [InlineData("http://localhost:8765/")]
    [InlineData("http://app.localhost/")]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://[::1]:3000/")]
    [InlineData("http://10.1.2.3/")]
    [InlineData("http://172.16.0.1/")]
    [InlineData("http://172.31.255.255/")]
    [InlineData("http://192.168.1.1/")]
    [InlineData("http://169.254.10.10/")]
    [InlineData("http://100.100.1.1/")]
    [InlineData("http://[fd12:3456::1]/")]
    [InlineData("http://[fe80::1]/")]
    [InlineData("http://printer.local/")]
    [InlineData("http://nas.lan/")]
    [InlineData("http://router/")]
    [InlineData("http://box.home.arpa/")]
    public void LeavesYourOwnNetworkAlone(string url) => Assert.Equal(HttpsDecision.Allow, HttpsOnly.Decide(url, NoExceptions));

    [Theory]
    [InlineData("http://172.32.0.1/")]
    [InlineData("http://192.169.1.1/")]
    [InlineData("http://11.0.0.1/")]
    [InlineData("http://local.example.com/")]
    [InlineData("http://example.localhost.evil.com/")]
    public void DoesNotMistakePublicAddressesForLocalOnes(string url) =>
        Assert.Equal(HttpsDecision.Upgrade, HttpsOnly.Decide(url, NoExceptions));

    [Fact]
    public void ExceptionsMatchTheHostWhateverItsCase()
    {
        var exceptions = new HashSet<string> { HttpsOnly.HostKey("Old-Site.example") };
        Assert.Equal(HttpsDecision.Allow, HttpsOnly.Decide("http://old-site.example/page", exceptions.Contains));
        Assert.Equal(HttpsDecision.Allow, HttpsOnly.Decide("http://OLD-SITE.example:8080/", exceptions.Contains));
        Assert.Equal(HttpsDecision.Upgrade, HttpsOnly.Decide("http://www.old-site.example/", exceptions.Contains));
    }

    [Theory]
    [InlineData("example.com", "example.com", true)]
    [InlineData("random-words.example.com", "example.com", true)]
    [InlineData("WWW.Example.com", "example.com", true)]
    [InlineData("example.com", "www.example.com", false)]
    [InlineData("notexample.com", "example.com", false)]
    [InlineData("example.com.evil.net", "example.com", false)]
    public void ExceptionsCoverSubdomains(string host, string exception, bool covered) =>
        Assert.Equal(covered, HttpsOnly.IsExcepted(host, [exception]));

    [Theory]
    [InlineData("http://example.com/", "https://example.com/")]
    [InlineData("http://example.com:80/a/b?c=1#d", "https://example.com/a/b?c=1#d")]
    [InlineData("http://Example.COM/Path", "https://example.com/Path")]
    [InlineData("http://example.com:8080/x", "https://example.com:8080/x")]
    public void UpgradesToTheSameAddressOverHttps(string from, string to) => Assert.Equal(to, HttpsOnly.Upgrade(from));

    [Theory]
    [InlineData(@"C:\Users\me\Downloads\setup.exe", true)]
    [InlineData("installer.MSI", true)]
    [InlineData("run.bat", true)]
    [InlineData("script.ps1", true)]
    [InlineData("shortcut.lnk", true)]
    [InlineData("disk.iso", true)]
    [InlineData("photo.jpg", false)]
    [InlineData("report.pdf", false)]
    [InlineData("archive.zip", false)]
    [InlineData("setup.exe.txt", false)]
    [InlineData("noextension", false)]
    public void KnowsWhichDownloadsRunCode(string path, bool runnable) => Assert.Equal(runnable, DownloadSafety.IsRunnable(path));

    [Fact]
    public void EngineArgumentsDisableAiInOneSwitch()
    {
        var args = EngineFlags.Arguments;
        // Chromium only honours the last --disable-features, so everything must be in a single list.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(args, "--disable-features="));
        Assert.Contains("AIPromptAPI", args);
        Assert.DoesNotContain("msSmartScreenProtection", args); // SmartScreen is a per-tab setting instead
        Assert.All(EngineFlags.NoAi, n => Assert.Matches("^[A-Za-z0-9]+$", n));
        Assert.Equal(EngineFlags.NoAi.Length, EngineFlags.NoAi.Distinct().Count());
    }

    [Fact]
    public void PrivacyDefaultsAreSafe()
    {
        var s = new Settings();
        Assert.True(s.HttpsOnly);
        Assert.True(s.SmartScreen);
        Assert.False(s.NotificationPrompts);
        Assert.Equal("balanced", s.TrackingPrevention);
        Assert.False(s.ClearsAnythingOnExit);
    }
}
