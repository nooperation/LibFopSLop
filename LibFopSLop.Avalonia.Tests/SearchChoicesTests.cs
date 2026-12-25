using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SearchChoicesTests
{
    [Fact]
    public void OnlyRatingsTheResidentMaySeeAreAskedFor()
    {
        Assert.Equal(DirFindFlags.IncludePg, SearchChoices.RatingFlags(true, true, true, MaturityPreference.Pg));
        Assert.Equal(DirFindFlags.IncludePg | DirFindFlags.IncludeMature, SearchChoices.RatingFlags(true, true, true, MaturityPreference.Mature));
        Assert.Equal(DirFindFlags.IncludeAdult, SearchChoices.RatingFlags(false, false, true, MaturityPreference.Adult));
        Assert.Equal(0u, SearchChoices.RatingFlags(false, true, true, MaturityPreference.Pg));
    }

    [Fact]
    public void RowsAreOrderedAndEqualOnesStayAsTheyCame()
    {
        object[] rows =
        [
            new DirectoryGroup(Guid.NewGuid(), "beta", 5, 0),
            new DirectoryGroup(Guid.NewGuid(), "Alpha", 20, 0),
            new DirectoryGroup(Guid.NewGuid(), "gamma", 5, 0),
        ];

        Assert.Same(rows, Sort(SearchOrder.AsReceived));
        Assert.Equal([rows[1], rows[0], rows[2]], Sort(SearchOrder.Name));
        Assert.Equal([rows[1], rows[0], rows[2]], Sort(SearchOrder.MostFirst));
        Assert.Equal([rows[0], rows[2], rows[1]], Sort(SearchOrder.LeastFirst));

        IReadOnlyList<object> Sort(SearchOrder order) => SearchChoices.Sort(rows, order, static row => ((DirectoryGroup)row).Name, static row => row);
    }

    [Fact]
    public void EveryKindIsMeasuredByWhatItsRowSays()
    {
        Assert.Equal(12.5, SearchChoices.Measure(new DirectoryPlace(Guid.Empty, "x", false, false, 12.5f, 0)));
        Assert.Equal(99, SearchChoices.Measure(new DirectoryEvent(Guid.Empty, "x", 1, "", 99, 0, 0)));
        Assert.Equal(50, SearchChoices.Measure(new DirectoryClassified(Guid.Empty, "x", 0, default, default, 50, 0)));
        Assert.Equal(0, SearchChoices.Measure("person"));
    }

    [Fact]
    public void TheOrdersOfABoxMatchTheirNumbers()
    {
        foreach (var category in Enum.GetValues<SearchCategory>())
        {
            var orders = SearchViewModel.OrdersFor(category);
            Assert.Equal("By name", orders[(int)SearchOrder.Name]);
            Assert.InRange(orders.Count, 2, (int)SearchOrder.LeastFirst + 1);
        }
    }

    [Fact]
    public void AnyCategoryIsFirstAndOnce()
    {
        Assert.Equal([new(0, "Any category"), new(3, "Music")], SearchChoices.Topics([(0, "Any"), (3, "Music")]));
        Assert.Equal(-1, SearchChoices.PlaceTopics[0].Id);
        Assert.Equal(SearchChoices.PlaceTopics.Count, SearchChoices.PlaceTopics.DistinctBy(static topic => topic.Id).Count());
    }

    [Theory]
    [InlineData("hello there", "> Ann: hello there")]
    [InlineData("/me waves", "> Ann waves")]
    [InlineData("/me's hat falls", "> Ann's hat falls")]
    [InlineData("one\n\n two\r\nthree", "> Ann: one two three")]
    [InlineData("/men at work", "> Ann: /men at work")]
    public void AQuoteIsOneLine(string text, string expected)
    {
        Assert.Equal(expected, ChatQuote.Of("Ann", text));
    }

    [Fact]
    public void ALongQuoteIsCutBetweenCharacters()
    {
        Assert.Equal($"> Ann: {new string('a', ChatQuote.Longest)}…", ChatQuote.Of("Ann", new string('a', 500)));
        Assert.Equal($"> Ann: {new string('a', ChatQuote.Longest - 1)}…", ChatQuote.Of("Ann", new string('a', ChatQuote.Longest - 1) + "😀 more"));
        Assert.Equal("> Ann: hi\nmy answer", ChatQuote.Before("my answer", ChatQuote.Of("Ann", "hi")));
    }
}
