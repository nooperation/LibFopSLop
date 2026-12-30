using LibFopSLop.Avalonia.Input;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PinchStepsTests
{
    [Theory]
    [InlineData(1.1, 4, 0)]
    [InlineData(1.1, 5, 1)]
    // Four times as far apart
    [InlineData(1.1, 15, 2)]
    [InlineData(0.9, 15, -2)]
    public void SmallMovementsAddUpToSteps(double spread, int moves, int steps)
    {
        var pinch = new PinchSteps();
        var sum = Enumerable.Range(0, moves).Sum(_ => pinch.Add(spread));

        Assert.Equal(steps, sum);
    }

    [Fact]
    public void TremblingAroundAStepDoesNotFlicker()
    {
        var pinch = new PinchSteps();
        Assert.Equal(1, pinch.Add(1.65));

        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(0, pinch.Add(0.9));
            Assert.Equal(0, pinch.Add(1 / 0.9));
        }
    }

    [Fact]
    public void ANewPinchBeginsAnew()
    {
        var pinch = new PinchSteps();
        pinch.Add(1.5);
        pinch.Reset();

        Assert.Equal(0, pinch.Add(1.5));
    }
}
