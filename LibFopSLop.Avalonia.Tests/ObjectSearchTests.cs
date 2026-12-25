using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ObjectSearchTests
{
    private static readonly Guid s_owner = Guid.NewGuid();

    [Fact]
    public void WordsMayStandAnywhereInWhatIsWrittenOnTheObject()
    {
        var found = Found("Oak table", description: "round, 4 seats", hover: "SALE today");

        Assert.True(Matches(found, new ObjectSearchFilter { Text = "seats OAK" }));
        Assert.True(Matches(found, new ObjectSearchFilter { Text = "sale" }));
        Assert.False(Matches(found, new ObjectSearchFilter { Text = "oak chair" }));
    }

    [Fact]
    public void PeopleAreSearchedByName()
    {
        var filter = new ObjectSearchFilter { Text = "ann", TextIn = ObjectSearchText.Creator };

        Assert.True(filter.Matches(Found("Lamp"), who => who == ObjectSearchText.Creator ? "Anna Example" : string.Empty));
        Assert.False(filter.Matches(Found("Lamp by Anna"), static _ => string.Empty));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(100, null, true)]
    [InlineData(101, null, false)]
    [InlineData(null, 99, false)]
    [InlineData(50, 150, true)]
    public void APriceRangeFindsOnlyWhatIsForSale(int? least, int? most, bool expected)
    {
        var filter = new ObjectSearchFilter { ForSale = true, LeastPrice = least, MostPrice = most };

        Assert.Equal(expected, Matches(Found("Lamp") with { SaleType = ObjectSaleType.Copy, SalePrice = 100 }, filter));
        Assert.False(Matches(Found("Lamp") with { SalePrice = 100 }, filter));
    }

    [Fact]
    public void WornThingsAndPartsAreLeftOutUnlessAskedFor()
    {
        var worn = Found("Hat") with { IsWorn = true };
        var part = Found("Leg") with { IsPart = true };

        Assert.False(Matches(worn, new ObjectSearchFilter()));
        Assert.True(Matches(worn, new ObjectSearchFilter { WithWorn = true }));
        Assert.False(Matches(part, new ObjectSearchFilter { WithWorn = true }));
        Assert.True(Matches(part, new ObjectSearchFilter { WithParts = true }));
    }

    [Fact]
    public void AGroupsObjectHasNoResidentAsOwner()
    {
        var found = Found("Sign") with { Flags = ObjectFlags.GroupOwned };

        Assert.False(Matches(found, new ObjectSearchFilter { OwnerId = s_owner }));
        Assert.Equal(Guid.Empty, found.Person(ObjectSearchText.Owner));
        Assert.True(Matches(Found("Sign"), new ObjectSearchFilter { OwnerId = s_owner }));
    }

    [Fact]
    public void WhatIsNotKnownComesLastEitherWayRound()
    {
        FoundObject[] found =
        [
            Found("b", distance: 5) with { LandImpact = 3 },
            Found("", distance: 1),
            Found("a", distance: 9) with { LandImpact = 7 },
            Found("c", distance: 2) with { LandImpact = 3 },
        ];

        Assert.Equal(["a", "b", "c", ""], Names(ObjectSearchSort.Name, false));
        Assert.Equal(["c", "b", "a", ""], Names(ObjectSearchSort.Name, true));
        Assert.Equal(["c", "b", "a", ""], Names(ObjectSearchSort.LandImpact, false));
        Assert.Equal(["a", "c", "b", ""], Names(ObjectSearchSort.LandImpact, true));
        Assert.Equal(["", "c", "b", "a"], Names(ObjectSearchSort.Distance, false));

        string[] Names(ObjectSearchSort sort, bool descending) =>
            ObjectSearch.Order(found, sort, descending, static _ => string.Empty).Select(static item => item.Name).ToArray();
    }

    [Fact]
    public void TheTableKeepsFormulasFromRunning()
    {
        var writer = new StringWriter();

        ObjectSearch.WriteTable(writer, [Found("=cmd()", distance: 3.4) with { SaleType = ObjectSaleType.Original, SalePrice = 0 }], static (_, who) => who.ToString());

        var line = writer.ToString().Split(Environment.NewLine)[1];
        Assert.StartsWith("\"'=cmd()\",\"\",\"3\"", line);
        Assert.Contains("\"0\"", line);
        Assert.Contains("\"Owner\",\"Group\",\"Creator\",\"LastOwner\"", line);
    }

    [Fact]
    public void ALineTellsOfAChangeOnlyWhenItLooksDifferent()
    {
        var found = Found("Lamp", distance: 4.1);
        var row = new FoundObjectRow(found);
        row.Update(found, "Anna");
        var changes = 0;
        row.PropertyChanged += (_, _) => changes++;

        row.Update(found with { Distance = 4.3 }, "Anna");
        Assert.Equal(0, changes);

        row.Update(found with { Distance = 5 }, "Anna");
        Assert.Equal(1, changes);
        Assert.Equal("5 m", row.Distance);
    }

    [Fact]
    public void NamesOfPeopleNotKnownYetAreEmpty()
    {
        var group = Guid.NewGuid();
        var people = new ObjectPeople(new Dictionary<Guid, string> { [s_owner] = "Anna Example" }, new Dictionary<Guid, string> { [group] = "Builders" });

        Assert.Equal("Anna Example", people.NameOf(Found("Lamp"), ObjectSearchText.Owner));
        Assert.Equal(string.Empty, people.NameOf(Found("Lamp"), ObjectSearchText.Creator));
        Assert.Equal("Builders (group)", people.NameOf(Found("Lamp") with { GroupId = group, Flags = ObjectFlags.GroupOwned }, ObjectSearchText.Owner));
        Assert.Equal("a group", people.NameOf(Found("Lamp") with { Flags = ObjectFlags.GroupOwned }, ObjectSearchText.Owner));
    }

    private static bool Matches(FoundObject found, ObjectSearchFilter filter) => filter.Matches(found, static _ => string.Empty);

    [Fact]
    public void LandLeavesOutWhatStandsElsewhereOrNowhere()
    {
        var filter = new ObjectSearchFilter { Land = static place => place.X < 100 };

        Assert.True(Matches(Found("Lamp") with { Position = new(50, 0, 0) }, filter));
        Assert.False(Matches(Found("Lamp") with { Position = new(150, 0, 0) }, filter));
        Assert.False(Matches(Found("Lamp"), filter));
    }

    private static FoundObject Found(string name, string description = "", string hover = "", double? distance = null) => new(
        Guid.NewGuid(), 1, name, description, hover, distance, null, ObjectFlags.None, ObjectClickAction.Touch, s_owner, Guid.Empty, Guid.Empty, Guid.Empty,
        ObjectSaleType.NotForSale, 0, 1, false, true);
}
