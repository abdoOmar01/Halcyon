using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Halcyon.Core;

/// <summary>A bookmark or folder, for import and export. A folder has no URL.</summary>
public sealed class BookmarkNode
{
    public string Title { get; set; } = "";
    public string? Url { get; set; }
    /// <summary>When it was added, in Unix milliseconds; 0 if unknown.</summary>
    public long Added { get; set; }
    /// <summary>The other browser's bookmarks bar (its contents go to the top of an import).</summary>
    public bool IsToolbar { get; set; }
    public List<BookmarkNode> Children { get; } = [];
    public bool IsFolder => Url is null;

    public static BookmarkNode Folder(string title, long added = 0) => new() { Title = title, Added = added };
    public static BookmarkNode Link(string title, string url, long added = 0) => new() { Title = title, Url = url, Added = added };

    public int CountLinks() => IsFolder ? Children.Sum(c => c.CountLinks()) : 1;

    /// <summary>
    /// Addresses a bookmark may have: web, FTP and file. Others (javascript: bookmarklets, place: queries, data:)
    /// are left out of imports, so an imported file can't slip in a script that runs when clicked.
    /// </summary>
    public static bool IsImportable(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "ftp" or "file";

    public static bool IsWebAddress(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";

    /// <summary>
    /// The import as it should land in Halcyon: the bookmarks bar's contents first, then the other top-level items.
    /// </summary>
    public BookmarkNode HoistToolbar()
    {
        var root = Folder(Title, Added);
        foreach (var c in Children.Where(c => c.IsToolbar)) root.Children.AddRange(c.Children);
        root.Children.AddRange(Children.Where(c => !c.IsToolbar));
        return root;
    }
}

/// <summary>
/// The Netscape bookmark file (bookmarks.html) that every browser imports and exports.
/// </summary>
public static partial class BookmarkHtml
{
    private const int MaxDepth = 64;

    /// <summary>
    /// A bookmarks file for Halcyon's bookmarks: <paramref name="bar"/>'s contents go in a "Bookmarks bar" folder
    /// marked as the toolbar, so other browsers put them on their bar.
    /// </summary>
    public static string Write(BookmarkNode bar)
    {
        var sb = new StringBuilder("""
            <!DOCTYPE NETSCAPE-Bookmark-file-1>
            <!-- This is an automatically generated file.
                 It will be read and overwritten.
                 DO NOT EDIT! -->
            <META HTTP-EQUIV="Content-Type" CONTENT="text/html; charset=UTF-8">
            <TITLE>Bookmarks</TITLE>
            <H1>Bookmarks</H1>
            <DL><p>

            """.Replace("\r\n", "\n"));
        sb.Append($"    <DT><H3 ADD_DATE=\"{Seconds(bar.Added)}\" LAST_MODIFIED=\"0\" PERSONAL_TOOLBAR_FOLDER=\"true\">Bookmarks bar</H3>\n");
        WriteList(sb, bar, 1);
        sb.Append("</DL><p>\n");
        return sb.ToString();
    }

    private static void WriteList(StringBuilder sb, BookmarkNode folder, int depth)
    {
        var pad = new string(' ', depth * 4);
        sb.Append(pad).Append("<DL><p>\n");
        foreach (var c in folder.Children)
        {
            if (c.IsFolder)
            {
                sb.Append(pad).Append($"    <DT><H3 ADD_DATE=\"{Seconds(c.Added)}\" LAST_MODIFIED=\"0\">{Enc(c.Title)}</H3>\n");
                WriteList(sb, c, depth + 1);
            }
            else sb.Append(pad).Append($"    <DT><A HREF=\"{Enc(c.Url!)}\" ADD_DATE=\"{Seconds(c.Added)}\">{Enc(c.Title)}</A>\n");
        }
        sb.Append(pad).Append("</DL><p>\n");
    }

    private static long Seconds(long ms) => ms > 0 ? ms / 1000 : 0;
    private static string Enc(string s) => WebUtility.HtmlEncode(s);

    /// <summary>
    /// Reads a bookmarks file from any browser. Returns its tree (the other browser's bar is marked
    /// <see cref="BookmarkNode.IsToolbar"/>) and how many entries were left out (scripts and other non-web addresses).
    /// </summary>
    public static (BookmarkNode Root, int Skipped) Parse(string html)
    {
        var root = BookmarkNode.Folder("Bookmarks");
        var stack = new Stack<BookmarkNode>();
        stack.Push(root);
        BookmarkNode? pendingFolder = null; // an <H3> whose <DL> hasn't opened yet
        var skipped = 0;
        var pos = 0;
        for (var m = Tag().Match(html, pos); m.Success; m = Tag().Match(html, pos))
        {
            pos = m.Index + m.Length;
            var tag = m.Groups["tag"].Value.ToLowerInvariant();
            if (m.Groups["close"].Success)
            {
                if (tag == "dl" && stack.Count > 1) stack.Pop();
                continue;
            }
            switch (tag)
            {
                case "dl":
                    // A folder's list; a stray list (or the file's outer one) belongs to the current folder.
                    stack.Push(pendingFolder is not null && stack.Count < MaxDepth ? pendingFolder : stack.Peek());
                    pendingFolder = null;
                    break;
                case "h3":
                {
                    var (text, end) = Inner(html, pos, "</h3>");
                    pos = end;
                    var attrs = Attributes(m.Groups["attrs"].Value);
                    var folder = BookmarkNode.Folder(text, Millis(attrs));
                    folder.IsToolbar = attrs.ContainsKey("personal_toolbar_folder");
                    stack.Peek().Children.Add(folder);
                    pendingFolder = folder;
                    break;
                }
                case "a":
                {
                    var (text, end) = Inner(html, pos, "</a>");
                    pos = end;
                    var attrs = Attributes(m.Groups["attrs"].Value);
                    var url = attrs.GetValueOrDefault("href", "").Trim();
                    if (BookmarkNode.IsImportable(url)) stack.Peek().Children.Add(BookmarkNode.Link(text.Length > 0 ? text : url, url, Millis(attrs)));
                    else skipped++;
                    pendingFolder = null;
                    break;
                }
            }
        }
        return (root, skipped);
    }

    private static (string Text, int End) Inner(string html, int from, string closing)
    {
        var end = html.IndexOf(closing, from, StringComparison.OrdinalIgnoreCase);
        if (end < 0) end = html.Length;
        var text = WebUtility.HtmlDecode(Markup().Replace(html[from..end], "")).Trim();
        return (Regex.Replace(text, @"\s+", " "), Math.Min(html.Length, end + closing.Length));
    }

    private static Dictionary<string, string> Attributes(string s)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match a in Attr().Matches(s))
            d[a.Groups[1].Value.ToLowerInvariant()] = WebUtility.HtmlDecode(a.Groups[2].Success ? a.Groups[2].Value : a.Groups[3].Success ? a.Groups[3].Value : a.Groups[4].Value);
        return d;
    }

    private static long Millis(Dictionary<string, string> attrs) =>
        long.TryParse(attrs.GetValueOrDefault("add_date"), out var s) && s > 0 && s < 100_000_000_000 ? s * 1000 : 0;

    [GeneratedRegex(@"<(?<close>/)?(?<tag>dl|h3|a)\b(?<attrs>[^>]*)>", RegexOptions.IgnoreCase)]
    private static partial Regex Tag();

    [GeneratedRegex(@"([\w-]+)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))")]
    private static partial Regex Attr();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Markup();
}
