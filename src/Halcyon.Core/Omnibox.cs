using System.Net;
using System.Text.RegularExpressions;

namespace Halcyon.Core;

/// <summary>Turns whatever the user typed into the address bar into a navigable URL.</summary>
public static partial class Omnibox
{
    public const string DefaultSearchTemplate = "https://duckduckgo.com/?q={0}";

    private static readonly string[] KnownSchemes =
        ["http", "https", "file", "about", "data", "view-source", "edge", "mailto"];

    [GeneratedRegex(@"^[a-z0-9-]+(\.[a-z0-9-]+)*\.[a-z]{2,63}(:\d{1,5})?([/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex HostLike();

    [GeneratedRegex(@"^localhost(:\d{1,5})?([/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Localhost();

    /// <summary>Returns the URL to navigate to, or null for blank input.</summary>
    public static string? Resolve(string? input, string searchTemplate = DefaultSearchTemplate)
    {
        var text = input?.Trim();
        if (string.IsNullOrEmpty(text)) return null;

        if (InternalPages.TryMap(text, out var internalUrl)) return internalUrl;

        // Explicit scheme: "https://x", "about:blank", "file:///C:/..."
        var colon = text.IndexOf(':');
        if (colon > 1 && !text.Contains(' '))
        {
            var scheme = text[..colon].ToLowerInvariant();
            if (KnownSchemes.Contains(scheme)) return text;
        }

        // Windows paths: C:\foo or \\server\share
        if (Regex.IsMatch(text, @"^[a-zA-Z]:\\") || text.StartsWith(@"\\"))
            return new Uri(text).AbsoluteUri;

        if (!text.Contains(' '))
        {
            if (Localhost().IsMatch(text)) return "http://" + text;

            var hostPart = text.Split('/', '?', '#')[0];
            var hostNoPort = StripPort(hostPart);
            if (IPAddress.TryParse(hostNoPort.Trim('[', ']'), out _) && hostNoPort.Contains('.') || hostNoPort.StartsWith('['))
                return "http://" + text;

            if (HostLike().IsMatch(text)) return "https://" + text;
        }

        return string.Format(searchTemplate, Uri.EscapeDataString(text));
    }

    private static string StripPort(string host)
    {
        if (host.StartsWith('[')) return host; // IPv6 literal
        var i = host.LastIndexOf(':');
        return i > 0 ? host[..i] : host;
    }

    /// <summary>What to show in the address bar for a given real URL.</summary>
    public static string Display(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        if (InternalPages.TryUnmap(url, out var pretty)) return pretty == InternalPages.NewTabDisplay ? "" : pretty;
        return url;
    }
}

/// <summary>
/// Halcyon's own pages live on their own <c>halcyon:</c> scheme, one origin per page like Chrome's chrome://settings/:
/// <c>halcyon://settings/</c>. The engine never treats them as websites, so SmartScreen, extensions and ad-block
/// styles leave them alone. The address bar shows them without the trailing slash.
/// </summary>
public static class InternalPages
{
    public const string Scheme = "halcyon";
    public const string Prefix = Scheme + "://";
    /// <summary>Where the pages used to be served (until 0.1.0). Stored addresses are moved over by <see cref="FromLegacy"/>.</summary>
    public const string LegacyOrigin = "https://halcyon.local/";
    public const string NewTabDisplay = "halcyon://newtab";
    public static readonly string[] Names = ["newtab", "history", "bookmarks", "downloads", "settings", "reader", "passwords", "welcome"];

    public static string Url(string name) => $"{Prefix}{name}/";

    /// <summary>What a page calls itself (its &lt;title&gt;), for a tab that hasn't loaded it yet.</summary>
    public static string Title(string? name) => name switch
    {
        "history" => "History",
        "bookmarks" => "Bookmarks",
        "downloads" => "Downloads",
        "settings" => "Settings",
        "reader" => "Reader view",
        "passwords" => "Passwords",
        "welcome" => "Welcome to Halcyon",
        _ => "New Tab",
    };

    public static bool TryMap(string input, out string url)
    {
        url = "";
        if (input.StartsWith(LegacyOrigin, StringComparison.OrdinalIgnoreCase))
        {
            url = FromLegacy(input);
            return url != input;
        }
        // surf:// is the name this browser had before; old habits and bookmarks keep working.
        var prefix = new[] { Prefix, "surf://" }.FirstOrDefault(x => input.StartsWith(x, StringComparison.OrdinalIgnoreCase));
        if (prefix is null) return false;
        var rest = input[prefix.Length..];
        // A section of the page (halcyon://settings#data): letters, digits, - and _ only.
        var fragment = "";
        if (rest.IndexOf('#') is >= 0 and var hash)
        {
            fragment = rest[hash..];
            rest = rest[..hash];
            if (!fragment[1..].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return false;
        }
        var name = rest.TrimEnd('/').ToLowerInvariant();
        if (!Names.Contains(name)) return false;
        url = Url(name) + (fragment.Length > 1 ? fragment : "");
        return true;
    }

    public static bool TryUnmap(string url, out string display)
    {
        display = "";
        if (!IsInternal(url)) return false;
        var (host, path, query) = Split(url);
        display = Prefix + host;
        if (query.IndexOf('#') is >= 0 and var h && h < query.Length - 1 && TryMap(display + query[h..], out _)) display += query[h..]; // keep the section

        // Reader view shows the article's own address, like other browsers.
        if (host == "reader" && path is ("" or "/") && query.StartsWith("?url=", StringComparison.Ordinal))
        {
            var source = Uri.UnescapeDataString(query[5..].Split('&', '#')[0]);
            if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                display = source;
        }
        return true;
    }

    /// <summary>"settings" for halcyon://settings/?x, or null if this isn't one of the pages (a file such as halcyon://settings/aero.css isn't).</summary>
    public static string? PageName(string? url)
    {
        if (!IsInternal(url)) return null;
        var (host, path, _) = Split(url!);
        return path is ("" or "/") && Names.Contains(host) ? host : null;
    }

    /// <summary>A javascript: address, also with the spaces and line breaks browsers skip in one ("java\nscript:").</summary>
    public static bool IsScript(string url) =>
        string.Concat(url.Where(c => c > ' ')).StartsWith("javascript:", StringComparison.OrdinalIgnoreCase);

    public static bool IsInternal(string? url) =>
        url is not null && url.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// An address from before the halcyon: scheme (https://halcyon.local/settings.html?x#y) as it is now
    /// (halcyon://settings/?x#y). Anything else comes back unchanged.
    /// </summary>
    public static string FromLegacy(string url)
    {
        if (!url.StartsWith(LegacyOrigin, StringComparison.OrdinalIgnoreCase)) return url;
        var path = url[LegacyOrigin.Length..];
        var cut = path.IndexOfAny(['?', '#']);
        var (file, rest) = cut >= 0 ? (path[..cut], path[cut..]) : (path, "");
        if (!file.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) return url;
        var name = file[..^5].ToLowerInvariant();
        return Names.Contains(name) ? Url(name) + rest : url;
    }

    /// <summary>halcyon://host/path?query#fragment → (host lower-cased, "/path", "?query#fragment").</summary>
    private static (string Host, string Path, string Query) Split(string url)
    {
        var rest = url[Prefix.Length..];
        var end = rest.IndexOfAny(['/', '?', '#']);
        var host = (end < 0 ? rest : rest[..end]).ToLowerInvariant();
        rest = end < 0 ? "" : rest[end..];
        var q = rest.IndexOfAny(['?', '#']);
        return q < 0 ? (host, rest, "") : (host, rest[..q], rest[q..]);
    }
}
