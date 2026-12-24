using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class UpdateScheduleTests
{
    private static readonly DateTime Now = new(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ANewInstallChecksRightAway() => Assert.True(UpdateSchedule.IsDue(null, Now));

    [Theory]
    [InlineData(0, false)]
    [InlineData(23.9, false)]
    [InlineData(24, true)]
    [InlineData(500, true)]
    [InlineData(-5, true)] // "last checked" in the future: the clock was wrong, so don't wait for it
    public void ChecksOnceADay(double hoursAgo, bool due) => Assert.Equal(due, UpdateSchedule.IsDue(Now.AddHours(-hoursAgo), Now));
}
