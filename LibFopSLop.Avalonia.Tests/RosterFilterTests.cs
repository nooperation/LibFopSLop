using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class RosterFilterTests
{
    [Fact]
    public void ShowsTheMatchingRowsInTheListsOrder()
    {
        var names = new ObservableCollection<string> { "Cedar Example", "Birch Example", "Alder Sample" };
        var filter = new RosterFilter<string>(names, static name => name, static apply => apply()) { Text = " example " };
        Assert.Equal(new[] { "Cedar Example", "Birch Example" }, filter.Shown);

        names.Move(1, 0);
        names.Add("Dogwood example");
        Assert.Equal(new[] { "Birch Example", "Cedar Example", "Dogwood example" }, filter.Shown);

        filter.Text = "nobody";
        Assert.True(filter.FindsNothing);
        filter.Text = string.Empty;
        Assert.Equal(names, filter.Shown);
        Assert.False(filter.FindsNothing);
    }

    [Fact]
    public void TakesOverManyChangesAtOnce()
    {
        var waiting = new List<Action>();
        var names = new ObservableCollection<string>();
        var filter = new RosterFilter<string>(names, static name => name, waiting.Add);
        for (var index = 0; index < 50; index++)
        {
            names.Add($"Name {index}");
        }

        Assert.Single(waiting);
        waiting[0]();
        Assert.Equal(50, filter.Shown.Count);
        names.Clear();
        Assert.Equal(2, waiting.Count);
    }
}
