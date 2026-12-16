using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class RosterRadarTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(300)]
    [InlineData(5000)]
    public void NearestSelectionMatchesAStableFullSort(int capacity)
    {
        var random = new Random(1234 + capacity);
        var candidates = new List<(int Id, double Distance)>();
        for (var index = 0; index < 2000; index++)
        {
            // Coarse distances force many ties; a few unknown (MaxValue) and NaN rows test the edges.
            var distance = (index % 97) switch
            {
                0 => double.MaxValue,
                1 => double.NaN,
                _ => Math.Round(random.NextDouble() * 128, 1),
            };
            candidates.Add((index, distance));
        }

        var expected = candidates
            .OrderBy(candidate => candidate.Distance)
            .Take(capacity)
            .Select(candidate => candidate.Id)
            .ToArray();

        var selector = new NearestSelector<int>(capacity);
        foreach (var (id, distance) in candidates)
        {
            selector.Offer(id, distance);
        }

        var actual = new List<int>();
        selector.DrainAscending(actual);

        Assert.Equal(expected, actual);
        Assert.Equal(0, selector.Count);
    }

    [Fact]
    public void NearestSelectorCanBeReusedAfterDraining()
    {
        var selector = new NearestSelector<string>(2);
        selector.Offer("far", 10);
        selector.Offer("near", 1);
        selector.Offer("middle", 5);
        var first = new List<string>();
        selector.DrainAscending(first);

        selector.Offer("b", 3);
        selector.Offer("a", 3);
        var second = new List<string>();
        selector.DrainAscending(second);

        Assert.Equal(new[] { "near", "middle" }, first);
        Assert.Equal(new[] { "b", "a" }, second);
    }

    [Fact]
    public void ApplyOrderReordersAndIsSilentWhenAlreadyOrdered()
    {
        var rows = Enumerable.Range(0, 50).Select(index => new Row(index)).ToArray();
        var random = new Random(7);
        var collection = new ObservableCollection<Row>(rows.OrderBy(_ => random.Next()));
        var ordered = rows.OrderBy(row => row.Id).ToArray();

        RosterOrdering.ApplyOrder(collection, ordered);
        Assert.Equal(ordered, collection);

        var changes = 0;
        collection.CollectionChanged += (_, _) => changes++;
        RosterOrdering.ApplyOrder(collection, ordered);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void SyncMatchesTheDesiredListAndKeepsSurvivingInstances()
    {
        var rows = Enumerable.Range(0, 40).Select(index => new Row(index)).ToArray();
        var target = new ObservableCollection<Row>(rows.Take(25));
        var desired = rows.Skip(10).Reverse().Where(row => row.Id % 3 != 0).ToArray();

        RosterOrdering.Sync(target, desired);
        Assert.Equal(desired, target);

        var changes = new List<NotifyCollectionChangedAction>();
        target.CollectionChanged += (_, args) => changes.Add(args.Action);
        RosterOrdering.Sync(target, desired);
        Assert.Empty(changes);

        RosterOrdering.Sync(target, Array.Empty<Row>());
        Assert.Empty(target);
    }

    [Fact]
    public void SyncIntoAnEmptyCollectionInsertsInOrder()
    {
        var rows = Enumerable.Range(0, 5).Select(index => new Row(index)).ToArray();
        var target = new ObservableCollection<Row>();

        RosterOrdering.Sync(target, rows);

        Assert.Equal(rows, target);
    }

    [Fact]
    public void UnchangedObjectMetadataRaisesNoNotifications()
    {
        var radarObject = new RadarObjectViewModel(null!, Guid.NewGuid(), 42, "Chair", "A chair");
        var ownerId = Guid.NewGuid();
        radarObject.UpdateMetadata(ownerId, "Owner Resident", false, true, true, true, false, false, false, true);
        Assert.Equal("Owner: Owner Resident", radarObject.OwnerText);
        Assert.Equal("scripted · clickable · sittable · takes money", radarObject.TagsText);

        var raised = Track(radarObject);
        radarObject.UpdateMetadata(ownerId, "Owner Resident", false, true, true, true, false, false, false, true);

        Assert.Empty(raised);
    }

    [Fact]
    public void ChangedObjectMetadataRaisesTheDerivedTextOnce()
    {
        var radarObject = new RadarObjectViewModel(null!, Guid.NewGuid(), 42, "Chair", "A chair");
        var ownerId = Guid.NewGuid();
        radarObject.UpdateMetadata(ownerId, "Owner Resident", false, false, false, false, false, false, false, false);

        var raised = Track(radarObject);
        radarObject.UpdateMetadata(ownerId, "Owner Resident", false, false, false, false, false, false, true, true);

        Assert.Contains(nameof(RadarObjectViewModel.IsOwnedByMe), raised);
        Assert.Contains(nameof(RadarObjectViewModel.TakesMoney), raised);
        Assert.Equal(1, raised.Count(name => name == nameof(RadarObjectViewModel.TagsText)));
        Assert.Equal(1, raised.Count(name => name == nameof(RadarObjectViewModel.AccessibleName)));
        Assert.DoesNotContain(nameof(RadarObjectViewModel.OwnerText), raised);
        Assert.Equal("owned by you · takes money", radarObject.TagsText);

        raised.Clear();
        radarObject.UpdateMetadata(ownerId, "Owner Resident", true, false, false, false, false, false, true, true);
        Assert.Contains(nameof(RadarObjectViewModel.OwnerText), raised);
        Assert.Contains(nameof(RadarObjectViewModel.OwnerLinkText), raised);
        Assert.Equal("Owner: group-owned", radarObject.OwnerText);
    }

    [Fact]
    public void SubMetreMovementDoesNotRebuildTheAccessibleName()
    {
        var radarObject = new RadarObjectViewModel(null!, Guid.NewGuid(), 7, "Lamp", string.Empty);
        radarObject.Update("Lamp", string.Empty, "1, 2, 3", 10.1, string.Empty);

        var raised = Track(radarObject);
        radarObject.Update("Lamp", string.Empty, "1, 2, 3", 10.3, string.Empty);

        Assert.Equal(new string?[] { nameof(RadarObjectViewModel.Distance) }, raised);
        Assert.Equal((double?)10.3, radarObject.Distance);

        raised.Clear();
        radarObject.Update("Lamp", string.Empty, "1, 2, 3", 11.2, string.Empty);

        Assert.Contains(nameof(RadarObjectViewModel.DistanceText), raised);
        Assert.Contains(nameof(RadarObjectViewModel.AccessibleName), raised);
    }

    [Theory]
    [InlineData(1.2, 1.4, true)]
    [InlineData(1.4, 1.6, false)]
    [InlineData(10.0, 10.0, true)]
    [InlineData(0.1, 0.4, true)]
    [InlineData(127.4, 128.6, false)]
    public void WholeMetreComparisonFollowsTheDisplayedText(double left, double right, bool expected)
    {
        Assert.Equal(expected, RosterDisplayText.SameWholeMetres(left, right));
        Assert.Equal(
            $"{left:0}" == $"{right:0}",
            RosterDisplayText.SameWholeMetres(left, right));
    }

    [Fact]
    public void WholeMetreComparisonTreatsUnknownDistancesAsText()
    {
        Assert.True(RosterDisplayText.SameWholeMetres(null, null));
        Assert.False(RosterDisplayText.SameWholeMetres(null, 1));
        Assert.False(RosterDisplayText.SameWholeMetres(1, null));
    }

    private static List<string?> Track(INotifyPropertyChanged source)
    {
        var raised = new List<string?>();
        source.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
        return raised;
    }

    private sealed class Row(int id)
    {
        public int Id { get; } = id;
    }
}
