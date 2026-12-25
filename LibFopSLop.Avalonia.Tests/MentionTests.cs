using System.Text;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MentionTests
{
    private static readonly Guid Anna = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid Other = Guid.Parse("21111111-2222-3333-4444-555555555555");

    [Theory]
    [InlineData("@", 1, "")]
    [InlineData("hi @an", 6, "an")]
    [InlineData("hi @anna there", 6, "an")]
    [InlineData("line\n@b", 7, "b")]
    [InlineData("mail@home", 9, null)]
    [InlineData("@anna ", 6, null)]
    [InlineData("@anna", 0, null)]
    public void TheWordBeforeTheCaretIsLookedFor(string text, int caret, string? expected)
    {
        Assert.Equal(expected is not null, Mentions.TryGetQuery(text, caret, out var start, out var query));
        if (expected is not null)
        {
            Assert.Equal(expected, query);
            Assert.Equal('@', text[start]);
        }
    }

    [Fact]
    public void NamesThatBeginWithTheQueryComeFirst()
    {
        MentionPerson[] people = [new(Guid.NewGuid(), "Bo Anders", "bo.anders"), new(Anna, "Anna", "xy.resident"), new(Other, "Zed", "andy.z")];
        Assert.Equal(["Anna", "Zed", "Bo Anders"], Mentions.Find(people, "an").Select(static person => person.Name));
        Assert.Equal(3, Mentions.Find(people, string.Empty).Count);
        Assert.Empty(Mentions.Find(people, "nna"));
    }

    [Fact]
    public void OnlyPickedNamesBecomeLinks()
    {
        var picked = new Dictionary<string, Guid> { ["Anna"] = Anna, ["Anna Bell"] = Other };
        var text = Mentions.ToLinks("@Anna Bell, @Anna! @Annabel me@Anna @Carl", picked);
        Assert.Equal($"secondlife:///app/agent/{Other:D}/mention, secondlife:///app/agent/{Anna:D}/mention! @Annabel me@Anna @Carl", text);
        Assert.True(SlUrlMatcher.ContainsAgentMention(text, Anna));
        Assert.True(SlUrlMatcher.ContainsAgentMention(text, Other));
        Assert.Equal("@Anna", Mentions.ToLinks("@Anna", new Dictionary<string, Guid>()));
    }

    [Fact]
    public void ALongLineIsCutBetweenWords()
    {
        Assert.Equal(["short"], ChatParts.Split("short"));
        Assert.Equal(["one two", "three"], ChatParts.Split("one two three", 9));
        Assert.Equal(["one two", "three"], ChatParts.Split("one two three", 7));
        Assert.Equal(["abcde", "fgh"], ChatParts.Split("abcdefgh", 5));
        Assert.Equal(["/me waves", "/me and", "/me smiles"], ChatParts.Split("/me waves and smiles", 10));

        // A character is never cut in two
        var parts = ChatParts.Split(string.Concat(Enumerable.Repeat("😀", 10)), 10);
        Assert.Equal(5, parts.Count);
        Assert.All(parts, static part => Assert.Equal("😀😀", part));

        var words = string.Join(' ', Enumerable.Range(0, 900));
        var cut = ChatParts.Split(words);
        Assert.Equal(words, string.Join(' ', cut));
        Assert.All(cut, static part => Assert.InRange(Encoding.UTF8.GetByteCount(part), 1, ChatParts.MaximumBytes));
    }

    [Fact]
    public void APickIsPlacedOnTheWholeGrid()
    {
        var target = new LandmarkTarget("Mark", "Ahern", 0, 997, 1002, 128, 64.5f, 30);
        var place = PickPlace.From(target, string.Empty, "text", Anna, Other);
        Assert.Equal("Ahern", place.Name);
        Assert.Equal((255360d, 256576.5, 30d), (place.GlobalX, place.GlobalY, place.GlobalZ));
        Assert.Equal((128d, 64.5), (PickPlace.InRegion(place.GlobalX), PickPlace.InRegion(place.GlobalY)));
    }

    [Fact]
    public void FavouritesCanBeLookedForAlone()
    {
        var search = new InventorySearch(string.Empty, 0, null, OnlyFavorites: true);
        var item = new InventoryItem(Guid.NewGuid(), Guid.NewGuid(), "Hat", string.Empty, 6, 6, null);
        Assert.False(search.IsEmpty);
        Assert.False(search.Matches(item));
        Assert.True(search.Matches(item with { Favorite = true }));
        Assert.False(new InventorySearch("shoe", 0, null, OnlyFavorites: true).Matches(item with { Favorite = true }));
    }
}
