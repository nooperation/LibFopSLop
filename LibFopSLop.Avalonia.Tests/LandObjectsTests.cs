using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LandObjectsTests
{
    [Fact]
    public void WhatTheLandHoldsIsLimitedByTheRegion()
    {
        var parcel = Parcel() with { MaxPrims = 10000, TotalPrims = 40, PrimBonus = 2f, SimWideMaxPrims = 20000, SimWideTotalPrims = 100 };
        Assert.Equal($"40 of {15000:N0}, with the region's object bonus of 2", LandObjects.UseText(parcel, 15000).Replace($"{2f:0.##}.", "2"));
        Assert.StartsWith($"40 of {20000:N0},", LandObjects.UseText(parcel, 0));
        Assert.Equal($"40 of {10000:N0}", LandObjects.UseText(parcel with { PrimBonus = 1f }, 15000));
        Assert.Equal($"100 of {15000:N0} ({14900:N0} free)", LandObjects.CapacityText(parcel, 15000));
        Assert.Equal("120 of 100 (20 will be deleted)", LandObjects.CapacityText(parcel with { SimWideMaxPrims = 100, SimWideTotalPrims = 120 }, 15000));
    }

    [Theory]
    [InlineData("0", true, 0)]
    [InlineData(" 90 ", true, 90)]
    [InlineData("-5", false, 0)]
    [InlineData("1.5", false, 0)]
    [InlineData("", false, 0)]
    public void OnlyWholeMinutesAreAReturnTime(string text, bool valid, int minutes)
    {
        Assert.Equal(valid, LandObjects.TryReadMinutes(text, out var read));
        Assert.Equal(minutes, read);
    }

    [Fact]
    public void TheQuestionNamesWhoseObjectsGoBack()
    {
        var parcel = Parcel() with { OwnerPrims = 1, GroupPrims = 2, OtherPrims = 3 };
        string Ask(ParcelReturnType type, LandObjectOwnerRow? row = null) => LandObjects.ReturnQuestion(type, parcel, "Zoe Owner", "Builders", row);
        Assert.Equal("Return all 1 object of Zoe Owner, who owns this land?", Ask(ParcelReturnType.Owner));
        Assert.StartsWith("Return all 2 objects set to the group Builders", Ask(ParcelReturnType.Group));
        Assert.Contains("deleted", Ask(ParcelReturnType.Group));
        Assert.StartsWith("Return all 3 objects that belong neither to Zoe Owner", Ask(ParcelReturnType.Other));
        Assert.Equal("Return all 7 objects of Sam Guest on this land?", Ask(ParcelReturnType.List, new LandObjectOwnerRow(Guid.NewGuid(), "Sam Guest", false, 7, true)));
    }

    private static SimParcelProperties Parcel() => new(
        0, 0, 1, Guid.Empty, false, Guid.Empty, 512, 0, 0, "Test", string.Empty, string.Empty, string.Empty,
        Guid.Empty, 0, 0f, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1f, 0, false, false, false, false, false, 0);
}
