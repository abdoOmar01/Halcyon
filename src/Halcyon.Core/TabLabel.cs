namespace Halcyon.Core;

/// <summary>What a screen reader says for a tab: its title, then what its icons and fading show to everyone else.</summary>
public static class TabLabel
{
    public static string For(string? title, bool pinned = false, bool audible = false, bool muted = false, bool asleep = false)
    {
        var parts = new List<string> { string.IsNullOrWhiteSpace(title) ? "Untitled" : title.Trim() };
        if (pinned) parts.Add("pinned");
        if (muted) parts.Add("muted");
        else if (audible) parts.Add("playing audio");
        if (asleep) parts.Add("asleep");
        return string.Join(", ", parts);
    }
}
