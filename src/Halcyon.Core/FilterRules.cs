namespace Halcyon.Core;

/// <summary>What a request is for, as filter rules name it ($script, $image, ...). The last three aren't requests.</summary>
[Flags]
public enum RequestType
{
    Other = 1, Script = 2, Image = 4, Stylesheet = 8, XHR = 16, Subdocument = 32, Media = 64, Font = 128, WebSocket = 256, Ping = 512, Object = 1024,
    /// <summary>What a rule without types applies to.</summary>
    Any = 2047,
    /// <summary>A new window. Only rules that say $popup apply to it.</summary>
    Popup = 2048,
    /// <summary>Exceptions that turn off element hiding on a page: all of it, or the rules that aren't for that site.</summary>
    ElementHiding = 4096, GenericHiding = 8192,
}

/// <summary>A rule's options: when it applies. Rules with the same options share one.</summary>
internal sealed class FilterConditions
{
    public static readonly FilterConditions None = new();

    private RequestType _types = RequestType.Any;
    private bool? _thirdParty;
    private string[] _only = [], _except = [];

    /// <summary>Null if there's an option Halcyon doesn't know: the rule is skipped then, not guessed at.</summary>
    public static FilterConditions? Parse(string options, bool isException)
    {
        var c = new FilterConditions();
        RequestType only = 0, except = 0;
        foreach (var option in options.Split(','))
        {
            var o = option.Trim().ToLowerInvariant();
            if (o.StartsWith("domain=") || o.StartsWith("from="))
            {
                if (!c.ReadDomains(o[(o.IndexOf('=') + 1)..])) return null;
                continue;
            }
            switch (o)
            {
                case "third-party" or "3p" or "~first-party" or "~1p": c._thirdParty = true; continue;
                case "~third-party" or "~3p" or "first-party" or "1p": c._thirdParty = false; continue;
                case "": return null;
            }
            var not = o[0] == '~';
            if (TypeOf(not ? o[1..] : o) is not { } type) return null;
            if (type > RequestType.Popup && (not || !isException)) return null;
            if (not) except |= type; else only |= type;
        }
        if (only != 0 || except != 0) c._types = (only != 0 ? only : RequestType.Any) & ~except;
        return c._types == 0 ? null : c;
    }

    private static RequestType? TypeOf(string name) => name switch
    {
        "script" => RequestType.Script,
        "image" or "img" => RequestType.Image,
        "stylesheet" or "css" => RequestType.Stylesheet,
        "xmlhttprequest" or "xhr" => RequestType.XHR,
        "subdocument" or "frame" => RequestType.Subdocument,
        "media" => RequestType.Media,
        "font" => RequestType.Font,
        "websocket" => RequestType.WebSocket,
        "ping" or "beacon" => RequestType.Ping,
        "object" => RequestType.Object,
        "other" => RequestType.Other,
        "popup" => RequestType.Popup,
        "elemhide" or "ehide" => RequestType.ElementHiding,
        "generichide" or "ghide" => RequestType.GenericHiding,
        _ => null,
    };

    private bool ReadDomains(string list)
    {
        List<string> only = [], except = [];
        foreach (var entry in list.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var not = entry[0] == '~';
            var domain = not ? entry[1..] : entry;
            // "google.*" and regexes: leaving out a site the rule is for makes it narrower; leaving out one it isn't for would make it wider.
            if (domain.Length == 0 || domain.Contains('*') || domain.Contains('/')) { if (not) return false; continue; }
            (not ? except : only).Add(domain);
        }
        (_only, _except) = ([.. only], [.. except]);
        return only.Count + except.Count > 0 && (only.Count > 0 || !list.Split('|').Any(d => d.Length > 0 && d[0] != '~'));
    }

    public bool Allow(RequestType type, string? pageHost, bool thirdParty) => MayAllow(type, thirdParty) && AllowPage(pageHost);

    /// <summary>The quick half of <see cref="Allow"/>: false when no page would make a difference.</summary>
    public bool MayAllow(RequestType type, bool thirdParty) =>
        (_types & type) != 0 && (_thirdParty is not { } third || third == thirdParty);

    /// <summary>Whether it's only for certain sites.</summary>
    public bool NamesSites => _only.Length > 0;

    /// <summary>The closest domain named decides: "a.com|~shop.a.com" is a.com without its shop.</summary>
    private bool AllowPage(string? host)
    {
        if (_only.Length == 0 && _except.Length == 0) return true;
        var named = host is null ? 0 : Closest(_only, host);
        var excluded = host is null ? 0 : Closest(_except, host);
        return named > excluded || (named == 0 && excluded == 0 && _only.Length == 0);
    }

    private static int Closest(string[] domains, string host)
    {
        var best = 0;
        foreach (var d in domains)
            if (d.Length > best && host.EndsWith(d, StringComparison.OrdinalIgnoreCase)
                && (host.Length == d.Length || host[host.Length - d.Length - 1] == '.')) best = d.Length;
        return best;
    }
}
