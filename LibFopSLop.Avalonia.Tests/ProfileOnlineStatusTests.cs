using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ProfileOnlineStatusTests
{
    [Theory]
    [InlineData(true, false, "Online")]
    [InlineData(true, true, "Online")]
    [InlineData(false, true, "Offline")]
    [InlineData(false, false, "")]
    [InlineData(null, true, "")]
    public void SaysOfflineOnlyWhenItIsShared(bool? online, bool isShared, string expected)
    {
        Assert.Equal(expected, ProfileViewModel.OnlineStatusOf(online, isShared));
    }
}
