using System.Text.Json;

namespace Halcyon.Core;

/// <summary>Search engines' suggestion replies, in the OpenSearch shape: ["query", ["s1", "s2", …], …].</summary>
public static class SearchSuggestions
{
    public const int Max = 8;

    public static IReadOnlyList<string> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 2 || root[1].ValueKind != JsonValueKind.Array) return [];
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            foreach (var item in root[1].EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || item.GetString()?.Trim() is not { Length: > 0 } s || !seen.Add(s)) continue;
                list.Add(s);
                if (list.Count == Max) break;
            }
            return list;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The request URL for <paramref name="text"/>, or null if the engine has no suggestions.</summary>
    public static string? Url(SearchEngine engine, string text) =>
        engine.SuggestTemplate is { } t ? string.Format(t, Uri.EscapeDataString(text)) : null;
}
