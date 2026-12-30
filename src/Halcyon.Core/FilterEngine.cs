using System.Text;

namespace Halcyon.Core;

/// <summary>
/// A deliberately small ad/tracker blocker. It understands the parts of the Adblock Plus syntax
/// that give most of the benefit for very little cost:
///   ||host^ and ||host/path       network rules (host + subdomains, optional path prefix)
///   @@||host^                     exceptions
///   $third-party, $~third-party   only requests to other sites, or only to the page's own
///   $domain=a.com|~b.a.com        only on these pages
///   $script, $image, $~font ...   only these kinds of request (<see cref="RequestType"/>)
///   @@||host^$generichide         only site-specific hiding on this site; $elemhide: none
///   ##selector                    generic element hiding
///   example.com##selector         site-specific element hiding
///   0.0.0.0 host / 127.0.0.1 host hosts-file lines
/// Anything else (regexes, wildcard paths, other options, scriptlets, ...) is skipped rather than guessed at.
/// Lookups walk the host's parent domains, so a check is O(number of labels).
/// </summary>
public sealed class FilterEngine
{
    private readonly Dictionary<string, List<Rule>> _block = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Rule>> _allow = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _genericHide = [];
    private readonly Dictionary<string, List<string>> _siteHide = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _siteHideExceptions = []; // "host##selector" from #@#

    private readonly record struct Rule(string? PathPrefix, FilterConditions When);
    private readonly Dictionary<string, FilterConditions?> _conditions = []; // by options, separately for exceptions

    public int NetworkRuleCount { get; private set; }
    public int ExceptionCount { get; private set; }
    /// <summary>Network rules and exceptions in a form Halcyon doesn't support.</summary>
    public int SkippedCount { get; private set; }
    public int CosmeticRuleCount => _genericHide.Count + _siteHide.Values.Sum(l => l.Count);

    public void Load(IEnumerable<string> lines)
    {
        foreach (var raw in lines) AddLine(raw);
    }

    public void LoadText(string text) => Load(text.Split('\n'));

    public void AddLine(string raw)
    {
        var line = raw.Trim();
        if (line.Length == 0 || line[0] is '!' or '[' || line.StartsWith('#') && !line.StartsWith("##")) return;

        // Hosts-file style
        if (line.StartsWith("0.0.0.0 ") || line.StartsWith("127.0.0.1 "))
        {
            var host = line[(line.IndexOf(' ') + 1)..].Trim().Split(' ', '\t', '#')[0];
            if (host is not ("localhost" or "0.0.0.0" or "") && host.Contains('.')) AddRule(_block, host, new Rule(null, FilterConditions.None));
            return;
        }

        // Cosmetic
        var hideIdx = line.IndexOf("##", StringComparison.Ordinal);
        var exIdx = line.IndexOf("#@#", StringComparison.Ordinal);
        if (exIdx >= 0)
        {
            var sel = line[(exIdx + 3)..];
            foreach (var d in SplitDomains(line[..exIdx])) _siteHideExceptions.Add(d + "##" + sel);
            if (exIdx == 0) _genericHide.Remove(sel);
            return;
        }
        if (hideIdx >= 0)
        {
            var sel = line[(hideIdx + 2)..];
            if (sel.Length == 0 || sel.StartsWith('+') || sel.StartsWith('^') || sel.Contains(":-abp-") || sel.Contains(":has-text(")
                || sel.Contains(":xpath(") || sel.Contains(":style(") || sel.Contains(":matches-") || sel.Contains(":upward(")
                || sel.Contains(":remove(") || sel.Contains(":watch-attr(") || sel.Contains(":min-text-length(")
                || sel.Contains(":others("))
                return; // procedural / scriptlet: unsupported
            var domains = line[..hideIdx];
            if (domains.Length == 0) _genericHide.Add(sel);
            else foreach (var d in SplitDomains(domains)) AddTo(_siteHide, d, sel);
            return;
        }
        if (line.Contains("#?#") || line.Contains("#$#") || line.Contains("#%#")) return;

        if (!AddNetworkRule(line)) SkippedCount++;
    }

    private bool AddNetworkRule(string line)
    {
        var isException = line.StartsWith("@@");
        if (isException) line = line[2..];
        if (!line.StartsWith("||")) return false;

        var when = FilterConditions.None;
        var dollar = line.LastIndexOf('$');
        if (dollar >= 0)
        {
            if (Conditions(line[(dollar + 1)..], isException) is not { } c) return false;
            when = c;
            line = line[..dollar];
        }

        var body = line[2..];
        var end = body.IndexOfAny(['^', '/', '*', '|', '?', ':']);
        var hostPart = end < 0 ? body : body[..end];
        if (hostPart.Length == 0 || hostPart.Contains('*') || !hostPart.Contains('.') || hostPart[^1] == '.') return false;

        string? path = null;
        if (end >= 0)
        {
            var rest = body[end..];
            if (rest.StartsWith('/'))
            {
                var stop = rest.IndexOfAny(['^', '*', '|', '$']);
                path = stop < 0 ? rest : rest[..stop];
                // Only a literal prefix can be represented. If anything follows it except a final wildcard,
                // separator or end anchor (e.g. "/*/wf/open?upn="), skip the rule: cutting it short would turn a
                // narrow rule into "block this whole host".
                if (stop >= 0 && rest[stop..].TrimEnd('*', '^', '|').Length > 0) return false;
                if (path == "/") path = null;
            }
            else if (rest[0] is not ('^' or '|')) return false; // host wildcards / ports: skip
            else if (rest.Length > 1 && rest[1..].TrimEnd('|', '^').Length > 0) return false; // ^ followed by more pattern: skip
        }

        AddRule(isException ? _allow : _block, hostPart.ToLowerInvariant(), new Rule(path, when));
        return true;
    }

    private FilterConditions? Conditions(string options, bool isException)
    {
        var key = isException ? "@" + options : options;
        if (!_conditions.TryGetValue(key, out var c)) _conditions[key] = c = FilterConditions.Parse(options, isException);
        return c;
    }

    private static IEnumerable<string> SplitDomains(string list) =>
        list.Split(',').Select(d => d.Trim().ToLowerInvariant()).Where(d => d.Length > 0 && !d.StartsWith('~'));

    private void AddRule(Dictionary<string, List<Rule>> map, string host, Rule rule)
    {
        if (map == _block) NetworkRuleCount++; else ExceptionCount++;
        if (!map.TryGetValue(host, out var list)) map[host] = list = [];
        list.Add(rule);
    }

    private static void AddTo(Dictionary<string, List<string>> map, string key, string value)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = [];
        list.Add(value);
    }

    /// <summary>Should a request to <paramref name="requestUrl"/>, made by a page on <paramref name="pageHost"/>, be blocked?</summary>
    public bool ShouldBlock(string requestUrl, string? pageHost, RequestType type = RequestType.Other)
    {
        if (!Uri.TryCreate(requestUrl, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme is not ("http" or "https" or "ws" or "wss")) return false;
        // Path *and* query: filter paths may contain a literal '?' (e.g. "||track.test/p?id=").
        var (host, path) = (uri.Host, uri.PathAndQuery);
        var thirdParty = pageHost is null || !SameSite(host, pageHost);
        return Matches(_block, host, path, type, pageHost, thirdParty) && !Matches(_allow, host, path, type, pageHost, thirdParty);
    }

    private static bool Matches(Dictionary<string, List<Rule>> map, string host, string path, RequestType type, string? pageHost, bool thirdParty)
    {
        foreach (var candidate in Suffixes(host))
        {
            if (!map.TryGetValue(candidate, out var rules)) continue;
            foreach (var r in rules)
                if ((r.PathPrefix is null || path.StartsWith(r.PathPrefix, StringComparison.OrdinalIgnoreCase)) && r.When.Allow(type, pageHost, thirdParty))
                    return true;
        }
        return false;
    }

    /// <summary>Whether an exception turns off this kind of element hiding on a site (only those for the whole site count).</summary>
    private bool IsHidingOff(string host, RequestType kind) => Matches(_allow, host, "/", kind, host, thirdParty: false);

    /// <summary>"a.b.example.com" → a.b.example.com, b.example.com, example.com, com</summary>
    internal static IEnumerable<string> Suffixes(string host)
    {
        host = host.TrimEnd('.');
        var i = 0;
        while (true)
        {
            yield return host[i..];
            var dot = host.IndexOf('.', i);
            if (dot < 0) yield break;
            i = dot + 1;
        }
    }

    /// <summary>Rough same-site check: hosts share their last two labels (or one contains the other).</summary>
    public static bool SameSite(string a, string b)
    {
        a = a.ToLowerInvariant(); b = b.ToLowerInvariant();
        if (a == b || a.EndsWith("." + b) || b.EndsWith("." + a)) return true;
        return LastLabels(a, 2) == LastLabels(b, 2) && LastLabels(a, 2).Length > 0 && !IsTwoPartTld(LastLabels(a, 2));
    }

    private static string LastLabels(string host, int n)
    {
        var parts = host.Split('.');
        return parts.Length < n ? host : string.Join('.', parts[^n..]);
    }

    private static bool IsTwoPartTld(string s) =>
        s is "co.uk" or "com.au" or "co.jp" or "com.br" or "co.in" or "com.cn" or "co.nz" or "com.eg" or "com.tr" or "org.uk";

    /// <summary>CSS that hides ad elements on <paramref name="host"/>. Empty if nothing applies.</summary>
    public string CosmeticCss(string host)
    {
        var selectors = new List<string>(_genericHide.Count + 16);
        if (IsHidingOff(host, RequestType.ElementHiding)) return "";
        if (!IsHidingOff(host, RequestType.GenericHiding))
            foreach (var s in _genericHide)
                if (!IsExcepted(host, s)) selectors.Add(s);
        foreach (var candidate in Suffixes(host))
            if (_siteHide.TryGetValue(candidate, out var list))
                foreach (var s in list)
                    if (!IsExcepted(host, s)) selectors.Add(s);
        if (selectors.Count == 0) return "";

        // Chunk so one bad selector only disables its own group.
        var sb = new StringBuilder();
        foreach (var chunk in selectors.Chunk(200))
            sb.Append(string.Join(",\n", chunk)).Append("{display:none!important}\n");
        return sb.ToString();
    }

    private bool IsExcepted(string host, string selector)
    {
        if (_siteHideExceptions.Count == 0) return false;
        foreach (var c in Suffixes(host))
            if (_siteHideExceptions.Contains(c + "##" + selector)) return true;
        return false;
    }
}
