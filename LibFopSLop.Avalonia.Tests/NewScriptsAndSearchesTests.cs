using LibFopSLop.Avalonia.Scripting;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class NewScriptsAndSearchesTests
{
    [Fact]
    public void OnlyTheThreeWordsAreFilledIn()
    {
        var text = NewScriptText.Fill("// %name% by %me%, %date%\ninteger a = 5 %b% 3; %NAME%", "Door", "Bad Coder", new DateTime(2026, 12, 5));
        Assert.Equal("// Door by Bad Coder, 2026-12-05\ninteger a = 5 %b% 3; %NAME%", text);
    }

    [Fact]
    public void ANameCannotEndTheCommentItStandsIn()
    {
        Assert.Equal("// a b", NewScriptText.Fill("// %name%", "a\r\nb", string.Empty, default));
        Assert.Equal("%date%", NewScriptText.Fill("%name%", "%date%", string.Empty, default));
    }

    [Fact]
    public void TheNewestSearchIsFirstAndOnce()
    {
        List<RecentSearch> searches = [new(0, "Philip"), new(2, "beach"), new(1, "beach")];
        Assert.Equal([new(2, "Beach"), new(0, "Philip"), new(1, "beach")], RecentSearches.With(searches, new RecentSearch(2, " Beach ")));
        Assert.Equal(searches, RecentSearches.With(searches, new RecentSearch(3, "  ")));
    }

    [Fact]
    public void AListFromAFileIsRepaired()
    {
        Assert.Empty(RecentSearches.Repair(null));
        Assert.Equal([new RecentSearch(4, "boots")], RecentSearches.Repair([null!, new(5, "x"), new(-1, "x"), new(1, null!), new(4, "boots")]));
        Assert.Equal(RecentSearches.Most, RecentSearches.Repair(Enumerable.Range(0, 40).Select(static number => new RecentSearch(0, $"{number}"))).Count);
    }

    [Fact]
    public void WindowsIsAskedOnlyWhenTheWishChanges()
    {
        var asked = new List<uint>();
        var answer = 0u;
        var awake = new ComputerAwake(flags =>
        {
            asked.Add(flags);
            return answer;
        });

        Assert.True(awake.Keep(false));
        Assert.False(awake.Keep(true));
        Assert.False(awake.IsKept);
        answer = 0x80000000;
        Assert.True(awake.Keep(true));
        Assert.True(awake.Keep(true));
        Assert.True(awake.Keep(false));
        Assert.Equal([0x80000001, 0x80000001, 0x80000000], asked);
        Assert.False(awake.IsKept);
    }
}
