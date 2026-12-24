using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class RetryLimitTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ACrashingPageReloadsOnceAMinute()
    {
        var page = new RetryLimit(1, TimeSpan.FromMinutes(1));
        Assert.True(page.TryAgain(Start));
        Assert.False(page.TryAgain(Start.AddSeconds(5)));
        Assert.False(page.TryAgain(Start.AddSeconds(59)));  // refusals don't push the limit back
        Assert.True(page.TryAgain(Start.AddSeconds(60)));
        Assert.False(page.TryAgain(Start.AddSeconds(61)));
    }

    [Fact]
    public void SeveralAreAllowedWithinTheTime()
    {
        var engine = new RetryLimit(3, TimeSpan.FromMinutes(1));
        Assert.All(new[] { 0, 10, 20 }, s => Assert.True(engine.TryAgain(Start.AddSeconds(s))));
        Assert.False(engine.TryAgain(Start.AddSeconds(30)));
        Assert.True(engine.TryAgain(Start.AddSeconds(61))); // the first has aged out
        Assert.False(engine.TryAgain(Start.AddSeconds(62)));
    }
}
