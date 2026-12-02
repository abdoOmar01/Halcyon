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

/// <summary>Maps friendly halcyon:// addresses to the virtual host that serves the bundled HTML pages.</summary>
public static class InternalPages
{
    public const string Host = "halcyon.local";
    public const string Origin = "https://" + Host + "/";
    public const string NewTabDisplay = "halcyon://newtab";
    public static readonly string[] Names = ["newtab", "history", "bookmarks", "downloads", "settings", "reader", "passwords"];

    public static string Url(string name) => $"{Origin}{name}.html";

    public static bool TryMap(string input, out string url)
    {
        url = "";
        // surf:// is the name this browser had before; old habits and bookmarks keep working.
        var prefix = new[] { "halcyon://", "surf://" }.FirstOrDefault(x => input.StartsWith(x, StringComparison.OrdinalIgnoreCase));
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
        if (!url.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) return false;
        var path = url[Origin.Length..];
        var query = "";
        var cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0) { query = path[cut..]; path = path[..cut]; }
        if (!path.EndsWith(".html")) return false;
        display = "halcyon://" + path[..^5];
        if (query.IndexOf('#') is >= 0 and var h && h < query.Length - 1 && TryMap(display + query[h..], out _)) display += query[h..]; // keep the section

        // Reader view shows the article's own address, like other browsers.
        if (path == "reader.html" && query.StartsWith("?url=", StringComparison.Ordinal))
        {
            var source = Uri.UnescapeDataString(query[5..].Split('&', '#')[0]);
            if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                display = source;
        }
        return true;
    }

    /// <summary>"settings" for https://halcyon.local/settings.html?x — or null if this isn't a known internal page.</summary>
    public static string? PageName(string? url)
    {
        if (!IsInternal(url)) return null;
        var path = url![Origin.Length..];
        var cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0) path = path[..cut];
        if (!path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) return null;
        var name = path[..^5].ToLowerInvariant();
        return Names.Contains(name) ? name : null;
    }

    public static bool IsInternal(string? url) =>
        url is not null && url.StartsWith(Origin, StringComparison.OrdinalIgnoreCase);
}
