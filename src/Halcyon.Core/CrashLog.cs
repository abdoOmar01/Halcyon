using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Halcyon.Core;

/// <summary>
/// The local error log (crash-log.txt in the data folder): what went wrong, when, and in which versions. Nothing sends it anywhere.
/// The messages of errors are left out on purpose: they can hold addresses, file names or typed text.
/// Nothing here throws, and nothing creates the data folder: if it existed too early, data from Surf wouldn't move over
/// (<see cref="AppPaths.MigrateFromSurf"/>).
/// </summary>
public sealed class CrashLog(string root)
{
    public const long MaxBytes = 256 * 1024;
    private const int MaxDetails = 16 * 1024;
    private const string EntryStart = "=== ";
    private const string Time = "yyyy-MM-dd HH:mm:ss zzz";
    private const string Note =
        "Halcyon's error log. It stays on this PC unless you share it. It has no web addresses, file names or typed text:\n" +
        "the messages of errors are left out, because they can contain those.\n";

    private readonly Lock _gate = new();

    public string FilePath { get; } = Path.Combine(root, "crash-log.txt");
    /// <summary>There while Halcyon runs. Still there at the next start means it was gone without closing.</summary>
    public string RunningPath { get; } = Path.Combine(root, "running");

    /// <summary>An error and the ones that caused it: their types, codes, and the methods they came through.</summary>
    public static string Describe(Exception error)
    {
        var text = new StringBuilder();
        Add(error, "", 0);
        return text.ToString();

        void Add(Exception e, string cause, int depth)
        {
            text.Append(cause).Append(e.GetType().FullName).Append(CultureInfo.InvariantCulture, $" (0x{e.HResult:X8})\n");
            // No file info: a copy built at home has that PC's folder names in it.
            var methods = new StackTrace(e, fNeedFileInfo: false).ToString().ReplaceLineEndings("\n").TrimEnd('\n');
            if (methods.Length > 0) text.Append(methods).Append('\n');
            if (depth >= 8) return;
            IEnumerable<Exception> causes = e is AggregateException all ? all.InnerExceptions.Take(8) : e.InnerException is { } one ? [one] : [];
            foreach (var inner in causes) Add(inner, "Caused by: ", depth + 1);
        }
    }

    /// <summary>Adds an entry, dropping the oldest ones once the file is too big. False if it couldn't be written.</summary>
    public bool Add(string what, string versions, string details, DateTimeOffset? at = null)
    {
        if (details.Length > MaxDetails) details = details[..MaxDetails] + "\n(cut off)";
        // An entry's details can't start another entry.
        details = ("\n" + details.ReplaceLineEndings("\n").TrimEnd('\n')).Replace("\n" + EntryStart, "\n " + EntryStart, StringComparison.Ordinal);
        var entry = $"\n{EntryStart}{(at ?? DateTimeOffset.Now).ToString(Time, CultureInfo.InvariantCulture)}\n{what}\n{versions}{details}\n";
        lock (_gate)
        {
            try
            {
                if (!Directory.Exists(root)) return false;
                var old = File.Exists(FilePath) ? File.ReadAllText(FilePath) : "";
                if (old.Length > 0 && old.StartsWith(Note, StringComparison.Ordinal) && Encoding.UTF8.GetByteCount(old) + Encoding.UTF8.GetByteCount(entry) <= MaxBytes)
                    File.AppendAllText(FilePath, entry);
                else File.WriteAllText(FilePath, Note + Newest(old, MaxBytes - Encoding.UTF8.GetByteCount(Note + entry)) + entry);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>The newest whole entries that fit. Anything that isn't an entry (a damaged file) is dropped.</summary>
    private static string Newest(string log, long bytes)
    {
        var from = log.Length;
        for (var i = log.Length; i > 0 && (i = log.LastIndexOf("\n" + EntryStart, i - 1, StringComparison.Ordinal)) >= 0;)
        {
            if (Encoding.UTF8.GetByteCount(log.AsSpan(i)) > bytes) break;
            from = i;
        }
        return log[from..];
    }

    /// <summary>How many entries there are, and when the last one was added.</summary>
    public (int Count, DateTimeOffset? Last) Summary()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(FilePath)) return (0, null);
                var count = 0;
                DateTimeOffset? last = null;
                foreach (var line in File.ReadLines(FilePath))
                    if (line.StartsWith(EntryStart, StringComparison.Ordinal)
                        && DateTimeOffset.TryParseExact(line[EntryStart.Length..], Time, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                        (count, last) = (count + 1, at);
                return (count, last);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (0, null); }
        }
    }

    public bool Delete()
    {
        lock (_gate) return TryDelete(FilePath);
    }

    /// <summary>Halcyon is running from now on. If the last time never ended, that's added to the log.</summary>
    public void Started(string versions)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            if (File.Exists(RunningPath))
                Add("Halcyon was gone without closing: it crashed, was ended from outside, or the PC lost power.", versions,
                    $"It had been started at {new DateTimeOffset(File.GetLastWriteTime(RunningPath)).ToString(Time, CultureInfo.InvariantCulture)}.");
            File.WriteAllText(RunningPath, "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Halcyon is ending in a way that's known: closed, or with its error in the log.</summary>
    public void Ended() => TryDelete(RunningPath);

    private static bool TryDelete(string path)
    {
        try { File.Delete(path); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
