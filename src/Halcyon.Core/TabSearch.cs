using System.Globalization;
using System.Text;

namespace Halcyon.Core;

/// <summary>Finds an open tab by part of its title or address.</summary>
public static class TabSearch
{
    /// <summary>Enough of any title or address, and not megabytes of a data: address on every key you press.</summary>
    private const int MaxLength = 2000;

    /// <summary>
    /// Every word of the search has to be in the title or the address, in any order; capitals and accents don't matter.
    /// 0 is the best match (the title or the site starts with it), then 1 (each word starts a word there), then 2
    /// (anywhere). Null if it doesn't match, or there's nothing to search for.
    /// </summary>
    public static int? Rank(string search, string? title, string? url)
    {
        var words = Bare(Plain(search)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return null;
        var name = Plain(title);
        var address = Bare(Plain(Unescape(url)));

        if (!words.All(w => name.Contains(w, StringComparison.Ordinal) || address.Contains(w, StringComparison.Ordinal))) return null;
        var whole = string.Join(' ', words);
        if (name.StartsWith(whole, StringComparison.Ordinal) || address.StartsWith(whole, StringComparison.Ordinal)) return 0;
        return words.All(w => StartsAWord(name, w) || StartsAWord(address, w)) ? 1 : 2;
    }

    private static bool StartsAWord(string text, string word)
    {
        for (var i = text.IndexOf(word, StringComparison.Ordinal); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.Ordinal))
            if (i == 0 || !char.IsLetterOrDigit(text[i - 1])) return true;
        return false;
    }

    private static string Unescape(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        return Uri.UnescapeDataString(url.Length > MaxLength ? url[..MaxLength] : url);
    }

    /// <summary>An address without the part nobody searches for.</summary>
    private static string Bare(string address)
    {
        address = address.TrimStart();
        foreach (var scheme in (string[])["https://", "http://", InternalPages.Prefix])
            if (address.StartsWith(scheme, StringComparison.Ordinal)) { address = address[scheme.Length..]; break; }
        return address.StartsWith("www.", StringComparison.Ordinal) ? address[4..] : address;
    }

    /// <summary>Lower case, without accents.</summary>
    private static string Plain(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (text.Length > MaxLength) text = text[..MaxLength];
        if (!Ascii.IsValid(text))
        {
            var sb = new StringBuilder(text.Length);
            foreach (var rune in text.EnumerateRunes()) sb.Append(rune); // half a surrogate pair can't be normalized
            text = string.Concat(sb.ToString().Normalize(NormalizationForm.FormD)
                .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
        }
        return text.ToLowerInvariant();
    }
}
