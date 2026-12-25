using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldAnimationAssetServiceTests
{
    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(5, 32)]
    [InlineData(9, 300)]
    [InlineData(5000, 300)]
    public void RepeatedFailuresWaitLonger(int failures, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), WorldAnimationAssetService.RetryDelay(failures));
    }
}
