using LibFopSLop.Avalonia.Models;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ClassifiedPlaceTests
{
    private static readonly AvatarClassified Ad = new(
        Guid.NewGuid(), Guid.NewGuid(), 1_700_000_000, 1_700_604_800, 3, "Boats", "For hire", Guid.NewGuid(), 1, Guid.Empty,
        "Ahern", 255_360.6, 256_612.2, 30.4, "Harbour", ClassifiedFlags.QueryIncludeMature | ClassifiedFlags.AutoRenew, 75);

    [Fact]
    public void ThePlaceIsGivenWithinItsRegion()
    {
        Assert.Equal("Harbour, Ahern (128, 100, 30)", ClassifiedPlace.Location(Ad));
        Assert.Equal("(128, 100, 30)", ClassifiedPlace.Location(Ad with { ParcelName = "", SimName = "" }));
        var target = ClassifiedPlace.Target(Ad);
        Assert.Equal((997, 1002), (target.GridX, target.GridY));
        Assert.Equal(128.6f, target.LocalX, 2);
    }

    [Fact]
    public void FactsNameTheCategoryAndTheRating()
    {
        LoginClassifiedCategory[] categories = [new(1, "Shopping"), new(3, "Property Rental")];
        Assert.StartsWith("Property Rental, Moderate content, L$75, published ", ClassifiedPlace.Facts(Ad, categories));
        Assert.DoesNotContain("runs until", ClassifiedPlace.Facts(Ad with { ExpirationDate = 0 }, categories));
        Assert.StartsWith("Category 3, General content, ", ClassifiedPlace.Facts(Ad with { Flags = 0 }, []));
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 8)]
    [InlineData(false, true, 32)]
    [InlineData(true, true, 40)]
    public void FlagsAreThoseTheOfficialViewerSends(bool moderate, bool renews, byte expected)
    {
        var flags = ClassifiedPlace.Flags(moderate, renews);
        Assert.Equal(expected, flags);
        Assert.Equal(moderate, ClassifiedPlace.IsModerate(flags));
        Assert.Equal(renews, ClassifiedPlace.RenewsItself(flags));
    }

    [Theory]
    [InlineData("Boats", true)]
    [InlineData("7 Seas", true)]
    [InlineData("", false)]
    [InlineData("*Boats*", false)]
    [InlineData("Übersee", false)]
    public void ANameStartsWithALetterOrNumber(string name, bool good)
    {
        Assert.Equal(good, ClassifiedPlace.NameProblem(name) is null);
    }
}
