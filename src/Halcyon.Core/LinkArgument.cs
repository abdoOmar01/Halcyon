namespace Halcyon.Core;

/// <summary>
/// The address Halcyon was started with. Windows hands over links and web files as <c>--open-link "address"</c> (see
/// DefaultBrowser). Any app or website can cause that, so such an address is held to what a link may be, and nothing
/// after it counts as an option. A plain <c>Halcyon.exe address</c>, typed or from a shortcut, takes what the address bar does.
/// </summary>
public static class LinkArgument
{
    public const string Option = "--open-link";

    /// <summary>Started by Windows to open a link: only the address in it matters, whatever else is there.</summary>
    public static bool IsLink(IReadOnlyList<string> args) => args.Count > 0 && args[0] == Option;

    /// <summary>What to open; null for nothing, or for a link that isn't allowed.</summary>
    public static string? From(IReadOnlyList<string> args) =>
        IsLink(args) ? (args.Count > 1 ? Accept(args[1]) : null) : args.FirstOrDefault(a => !a.StartsWith('-'));

    /// <summary>
    /// Websites and web pages saved on this PC. Not halcyon:// (settings, passwords), scripts, other files, or files on
    /// another computer, which Windows would sign in to.
    /// </summary>
    private static string? Accept(string link)
    {
        if (link.Any(char.IsControl) || !Uri.TryCreate(link.Trim(), UriKind.Absolute, out var u)) return null;
        var allowed = u.Scheme is "http" or "https" ? u.Host.Length > 0
            : u.IsFile && !u.IsUnc && u.Host.Length == 0 && Path.GetExtension(u.LocalPath).ToLowerInvariant() is ".htm" or ".html";
        // The old address of Halcyon's own pages (https://halcyon.local/…) still leads to them.
        return allowed && InternalPages.FromLegacy(u.AbsoluteUri) == u.AbsoluteUri ? u.AbsoluteUri : null;
    }
}
