namespace Halcyon.Core;

/// <summary>When Halcyon looks for a new version by itself: about once a day.</summary>
public static class UpdateSchedule
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(24);

    /// <param name="last">The last check that got an answer; null if there hasn't been one.</param>
    public static bool IsDue(DateTime? last, DateTime now) =>
        last is not { } l || l > now /* the clock was set back */ || now - l >= Every;
}
