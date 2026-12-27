using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ConnectionSilenceTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(5.4)]
    [InlineData(11.9)]
    public void TheUsualPauseBetweenPingsIsNothingToTell(double seconds)
    {
        Assert.Empty(ConnectionSilence.Describe(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void ALongerSilenceSaysHowMuchTimeIsLeft()
    {
        Assert.Contains("for 24 seconds. You stay signed in if it comes back within 76 seconds", ConnectionSilence.Describe(TimeSpan.FromSeconds(24)), StringComparison.Ordinal);
        Assert.Contains("about to end", ConnectionSilence.Describe(TimeSpan.FromSeconds(99.5)), StringComparison.Ordinal);
    }
}
