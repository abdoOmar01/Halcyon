using System.IO;
using Halcyon.App.Services;

namespace Halcyon.App.Browser;

/// <summary>
/// Reader view: Mozilla's Readability (Apache-2.0, Pages/vendor) runs inside the page to pull out the article;
/// halcyon://reader then shows it in Aero styling. The scripts run in an IIFE that shadows <c>module</c>, so they
/// leave no globals behind on the site.
/// </summary>
internal static class Reader
{
    private static string? _probe, _extract;

    private static string Vendor(string file) => File.ReadAllText(Path.Combine(AppServices.PagesFolder, "vendor", file));

    /// <summary>Cheap check (runs after each page load): does this page look like an article?</summary>
    public static string ProbeScript => _probe ??= $$"""
        (() => { const module = undefined;
        {{Vendor("Readability-readerable.js")}}
        try { return isProbablyReaderable(document); } catch { return false; } })()
        """;

    /// <summary>Extracts the article from a clone of the document (the live page is untouched).</summary>
    public static string ExtractScript => _extract ??= $$"""
        (() => { const module = undefined;
        {{Vendor("Readability.js")}}
        try {
          const a = new Readability(document.cloneNode(true)).parse();
          return a && a.content ? {
            title: a.title, byline: a.byline, siteName: a.siteName, excerpt: a.excerpt, content: a.content,
            lang: a.lang, dir: a.dir, publishedTime: a.publishedTime, length: a.length
          } : null;
        } catch { return null; } })()
        """;
}
