using System.Diagnostics;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldRestTests
{
    private const ulong Region = 7;

    [Fact]
    public void RestsOnlyAfterAWhileOutOfSight()
    {
        var clock = new WorldRestClock();
        Assert.False(clock.ShouldRest(isShown: true, Region, At(0)));
        Assert.False(clock.ShouldRest(isShown: false, Region, At(29)));
        Assert.True(clock.ShouldRest(isShown: false, Region, At(30)));
        Assert.False(clock.ShouldRest(isShown: true, Region, At(31)));
        Assert.False(clock.ShouldRest(isShown: false, Region, At(60)));
        Assert.True(clock.ShouldRest(isShown: false, Region, At(61)));
    }

    [Fact]
    public void ANewRegionLoadsForAWhileToo()
    {
        var clock = new WorldRestClock();
        clock.ShouldRest(isShown: false, Region, At(0));
        Assert.True(clock.ShouldRest(isShown: false, Region, At(40)));
        Assert.False(clock.ShouldRest(isShown: false, Region + 1, At(41)));
        Assert.False(clock.ShouldRest(isShown: false, Region + 1, At(70)));
        Assert.True(clock.ShouldRest(isShown: false, Region + 1, At(71)));
    }

    [Fact]
    public void NobodySignedInNeverRests()
    {
        var clock = new WorldRestClock();
        clock.ShouldRest(isShown: false, 0, At(0));
        Assert.False(clock.ShouldRest(isShown: false, 0, At(100)));
    }

    [Fact]
    public async Task AClosedGateHoldsWorkUntilItOpens()
    {
        var gate = new PauseGate();
        Assert.True(gate.WaitAsync().IsCompleted);
        Assert.True(gate.Set(true));
        Assert.False(gate.Set(true));
        var waiting = gate.WaitAsync();
        Assert.False(waiting.IsCompleted);
        Assert.True(gate.Set(false));
        await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(gate.WaitAsync().IsCompleted);
    }

    [Theory]
    [InlineData(true, false, false, false, 0, "Shown")]
    [InlineData(true, false, true, true, 0, "Shown")]
    // Minimised: goes on until the loading rests
    [InlineData(true, true, false, true, 0, "Shown")]
    [InlineData(true, true, true, true, 10, "Hidden")]
    [InlineData(true, true, true, true, 300, "Released")]
    [InlineData(false, false, false, true, 0, "Hidden")]
    [InlineData(false, false, true, true, 299, "Hidden")]
    [InlineData(false, false, true, true, 300, "Released")]
    // Never opened: a chat alone costs no graphics memory
    [InlineData(false, false, false, false, 0, "Released")]
    public void TheViewIsKeptForAWhile(bool isTabSelected, bool isMinimized, bool isResting, bool isInWindow, int hiddenSeconds, string expected)
    {
        var state = MainWindow.StateOfWorldView(
            isTabSelected,
            isMinimized,
            isResting,
            isInWindow,
            TimeSpan.FromSeconds(hiddenSeconds),
            MainWindow.DefaultWorldViewKept);
        Assert.Equal(expected, state.ToString());
    }

    // Not 0: a timestamp of 0 means none
    private static long At(double seconds) => (long)((1000 + seconds) * Stopwatch.Frequency);
}
