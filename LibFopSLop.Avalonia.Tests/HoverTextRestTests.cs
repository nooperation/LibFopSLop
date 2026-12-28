using System.Diagnostics;
using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class HoverTextRestTests
{
    private static readonly long s_start = 1_000 * Stopwatch.Frequency;

    private static long After(double seconds) => s_start + (long)(seconds * Stopwatch.Frequency);

    [Fact]
    public void ATextNeverLookedAtDoesNotRest()
    {
        Assert.False(default(HoverTextRest).Holds(Vector3.Zero, 8f, s_start));
        Assert.False(default(HoverTextRest).Holds(Vector3.Zero, 0f, 0));
    }

    [Theory]
    [InlineData(0f, 0.1, 8f, true)]
    [InlineData(4.9f, 0.1, 8f, true)]
    [InlineData(5.1f, 0.1, 8f, false)]
    [InlineData(0f, 0.6, 8f, false)]
    [InlineData(0f, 0.1, 16f, false)]
    public void AFarTextRestsUntilItCouldBeNear(float travelled, double seconds, float textDistance, bool holds)
    {
        var rest = new HoverTextRest(new Vector3(100f, 20f, 30f), 8f, 10f, s_start);
        Assert.Equal(holds, rest.Holds(new Vector3(100f + travelled, 20f, 30f), textDistance, After(seconds)));
    }
}
