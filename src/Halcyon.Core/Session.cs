using System.Text.Json;

namespace Halcyon.Core;

/// <summary>A saved tab: its page plus its whole back/forward list (older session files have no history).</summary>
public sealed record SessionTab(string Url, string Title, List<NavEntry>? History = null, int HistoryIndex = 0, bool Pinned = false);

public sealed record SessionBounds(double Left, double Top, double Width, double Height);

/// <summary>One browser window: its tabs, which one was showing, and where the window was.</summary>
public sealed record SessionWindow(List<SessionTab> Tabs, int Selected, SessionBounds? Bounds = null, bool Maximized = false);

/// <summary>
/// The open windows, saved as you browse (not only on exit) so a crash or power cut loses at most a few seconds.
/// Private windows are never saved.
/// </summary>
public static class SessionStore
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private sealed record FileFormat(List<SessionWindow>? Windows, List<SessionTab>? Tabs, int Selected);

    public static List<SessionWindow> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            var file = JsonSerializer.Deserialize<FileFormat>(File.ReadAllText(path), Json);
            if (file is null) return [];
            if (file.Windows is { } windows) return windows.Where(w => w.Tabs is { Count: > 0 }).ToList();
            // Before multiple windows: {"Tabs":[…],"Selected":n}
            return file.Tabs is { Count: > 0 } tabs ? [new SessionWindow(tabs, file.Selected)] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Writes to a temporary file and swaps it in, so a crash mid-write never leaves a broken session.</summary>
    public static void Save(string path, IReadOnlyList<SessionWindow> windows)
    {
        try
        {
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new { Windows = windows }));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
