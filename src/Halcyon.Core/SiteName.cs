using System.Text.RegularExpressions;

namespace Halcyon.Core;

/// <summary>The name people know a site by, for its letter icon. Halcyon's own pages do the same in halcyon.js (<c>siteName</c>).</summary>
public static partial class SiteName
{
    [GeneratedRegex(@"^(www\d?|m|mobile|amp|[a-z]{2}|[a-z]{2}-[a-z]{2,4})$", RegexOptions.IgnoreCase)]
    private static partial Regex Prefix();

    [GeneratedRegex(@"^(com?|org|net|gov|edu|ac|or|ne|go|gob)$", RegexOptions.IgnoreCase)]
    private static partial Regex Suffix();

    /// <summary>"wikipedia.org" for en.m.wikipedia.org, but all of bt.co.uk.</summary>
    public static string Of(string host)
    {
        var parts = host.Split('.');
        var i = 0;
        for (; parts.Length - i > 2 && Prefix().IsMatch(parts[i]); i++)
            if (parts.Length - i == 3 && Suffix().IsMatch(parts[i + 1])) break;
        return string.Join('.', parts[i..]);
    }
}
