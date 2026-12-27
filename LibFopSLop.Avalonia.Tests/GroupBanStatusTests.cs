using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class GroupBanStatusTests
{
    [Fact]
    public void TheRefusalGoesAwayWithTheAbility()
    {
        var refused = GroupWindowViewModel.DescribeBans(canManage: false, string.Empty, count: null);
        Assert.Equal(GroupWindowViewModel.NoBanAccess, refused);
        Assert.Equal(string.Empty, GroupWindowViewModel.DescribeBans(canManage: true, refused, count: null));
        Assert.StartsWith("3 of", GroupWindowViewModel.DescribeBans(canManage: true, refused, count: 3));
    }

    [Fact]
    public void AnotherTextStays()
    {
        Assert.Equal("Loading the ban list…", GroupWindowViewModel.DescribeBans(canManage: true, "Loading the ban list…", count: 3));
    }
}
