using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class FarAvatarTests
{
    private const int Wanted = WorldAvatarOverlayBuilder.DefaultMaximumBuiltRemoteAvatars + MainViewModel.DressedAvatarMargin;
    private static readonly Guid Self = Guid.NewGuid();

    private static List<(Guid Id, float DistanceSquared)> Crowd(int count) =>
        [.. Enumerable.Range(0, count).Select(static index => (Guid.NewGuid(), (float)index))];

    [Fact]
    public void WithoutACrowdEveryoneIsLoaded()
    {
        Assert.Null(MainViewModel.SelectDressedAvatars([], null, Self));
        Assert.Null(MainViewModel.SelectDressedAvatars(Crowd(Wanted), null, Self));
    }

    [Fact]
    public void InACrowdTheNearestAndTheOwnAvatarAreLoaded()
    {
        var crowd = Crowd(Wanted + 30);

        var dressed = MainViewModel.SelectDressedAvatars(crowd, null, Self);

        Assert.NotNull(dressed);
        Assert.Equal(crowd.Take(Wanted).Select(static entry => entry.Id).Append(Self).ToHashSet(), dressed);
    }

    [Fact]
    public void OneThatFellBackALittleStaysLoaded()
    {
        var crowd = Crowd(Wanted + 30);
        var slightlyBehind = crowd[Wanted + MainViewModel.DressedAvatarSlack - 1].Id;
        var farBehind = crowd[Wanted + MainViewModel.DressedAvatarSlack].Id;

        var dressed = MainViewModel.SelectDressedAvatars(crowd, new HashSet<Guid> { slightlyBehind, farBehind }, Self);

        Assert.NotNull(dressed);
        Assert.Contains(slightlyBehind, dressed);
        Assert.DoesNotContain(farBehind, dressed);
        Assert.Equal(Wanted + 2, dressed.Count);
    }
}
