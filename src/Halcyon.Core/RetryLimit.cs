namespace Halcyon.Core;

/// <summary>Lets something be retried by itself, but not endlessly: at most <paramref name="max"/> times within <paramref name="within"/>.</summary>
public sealed class RetryLimit(int max, TimeSpan within)
{
    private readonly Queue<DateTime> _recent = new();

    /// <summary>May it be retried now? Counts this one if so.</summary>
    public bool TryAgain(DateTime now)
    {
        while (_recent.Count > 0 && now - _recent.Peek() >= within) _recent.Dequeue();
        if (_recent.Count >= max) return false;
        _recent.Enqueue(now);
        return true;
    }
}
