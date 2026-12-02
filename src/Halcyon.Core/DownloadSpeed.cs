namespace Halcyon.Core;

/// <summary>
/// A download's speed, smoothed so the number doesn't jitter, and the time left at that speed.
/// Fed with the bytes received so far, about once a second.
/// </summary>
public sealed class DownloadSpeed
{
    private long _lastBytes = -1;
    private DateTime _lastAt;

    /// <summary>Bytes per second, or 0 before there are two samples.</summary>
    public double BytesPerSecond { get; private set; }

    public void Sample(long bytes, DateTime at)
    {
        if (_lastBytes < 0 || bytes < _lastBytes) { _lastBytes = bytes; _lastAt = at; return; } // first sample, or restarted
        var seconds = (at - _lastAt).TotalSeconds;
        if (seconds < 0.25) return;
        var now = (bytes - _lastBytes) / seconds;
        // Mostly the recent past, so it settles quickly after a change but doesn't jump with every packet.
        BytesPerSecond = BytesPerSecond == 0 ? now : 0.6 * BytesPerSecond + 0.4 * now;
        _lastBytes = bytes;
        _lastAt = at;
    }

    /// <summary>"850 KB/s", "1.2 MB/s"; empty until it's known.</summary>
    public static string Format(double bytesPerSecond) => bytesPerSecond switch
    {
        <= 0 => "",
        < 1024 => $"{bytesPerSecond:0} B/s",
        < 1024 * 1024 => $"{bytesPerSecond / 1024:0} KB/s",
        < 1024.0 * 1024 * 1024 => $"{bytesPerSecond / 1048576:0.#} MB/s",
        _ => $"{bytesPerSecond / 1073741824:0.##} GB/s",
    };

    /// <summary>"5 s left", "3 min left", "1 h 5 min left"; empty if the size or speed isn't known.</summary>
    public static string TimeLeft(long received, long total, double bytesPerSecond)
    {
        if (total <= 0 || bytesPerSecond <= 0 || received >= total) return "";
        var s = (total - received) / bytesPerSecond;
        return s switch
        {
            < 60 => $"{Math.Max(1, Math.Ceiling(s)):0} s left",
            < 3600 => $"{Math.Ceiling(s / 60):0} min left",
            _ => $"{Math.Floor(s / 3600):0} h {Math.Ceiling(s % 3600 / 60):0} min left",
        };
    }
}
