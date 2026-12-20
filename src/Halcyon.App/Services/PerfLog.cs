using System.Diagnostics;
using System.IO;
using Halcyon.App.Browser;

namespace Halcyon.App.Services;

/// <summary>
/// Set HALCYON_PERF_LOG to a file path to time how long tabs take to open. One line per stage of a tab's first page:
/// view (engine view ready), nav (navigation started), loaded (document loaded), ready (an internal page has drawn
/// its data). Each is milliseconds since the tab was asked for.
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
}
