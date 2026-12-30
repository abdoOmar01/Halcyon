namespace Halcyon.Core;

/// <summary>
/// An address pattern of a filter rule: * is anything, ^ is a separator (not a letter, digit or one of _-.%) or the end,
/// | at either end ties it to the start or end of the address, and || to the start of the host or of one of its parents.
/// Addresses and patterns are lower case.
/// </summary>
internal sealed class UrlPattern
{
    private enum Start { Anywhere, Address, Host, Here }

    private readonly string[] _parts;
    private readonly Start _start;
    private readonly bool _toEnd;

    private UrlPattern(string[] parts, Start start, bool toEnd) => (_parts, _start, _toEnd) = (parts, start, toEnd);

    /// <summary>A whole pattern, as in a rule.</summary>
    public static UrlPattern? Parse(string text)
    {
        var start = text.StartsWith("||") ? Start.Host : text.StartsWith('|') ? Start.Address : Start.Anywhere;
        return Create(text[(start switch { Start.Host => 2, Start.Address => 1, _ => 0 })..], start);
    }

    /// <summary>What a pattern says after the host.</summary>
    public static UrlPattern? ParseAfterHost(string text) => Create(text, Start.Here);

    private static UrlPattern? Create(string text, Start start)
    {
        var toEnd = text.EndsWith('|');
        if (toEnd) text = text[..^1];
        if (text.StartsWith('*')) start = Start.Anywhere;
        if (text.EndsWith('*')) toEnd = false;
        var parts = text.ToLowerInvariant().Split('*', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 || text.Contains('|') ? null : new UrlPattern(parts, start, toEnd);
    }

    /// <summary>How many characters have to be there.</summary>
    public int Length => _parts.Sum(p => p.Length);

    /// <param name="hostStart">Where the host is in the address.</param>
    /// <param name="hostEnd">Where it ends, and where a pattern from <see cref="ParseAfterHost"/> begins.</param>
    public bool Matches(string url, int hostStart, int hostEnd)
    {
        switch (_start)
        {
            case Start.Address: return MatchesFrom(url, 0, anchored: true);
            case Start.Here: return MatchesFrom(url, hostEnd, anchored: true);
            case Start.Anywhere: return MatchesFrom(url, 0, anchored: false);
        }
        for (var at = hostStart; at < hostEnd;)
        {
            if (MatchesFrom(url, at, anchored: true)) return true;
            var dot = url.IndexOf('.', at, hostEnd - at);
            if (dot < 0) return false;
            at = dot + 1;
        }
        return false;
    }

    private bool MatchesFrom(string url, int at, bool anchored)
    {
        for (var i = 0; i < _parts.Length; i++)
        {
            var toEnd = _toEnd && i == _parts.Length - 1;
            var end = anchored && i == 0 ? MatchAt(url, at, _parts[0]) : Find(url, at, _parts[i], toEnd);
            if (end < 0 || (toEnd && end != url.Length)) return false;
            at = end;
        }
        return true;
    }

    /// <summary>The end of the first place from <paramref name="at"/> on where the part matches (of one at the very end, if it has to be); or -1.</summary>
    private static int Find(string url, int at, string part, bool toEnd)
    {
        for (; at <= url.Length; at++)
        {
            if (part[0] != '^' && (at = url.IndexOf(part[0], at)) < 0) return -1;
            var end = MatchAt(url, at, part);
            if (end >= 0 && (!toEnd || end == url.Length)) return end;
        }
        return -1;
    }

    private static int MatchAt(string url, int at, string part)
    {
        for (var i = 0; i < part.Length; i++)
        {
            if (at == url.Length) return part[i] == '^' && i == part.Length - 1 ? at : -1; // the end counts as a separator
            if (part[i] == '^' ? !IsSeparator(url[at]) : part[i] != url[at]) return -1;
            at++;
        }
        return at;
    }

    private static bool IsSeparator(char c) => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or '%' || c > 127);

    /// <summary>
    /// The words that must be in an address, whole, for the pattern to match: runs of letters and digits with something else,
    /// known, on both sides. "/ads.js" has "ads" but not "js", which could be the beginning of "json".
    /// </summary>
    public IEnumerable<string> Words()
    {
        for (var p = 0; p < _parts.Length; p++)
        {
            var part = _parts[p];
            for (var i = 0; i < part.Length;)
            {
                if (!char.IsAsciiLetterOrDigit(part[i])) { i++; continue; }
                var from = i;
                while (i < part.Length && char.IsAsciiLetterOrDigit(part[i])) i++;
                var startKnown = from > 0 || (p == 0 && _start != Start.Anywhere);
                var endKnown = i < part.Length || (p == _parts.Length - 1 && _toEnd);
                if (startKnown && endKnown) yield return part[from..i];
            }
        }
    }
}
