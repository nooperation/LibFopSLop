using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SettingsMergeTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fopslop-settings").FullName;

    private string FilePath => Path.Combine(_directory, "settings.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void TwoViewersKeepTheChangesOfEachOther()
    {
        new ViewerSettings { WatchedRegions = ["Dore"], NearbySort = 1, UiScale = 1 }.Save(FilePath);
        var first = ViewerSettings.Load(FilePath);
        var second = ViewerSettings.Load(FilePath);

        first.WatchedRegions.Add("Ahern");
        first.NearbySort = 2;
        first.SavedAccounts.Add(new SavedAccount("Pat", null));
        first.Save(FilePath);
        second.WatchedRegions.Add("Miramare");
        second.SavedAccounts.Add(new SavedAccount("Kim", null));
        second.UiScale = 1.5;
        second.Save(FilePath);

        // Nothing new here, but it must not put its older values back
        first.Save(FilePath);

        var saved = ViewerSettings.Load(FilePath);
        Assert.Equal(["Ahern", "Dore", "Miramare"], saved.WatchedRegions.Order());
        Assert.Equal(["Kim", "Pat"], saved.SavedAccounts.Select(static account => account.Name).Order());
        Assert.Equal(2, saved.NearbySort);
        Assert.Equal(1.5, saved.UiScale);
    }

    [Fact]
    public void WhatOneRemovedStaysRemoved()
    {
        var pat = Guid.NewGuid();
        var kim = Guid.NewGuid();
        new ViewerSettings { WatchedRegions = ["Dore", "Ahern"], PersonLabels = { [pat] = new PersonLabel("a", "#ffffff"), [kim] = new PersonLabel("b", "#ffffff") } }.Save(FilePath);
        var first = ViewerSettings.Load(FilePath);
        var second = ViewerSettings.Load(FilePath);

        first.WatchedRegions.Remove("Dore");
        first.PersonLabels.Remove(pat);
        first.Save(FilePath);
        second.WatchedRegions.Add("Miramare");
        second.PersonLabels[kim] = new PersonLabel("c", "#ffffff");
        second.Save(FilePath);

        var saved = ViewerSettings.Load(FilePath);
        Assert.Equal(["Ahern", "Miramare"], saved.WatchedRegions.Order());
        Assert.Equal("c", Assert.Single(saved.PersonLabels).Value.Name);
    }

    [Fact]
    public void AnEntryChangedByBothIsThereOnce()
    {
        var account = Guid.NewGuid();
        new ViewerSettings { LastSeats = [new LastSeat(account, Guid.NewGuid(), "old", Guid.Empty, "Dore")] }.Save(FilePath);
        var first = ViewerSettings.Load(FilePath);
        var second = ViewerSettings.Load(FilePath);

        first.LastSeats = [new LastSeat(account, Guid.NewGuid(), "one", Guid.Empty, "Dore")];
        first.Save(FilePath);
        second.LastSeats = [new LastSeat(account, Guid.NewGuid(), "two", Guid.Empty, "Dore")];
        second.Save(FilePath);

        Assert.Equal("two", Assert.Single(ViewerSettings.Load(FilePath).LastSeats).Name);
    }

    [Fact]
    public void ASecondSaveKeepsWhatTheOtherAddedInBetween()
    {
        var first = ViewerSettings.Load(FilePath);
        var second = ViewerSettings.Load(FilePath);
        for (var round = 0; round < 3; round++)
        {
            first.WatchedRegions.Add($"first {round}");
            first.Save(FilePath);
            second.WatchedRegions.Add($"second {round}");
            second.Save(FilePath);
        }

        Assert.Equal(6, ViewerSettings.Load(FilePath).WatchedRegions.Count);
        Assert.Equal(3, first.WatchedRegions.Count);
    }

    [Fact]
    public void ASettingTheFileDoesNotNameYetIsNotAChange()
    {
        File.WriteAllText(FilePath, "{}");
        var first = ViewerSettings.Load(FilePath);
        var second = ViewerSettings.Load(FilePath);
        first.WatchedRegions.Add("Dore");
        first.NearbySort = 2;
        first.Save(FilePath);
        second.WatchedRegions.Add("Ahern");
        second.Save(FilePath);

        var saved = ViewerSettings.Load(FilePath);
        Assert.Equal(["Ahern", "Dore"], saved.WatchedRegions.Order());
        Assert.Equal(2, saved.NearbySort);
    }

    [Fact]
    public void ValuesCorrectedWhileReadingAreWritten()
    {
        File.WriteAllText(FilePath, """{ "logChat": false, "NearbySort": 99, "renderDefaultsRevision": 1 }""");
        ViewerSettings.Load(FilePath).Save(FilePath);
        var later = ViewerSettings.Load(FilePath);
        Assert.True(later.LogChat);
        later.LogChat = false;
        later.Save(FilePath);

        Assert.False(ViewerSettings.Load(FilePath).LogChat);
        Assert.Contains("\"nearbySort\": 4", File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void ManyViewersSavingAtOnceLoseNothing()
    {
        new ViewerSettings().Save(FilePath);
        Parallel.For(0, 8, new ParallelOptions { MaxDegreeOfParallelism = 8 }, viewer =>
        {
            var settings = ViewerSettings.Load(FilePath);
            for (var round = 0; round < 5; round++)
            {
                settings.WatchedRegions.Add($"{viewer}-{round}");
                settings.Save(FilePath);
            }
        });

        Assert.Equal(40, ViewerSettings.Load(FilePath).WatchedRegions.Distinct().Count());
    }

    [Fact]
    public void EveryListOfRecordsSaysWhatNamesItsEntries()
    {
        foreach (var property in typeof(ViewerSettings).GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (property.GetCustomAttribute<JsonIgnoreAttribute>() is not null
                || property.PropertyType.IsAssignableTo(typeof(IList)) == false
                || property.PropertyType.GetGenericArguments() is not [{ } entry]
                || entry == typeof(string) || entry.IsPrimitive || entry == typeof(Guid))
            {
                continue;
            }

            Assert.True(SettingsMerge.EntryNames.TryGetValue(JsonNamingPolicy.CamelCase.ConvertName(property.Name), out var names), property.Name);
            var fields = entry.GetProperties().Select(static field => JsonNamingPolicy.CamelCase.ConvertName(field.Name)).ToHashSet();
            Assert.All(names, name => Assert.Contains(name, fields));
        }
    }
}
