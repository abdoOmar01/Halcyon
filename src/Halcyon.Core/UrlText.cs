namespace Halcyon.Core;

public static class UrlText
{
    /// <summary>Long URLs keep their start and end: "https://example.com/very/lo…/page.html". At least 24 characters.</summary>
    public static string ShortenMiddle(string text, int max)
    {
        max = Math.Max(24, max);
        if (text.Length <= max) return text;
        var head = (int)(max * 0.62);
        var tail = max - head - 1;
        return string.Concat(text.AsSpan(0, head), "…", text.AsSpan(text.Length - tail));
    }
}
