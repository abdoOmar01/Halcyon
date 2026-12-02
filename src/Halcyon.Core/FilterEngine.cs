using System.Text;

namespace Halcyon.Core;

/// <summary>
/// A deliberately small ad/tracker blocker. It understands the parts of the Adblock Plus syntax
/// that give most of the benefit for very little cost:
///   ||host^ and ||host/path       network rules (host + subdomains, optional path prefix)
///   @@||host^                     exceptions
///   $third-party                  only block when the request host differs from the page host
///   ##selector                    generic element hiding
///   example.com##selector         site-specific element hiding
///   0.0.0.0 host / 127.0.0.1 host hosts-file lines
/// Anything else (regexes, wildcard paths, $domain=, scriptlets, ...) is skipped rather than guessed at.
/// Lookups walk the host's parent domains, so a check is O(number of labels).
/// </summary>
public sealed class FilterEngine
{
    private readonly Dictionary<string, List<Rule>> _block = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Rule>> _allow = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _genericHide = [];
    private readonly Dictionary<string, List<string>> _siteHide = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _siteHideExceptions = []; // "host##selector" from #@#

    private readonly record struct Rule(string? PathPrefix, bool ThirdPartyOnly);

    public int NetworkRuleCount { get; private set; }
    public int CosmeticRuleCount => _genericHide.Count + _siteHide.Values.Sum(l => l.Count);

    private static readonly HashSet<string> UnsupportedOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "domain", "popup", "csp", "redirect", "redirect-rule", "removeparam", "badfilter", "header",
        "permissions", "replace", "urltransform", "important", "match-case", "~third-party", "1p", "first-party",
        "document", "doc", "elemhide", "generichide", "genericblock", "specifichide", "rewrite", "denyallow", "to",
        "method", "strict1p", "strict3p", "urlskip", "cname",
    };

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
            if (host is not ("localhost" or "0.0.0.0" or "") && host.Contains('.')) AddRule(_block, host, new Rule(null, false));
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

        // Network
        var isException = line.StartsWith("@@");
        if (isException) line = line[2..];
        if (!line.StartsWith("||")) return;

        var thirdParty = false;
        var dollar = line.IndexOf('$');
        if (dollar >= 0)
        {
            foreach (var opt in line[(dollar + 1)..].Split(','))
            {
                var name = opt.Split('=')[0].Trim();
                if (name.Equals("third-party", StringComparison.OrdinalIgnoreCase) || name == "3p") thirdParty = true;
                else if (UnsupportedOptions.Contains(name)) return;
                // resource-type options (script, image, xhr, ...) are treated as "any type": slightly broader, never narrower.
            }
            line = line[..dollar];
        }

        var body = line[2..];
        var end = body.IndexOfAny(['^', '/', '*', '|', '?', ':']);
        var hostPart = end < 0 ? body : body[..end];
        if (hostPart.Length == 0 || hostPart.Contains('*') || !hostPart.Contains('.')) return;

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
                if (stop >= 0 && rest[stop..].TrimEnd('*', '^', '|').Length > 0) return;
                if (path == "/") path = null;
            }
            else if (rest[0] is not ('^' or '|')) return; // host wildcards / ports: skip
            else if (rest.Length > 1 && rest[1..].TrimEnd('|', '^').Length > 0) return; // ^ followed by more pattern: skip
        }

        AddRule(isException ? _allow : _block, hostPart.ToLowerInvariant(), new Rule(path, thirdParty));
    }

    private static IEnumerable<string> SplitDomains(string list) =>
        list.Split(',').Select(d => d.Trim().ToLowerInvariant()).Where(d => d.Length > 0 && !d.StartsWith('~'));

    private void AddRule(Dictionary<string, List<Rule>> map, string host, Rule rule)
    {
        if (map == _block) NetworkRuleCount++;
        if (!map.TryGetValue(host, out var list)) map[host] = list = [];
        list.Add(rule);
    }

    private static void AddTo(Dictionary<string, List<string>> map, string key, string value)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = [];
        list.Add(value);
    }

    /// <summary>Should a request to <paramref name="requestUrl"/>, made by a page on <paramref name="pageHost"/>, be blocked?</summary>
    public bool ShouldBlock(string requestUrl, string? pageHost)
    {
        if (!Uri.TryCreate(requestUrl, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme is not ("http" or "https" or "ws" or "wss")) return false;
        // Path *and* query: filter paths may contain a literal '?' (e.g. "||track.test/p?id=").
        return ShouldBlock(uri.Host, uri.PathAndQuery, pageHost);
    }

    public bool ShouldBlock(string host, string path, string? pageHost)
    {
        var thirdParty = pageHost is null || !SameSite(host, pageHost);
        return Matches(_block, host, path, thirdParty) && !Matches(_allow, host, path, thirdParty);
    }

    private static bool Matches(Dictionary<string, List<Rule>> map, string host, string path, bool thirdParty)
    {
        foreach (var candidate in Suffixes(host))
        {
            if (!map.TryGetValue(candidate, out var rules)) continue;
            foreach (var r in rules)
            {
                if (r.ThirdPartyOnly && !thirdParty) continue;
                if (r.PathPrefix is null || path.StartsWith(r.PathPrefix, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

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
