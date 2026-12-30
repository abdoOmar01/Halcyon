using System.Diagnostics;
using System.IO;
using Halcyon.App.Browser;

namespace Halcyon.App.Services;

/// <summary>
/// Set HALCYON_PERF_LOG to a file path to time how long tabs take to open. One line per stage of a tab's first page:
/// view (engine view ready), nav (navigation started), loaded (document loaded), ready (an internal page has drawn
/// its data). Each is milliseconds since the tab was asked for.
/// When a page is left, one more line (requests) says what looking at its requests cost: how many, and the total, middle,
/// 95th percentile and slowest time in microseconds. All of that is time on the UI thread.
/// </summary>
internal static class PerfLog
{
    private static readonly string? Log = Environment.GetEnvironmentVariable("HALCYON_PERF_LOG");

    public static bool On => Log is not null;

    public static void Stage(BrowserTab tab, string stage)
    {
        if (Log is null || !tab.PerfStages.Add(stage)) return;
        var ms = Stopwatch.GetElapsedTime(tab.OpenedAt).TotalMilliseconds;
        var page = tab.InternalPage ?? (Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) ? u.Host : "?");
        try { File.AppendAllText(Log, $"{DateTime.Now:HH:mm:ss.fff}\t{tab.GetHashCode():x8}\t{page}\t{stage}\t{ms:F0}\n"); }
        catch (IOException) { }
    }

    /// <summary>Writes the time each of a page's requests took, and starts over for the next page.</summary>
    public static void Requests(BrowserTab tab, string page)
    {
        if (Log is null || tab.RequestTicks.Count == 0) return;
        var us = tab.RequestTicks.Select(t => t * 1e6 / Stopwatch.Frequency).Order().ToArray();
        tab.RequestTicks.Clear();
        try { File.AppendAllText(Log, FormattableString.Invariant($"{DateTime.Now:HH:mm:ss.fff}\t{tab.GetHashCode():x8}\t{page}\trequests\t{us.Length}\t{us.Sum():F0}\t{us[us.Length / 2]:F1}\t{us[(int)(us.Length * 0.95)]:F1}\t{us[^1]:F1}\n")); }
        catch (IOException) { }
    }
}
