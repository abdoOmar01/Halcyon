using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class DownloadSpeedTests
{
    private static readonly DateTime T0 = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void MeasuresBytesPerSecondFromSamples()
    {
        var s = new DownloadSpeed();
        s.Sample(0, T0);
        Assert.Equal(0, s.BytesPerSecond); // one sample isn't a speed yet
        s.Sample(1_000_000, T0.AddSeconds(1));
        Assert.Equal(1_000_000, s.BytesPerSecond, 1);
        s.Sample(3_000_000, T0.AddSeconds(2)); // jumped to 2 MB/s: moves towards it, doesn't leap
        Assert.InRange(s.BytesPerSecond, 1_000_001, 1_999_999);
        for (var i = 3; i < 15; i++) s.Sample(3_000_000 + (i - 2) * 2_000_000L, T0.AddSeconds(i));
        Assert.InRange(s.BytesPerSecond, 1_980_000, 2_020_000); // settles on the new speed (within 1%)
    }

    [Fact]
    public void IgnoresSamplesTooCloseTogetherAndRestarts()
    {
        var s = new DownloadSpeed();
        s.Sample(0, T0);
        s.Sample(500, T0.AddMilliseconds(100));
        Assert.Equal(0, s.BytesPerSecond);
        s.Sample(1000, T0.AddSeconds(1));
        Assert.Equal(1000, s.BytesPerSecond, 1);
        s.Sample(10, T0.AddSeconds(2)); // resumed from scratch: start measuring again, never negative
        Assert.True(s.BytesPerSecond >= 0);
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(500, "500 B/s")]
    [InlineData(870_400, "850 KB/s")]
    [InlineData(1_258_291, "1.2 MB/s")]
    [InlineData(2_147_483_648, "2 GB/s")]
    public void FormatsSpeeds(double bps, string expected) => Assert.Equal(expected, DownloadSpeed.Format(bps));

    [Theory]
    [InlineData(0, 5_000, 1_000, "5 s left")]
    [InlineData(0, 100, 1_000, "1 s left")]
    [InlineData(0, 180_000, 1_000, "3 min left")]
    [InlineData(0, 3_900_000, 1_000, "1 h 5 min left")]
    [InlineData(0, 0, 1_000, "")]       // size unknown
    [InlineData(0, 5_000, 0, "")]       // speed unknown
    [InlineData(5_000, 5_000, 1_000, "")] // done
    public void EstimatesTimeLeft(long received, long total, double bps, string expected) =>
        Assert.Equal(expected, DownloadSpeed.TimeLeft(received, total, bps));
}
