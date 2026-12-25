using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ParcelAccessTests
{
    private static readonly Guid s_one = Guid.NewGuid();
    private static readonly Guid s_two = Guid.NewGuid();

    [Fact]
    public void ABannedResidentIsNoLongerAllowed()
    {
        var lists = new ParcelAccessLists([new(s_one, 0, 0), new(s_two, 0, 0)], []).Add([s_one], isBan: true, until: 500);
        Assert.Equal([new ParcelAccessEntry(s_two, 0, 0)], lists.Allowed);
        Assert.Equal([new ParcelAccessEntry(s_one, 500, 0)], lists.Banned);
        lists = lists.Add([s_one], isBan: false, until: 0);
        Assert.Equal(2, lists.Allowed.Count);
        Assert.Empty(lists.Banned);
    }

    [Theory]
    [InlineData(0, 500, 0)]
    [InlineData(500, 400, 500)]
    [InlineData(500, 600, 600)]
    [InlineData(500, 0, 0)]
    public void ABanIsNeverShortened(int before, int wanted, int expected)
    {
        var lists = new ParcelAccessLists([], [new(s_one, before, 0)]).Add([s_one], isBan: true, wanted);
        Assert.Equal(expected, Assert.Single(lists.Banned).Time);
    }

    [Fact]
    public void RemovingLeavesTheOthersAndTheOtherList()
    {
        var lists = new ParcelAccessLists([new(s_one, 0, 0)], [new(s_one, 7, 1), new(s_two, 8, 2)]).Remove([s_one], isBan: true);
        Assert.Equal([new ParcelAccessEntry(s_two, 8, 2)], lists.Banned);
        Assert.Single(lists.Allowed);
    }

    [Fact]
    public void UnchangedRulesChangeNothing()
    {
        // Flags the rules do not know together, as old parcels have them
        var parcel = Parcel((1u << 0) | (1u << 9) | (1u << 22) | (1u << 23));
        Assert.Same(parcel, ParcelAccessRules.From(parcel).ApplyTo(parcel));
    }

    [Fact]
    public void ClosingAParcelDropsWhatIsForPublicOnes()
    {
        var parcel = Parcel((1u << 0) | (1u << 22) | (1u << 31));
        var rules = ParcelAccessRules.From(parcel);
        Assert.True(rules is { IsPublic: true, NeedsPaymentInfo: true, NeedsAge: true });
        var closed = (rules with { IsPublic = false, SellsPasses = true, PassPrice = 10, PassHours = 2 }).ApplyTo(parcel);
        Assert.Equal((1u << 0) | (1u << 9) | (1u << 10) | (1u << 11), closed.ParcelFlags);
        Assert.Equal((10, 2f), (closed.PassPrice, closed.PassHours));
        var open = (ParcelAccessRules.From(closed) with { IsPublic = true }).ApplyTo(closed);
        Assert.Equal((1u << 0) | (1u << 10), open.ParcelFlags);
    }

    [Fact]
    public void RecentPeopleAreNewestFirstAndOnce()
    {
        var now = DateTimeOffset.UtcNow;
        var recent = new RecentPeople();
        recent.Add(s_one, "One", now.AddMinutes(-90), "Spoke nearby");
        recent.Add(s_two, "Two", now.AddMinutes(-5), "Spoke nearby");
        Assert.Equal("Spoke nearby, 1 h ago", recent.List()[1].Describe(now));
        recent.Add(s_one, "One", now, "You sent a message");
        recent.Add(Guid.Empty, "Nobody", now, "Spoke nearby");
        Assert.Equal([s_one, s_two], recent.List().Select(static person => person.AgentId));
        Assert.Equal("You sent a message, just now", recent.List()[0].Describe(now));
        for (var index = 0; index < RecentPeople.Largest; index++)
        {
            recent.Add(Guid.NewGuid(), "Other", now.AddSeconds(index), "Spoke nearby");
        }

        Assert.Equal(RecentPeople.Largest, recent.List().Count);
        Assert.Null(recent.When(s_two));
    }

    private static SimParcelProperties Parcel(uint flags) => new(
        0, 0, 1, Guid.Empty, false, Guid.Empty, 512, flags, 0, "Test", string.Empty, string.Empty, string.Empty,
        Guid.Empty, 0, 0f, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0f, 0, false, false, false, false, false, 0);
}
