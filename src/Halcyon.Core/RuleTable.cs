namespace Halcyon.Core;

/// <summary>The address of a request, as rules look at it: lower case, without a fragment.</summary>
internal sealed class Address
{
    public string Url { get; }
    public string Host { get; }
    public int HostStart { get; }
    public int HostEnd { get; }
    /// <summary>Where the path starts, after a port if there is one. The query belongs to it: rules may contain a '?'.</summary>
    public int PathStart { get; }

    public Address(Uri uri)
    {
        var url = uri.AbsoluteUri.ToLowerInvariant();
        var hash = url.IndexOf('#');
        Url = hash < 0 ? url : url[..hash];
        HostStart = url.IndexOf("://", StringComparison.Ordinal) + 3;
        PathStart = Url.IndexOf('/', HostStart);
        if (PathStart < 0) PathStart = Url.Length;
        var at = Url.LastIndexOf('@', PathStart - 1, PathStart - HostStart); // name:password@
        if (at >= 0) HostStart = at + 1;
        var colon = Url[HostStart] == '[' ? -1 : Url.IndexOf(':', HostStart, PathStart - HostStart);
        HostEnd = colon < 0 ? PathStart : colon;
        Host = Url[HostStart..HostEnd].TrimEnd('.');
    }
}

/// <summary>Blocking rules, or exceptions, filed so that only a few have to be tried for each request.</summary>
internal sealed class RuleTable
{
    /// <param name="Path">What follows the host: a <see cref="UrlPattern"/>, a string it starts with, or null for anything. For rules without a host, the whole pattern.</param>
    private readonly record struct Rule(object? Path, FilterConditions When)
    {
        public bool Matches(Address a, RequestType type, string? pageHost, bool thirdParty) =>
            Path switch
            {
                null => true,
                string prefix => string.CompareOrdinal(a.Url, a.PathStart, prefix, 0, prefix.Length) == 0,
                UrlPattern pattern => When.MayAllow(type, thirdParty) && pattern.Matches(a.Url, a.HostStart, a.HostEnd),
                _ => false,
            } && When.Allow(type, pageHost, thirdParty);
    }

    private readonly Dictionary<string, List<Rule>> _byHost = [], _byWord = [];
    private readonly List<Rule> _rest = [];

    /// <summary>In nearly every address, so no help in telling them apart: used only if there's no other word.</summary>
    private static readonly HashSet<string> Common = ["http", "https", "www", "com", "net", "org", "js", "html", "php", "images", "img", "static", "assets", "cdn", "api", "v1", "v2", "1", "2", "0"];

    /// <param name="path">What the path starts with; null for anything.</param>
    public void Add(string host, string? path, FilterConditions when) => AddTo(_byHost, host, new Rule(path?.ToLowerInvariant(), when));

    public void Add(string host, UrlPattern afterHost, FilterConditions when) => AddTo(_byHost, host, new Rule(afterHost, when));

    public void Add(UrlPattern pattern, FilterConditions when)
    {
        var rule = new Rule(pattern, when);
        var word = pattern.Words().OrderBy(Common.Contains).ThenBy(w => _byWord.TryGetValue(w, out var there) ? there.Count : 0).ThenByDescending(w => w.Length).FirstOrDefault();
        if (word is null) _rest.Add(rule); else AddTo(_byWord, word, rule);
    }

    private static void AddTo(Dictionary<string, List<Rule>> map, string key, Rule rule)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new(1);
        list.Add(rule);
    }

    public bool Matches(Address a, RequestType type, string? pageHost, bool thirdParty)
    {
        var byHost = _byHost.GetAlternateLookup<ReadOnlySpan<char>>();
        for (var at = 0; ;)
        {
            if (byHost.TryGetValue(a.Host.AsSpan(at), out var rules) && Any(rules, a, type, pageHost, thirdParty)) return true;
            var dot = a.Host.IndexOf('.', at);
            if (dot < 0) break;
            at = dot + 1;
        }
        if (_byWord.Count > 0)
        {
            var byWord = _byWord.GetAlternateLookup<ReadOnlySpan<char>>();
            for (var i = 0; i < a.Url.Length;)
            {
                if (!char.IsAsciiLetterOrDigit(a.Url[i])) { i++; continue; }
                var from = i;
                while (i < a.Url.Length && char.IsAsciiLetterOrDigit(a.Url[i])) i++;
                if (byWord.TryGetValue(a.Url.AsSpan(from, i - from), out var rules) && Any(rules, a, type, pageHost, thirdParty)) return true;
            }
        }
        return Any(_rest, a, type, pageHost, thirdParty);
    }

    private static bool Any(List<Rule> rules, Address a, RequestType type, string? pageHost, bool thirdParty)
    {
        foreach (var rule in rules)
            if (rule.Matches(a, type, pageHost, thirdParty)) return true;
        return false;
    }

    /// <summary>How the rules without a host are spread, for checking that they stay cheap.</summary>
    internal (int Words, int Largest, int WithoutWord) Spread => (_byWord.Count, _byWord.Count == 0 ? 0 : _byWord.Values.Max(l => l.Count), _rest.Count);
}
