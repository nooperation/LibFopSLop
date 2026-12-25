using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PeopleListsTests
{
    [Fact]
    public void OnlyThePeopleOnTheChosenListAreAnnounced()
    {
        var close = Guid.NewGuid();
        var other = Guid.NewGuid();
        var lists = new Dictionary<string, List<Guid>> { ["Close"] = [close] };
        Assert.True(PeopleLists.IsWatched(lists, "", other));
        Assert.True(PeopleLists.IsWatched(lists, "Close", close));
        Assert.False(PeopleLists.IsWatched(lists, "Close", other));
        // A list that was deleted must not silence everyone
        Assert.True(PeopleLists.IsWatched(lists, "Gone", other));
    }

    private readonly Dictionary<string, List<Guid>> _lists = [];
    private readonly Guid _one = Guid.NewGuid();
    private readonly Guid _two = Guid.NewGuid();

    [Fact]
    public void TheFirstListWithAColorPaintsAPerson()
    {
        PeopleLists.Add(_lists, "Alpha", [_one]);
        PeopleLists.Add(_lists, "Beta", [_one, _two]);
        PeopleLists.Add(_lists, "Gamma", [_one, _two]);
        // One without a colour, one that cannot be read, and a colour of a list that is gone
        var colors = new Dictionary<string, string> { ["Beta"] = "#E05252", ["Gamma"] = "blue", ["Gone"] = "#4A8FE0" };
        var people = PeopleLists.ColorsOfPeople(_lists, colors);
        Assert.Equal(2, people.Count);
        Assert.Equal(0xE05252u, people[_one]);
        colors["Alpha"] = "#3FA35A";
        people = PeopleLists.ColorsOfPeople(_lists, colors);
        Assert.Equal(0x3FA35Au, people[_one]);
        Assert.Equal(0xE05252u, people[_two]);
    }

    [Fact]
    public void AListColorsTheNameTagUnlessThePersonHasAColor()
    {
        Assert.Equal(0xE05252u, WorldAvatarNameTag.Create("Zed", "zed.one", "Zed One", isFriend: true, rgb: 0xE05252)!.NameRgb);
        var own = new PersonLabel(string.Empty, "#112233");
        Assert.Equal(0x112233u, WorldAvatarNameTag.Create("Zed", "zed.one", "Zed One", label: own, rgb: 0xE05252)!.NameRgb);
    }

    [Fact]
    public void PeopleAreOnAListOnce()
    {
        Assert.Equal("Builders", PeopleLists.Add(_lists, " Builders ", [_one, _one, Guid.Empty]));
        Assert.Equal("Builders", PeopleLists.Add(_lists, "builders", [_one, _two]));
        Assert.Equal([_one, _two], _lists["Builders"]);
        PeopleLists.Remove(_lists, "BUILDERS", [_one]);
        Assert.Equal([_two], _lists["Builders"]);
        Assert.Null(PeopleLists.Add(_lists, " \t ", [_one]));
        Assert.Single(_lists);
    }

    [Fact]
    public void RenamingNeverTakesTheNameOfAnotherList()
    {
        PeopleLists.Add(_lists, "A", [_one]);
        PeopleLists.Add(_lists, "B", [_two]);
        Assert.False(PeopleLists.Rename(_lists, "A", "b"));
        Assert.False(PeopleLists.Rename(_lists, "A", " "));
        Assert.True(PeopleLists.Rename(_lists, "A", "a"));
        Assert.True(PeopleLists.Rename(_lists, "a", "C"));
        Assert.Equal(["B", "C"], PeopleLists.Names(_lists));
        Assert.Equal([_one], _lists["C"]);
    }

    [Fact]
    public void SettingsWrittenByHandAreRepaired()
    {
        var repaired = PeopleLists.Repair(new Dictionary<string, List<Guid>> { ["x"] = null!, ["X "] = [_one, _one], [" "] = [_two] });
        Assert.Equal([_one], repaired["x"]);
        Assert.Single(repaired);
        Assert.Empty(PeopleLists.Repair(null));
    }

    [Fact]
    public void TheFilterAsksForBothTheNameAndTheList()
    {
        var source = new ObservableCollection<string>(["anna", "annika", "bob"]);
        var filter = new RosterFilter<string>(source, static name => name, static apply => apply()) { Text = "ann" };
        filter.Also = static name => name != "anna";
        Assert.Equal(["annika"], filter.Shown);
        filter.Text = string.Empty;
        Assert.Equal(["annika", "bob"], filter.Shown);
        filter.Also = null;
        Assert.Equal(3, filter.Shown.Count);
    }
}
