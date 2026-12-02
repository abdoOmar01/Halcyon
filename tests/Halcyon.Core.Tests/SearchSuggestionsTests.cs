using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class SearchSuggestionsTests
{
    [Fact]
    public void ReadsGoogleReplies() =>
        Assert.Equal(["weather", "weather tomorrow", "weather cairo"],
            SearchSuggestions.Parse("""["weather",["weather","weather tomorrow","weather cairo"],[],{"google:suggesttype":["QUERY","QUERY","QUERY"]}]"""));

    [Fact]
    public void ReadsDuckDuckGoAndBingReplies()
    {
        Assert.Equal(["halcyon days", "halcyon"], SearchSuggestions.Parse("""["halcyon",["halcyon days","halcyon"]]"""));
        Assert.Equal(["aero glass"], SearchSuggestions.Parse("""["aero",["aero glass"],[],[]]"""));
    }

    [Fact]
    public void KeepsNonAsciiAndDropsDuplicatesAndBlanks() =>
        Assert.Equal(["طقس القاهرة", "Café"], SearchSuggestions.Parse("""["x",["طقس القاهرة","","Café","café"," "]]"""));

    [Fact]
    public void CapsTheList() =>
        Assert.Equal(SearchSuggestions.Max, SearchSuggestions.Parse("[\"q\",[" + string.Join(",", Enumerable.Range(0, 20).Select(i => $"\"s{i}\"")) + "]]").Count);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<html>")]
    [InlineData("""{"q":1}""")]
    [InlineData("""["q"]""")]
    [InlineData("""["q",[1,2]]""")]
    public void JunkGivesNothing(string? json) => Assert.Empty(SearchSuggestions.Parse(json));

    [Fact]
    public void EveryEngineButStartpageHasSuggestions()
    {
        foreach (var e in SearchEngine.All)
        {
            var url = SearchSuggestions.Url(e, "a b&c");
            if (e.Name == "Startpage") Assert.Null(url);
            else Assert.Contains("a%20b%26c", url);
        }
    }
}
