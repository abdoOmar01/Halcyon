using System.Net;
using System.Net.Sockets;

namespace Halcyon.Core;

public enum HttpsDecision
{
    /// <summary>Load it as it is: already secure, a local address, or a site you made an exception for.</summary>
    Allow,
    /// <summary>Try the same address over HTTPS instead.</summary>
    Upgrade,
    /// <summary>Plain HTTP that can't be upgraded (a non-standard port): show the warning instead of loading it.</summary>
    Warn,
}

/// <summary>
/// HTTPS-only mode: plain <c>http://</c> pages are loaded over HTTPS, or not at all unless you say so for that site.
/// Addresses on your own network (localhost, private IPs, <c>.local</c>, single-word intranet names) are left alone,
/// because they rarely have certificates and never cross the internet.
/// </summary>
public static class HttpsOnly
{
    public static HttpsDecision Decide(string url, Func<string, bool> isException)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp) return HttpsDecision.Allow;
        if (IsLocal(uri) || isException(HostKey(uri.Host))) return HttpsDecision.Allow;
        return uri.IsDefaultPort ? HttpsDecision.Upgrade : HttpsDecision.Warn;
    }

    /// <summary>The same address over HTTPS (port 80 becomes the default 443; any other port is kept).</summary>
    public static string Upgrade(string url)
    {
        var uri = new Uri(url);
        var b = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = uri.IsDefaultPort ? -1 : uri.Port };
        return b.Uri.AbsoluteUri;
    }

    /// <summary>
    /// Whether <paramref name="host"/> is covered by an exception: the site itself or any of its subdomains
    /// (allowing <c>example.com</c> also allows <c>www.example.com</c>, but not the other way round).
    /// </summary>
    public static bool IsExcepted(string host, IEnumerable<string> exceptions)
    {
        var h = HostKey(host);
        return exceptions.Any(e => h == e || h.EndsWith("." + e, StringComparison.Ordinal));
    }

    /// <summary>How exceptions are stored: the lower-case host, so <c>Example.com</c> and <c>example.com</c> match.</summary>
    public static string HostKey(string host) => host.Trim().TrimEnd('.').ToLowerInvariant();

    private static readonly string[] LocalSuffixes = [".localhost", ".local", ".lan", ".home.arpa", ".internal", ".intranet", ".corp", ".home"];

    public static bool IsLocal(Uri uri)
    {
        var host = HostKey(uri.IdnHost).Trim('[', ']');
        if (host == "localhost" || LocalSuffixes.Any(host.EndsWith)) return true;
        if (IPAddress.TryParse(host, out var ip)) return IsPrivate(ip);
        return !host.Contains('.'); // a single-word name like "router" or "nas" is on your own network
    }

    /// <summary>An address on this PC itself (localhost, 127.0.0.1): unlike the rest of a network, nobody else can answer for it.</summary>
    public static bool IsThisPc(Uri uri)
    {
        var host = HostKey(uri.IdnHost).Trim('[', ']');
        return host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal) || IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip);
    }

    /// <summary>
    /// Is the site at this address surely the one it was before? Not on plain http, where anyone on the network can pretend to
    /// be it (another Wi-Fi's router has the same address as yours), except on this PC itself.
    /// </summary>
    public static bool IsProven(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp && IsThisPc(u));

    private static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal;
        var b = ip.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254)
            || (b[0] == 100 && b[1] is >= 64 and <= 127); // carrier-grade NAT, also used by VPNs like Tailscale
    }
}
