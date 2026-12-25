using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class DirectorySearchTests
{
    [Fact]
    public void ARowMoreThanAPageOnlySaysThatThereAreMore()
    {
        var rows = Enumerable.Range(0, 101).Select(static number => Row(number)).ToArray();
        var (first, hasMore) = SearchViewModel.TakePage(rows, []);
        Assert.Equal(100, first.Count);
        Assert.True(hasMore);

        // The next page begins with the row that was left out; one that moved up a place meanwhile is not listed twice
        var (second, hasMoreStill) = SearchViewModel.TakePage([rows[99], rows[100]], first);
        Assert.Same(rows[100], Assert.Single(second));
        Assert.False(hasMoreStill);
    }

    [Theory]
    [InlineData(false, "", "")]
    [InlineData(false, "Builders", "Builders")]
    [InlineData(true, "Builders", "Online, Builders")]
    public void NobodyIsCalledOffline(bool online, string group, string note)
    {
        Assert.Equal(note, SearchViewModel.PersonNote(new DirectoryPerson(Guid.NewGuid(), "Some", "One", group, online, 0)));
    }

    private static SearchResultRow Row(int number) => new(
        SearchCategory.Groups, $"Group {number}", "", new DirectoryGroup(new Guid(number, 0, 0, new byte[8]), $"Group {number}", 1, 0), "Group info");
}
