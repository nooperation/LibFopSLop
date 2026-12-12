using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldSelectionBeamTests
{
    [Fact]
    public void DotsTravelFromSourceToTargetOnStaggeredCycles()
    {
        var source = new Vector3(1, 2, 3);
        var target = new Vector3(11, 2, 3);
        var dots = new WorldSelectionBeamDot[WorldSelectionBeam.DotCount];

        WorldSelectionBeam.Sample(source, target, 0, dots);

        // Dot 0 starts at the source and fully opaque; every dot sits on the segment within its ranges.
        Assert.Equal(source, dots[0].Position);
        Assert.Equal(1f, dots[0].Alpha, 4);
        foreach (var dot in dots)
        {
            var along = (dot.Position.X - source.X) / (target.X - source.X);
            Assert.InRange(along, 0f, 1f);
            Assert.InRange(dot.Alpha, 0f, 1f);
            Assert.InRange(dot.Scale, 0f, 0.0751f);
        }

        // The next dot is one stagger (a fifth of a cycle) behind and fades over the last half.
        Assert.Equal(0.8f, (dots[1].Position.X - source.X) / (target.X - source.X), 3);
        Assert.Equal(0.4f, dots[1].Alpha, 3);

        // Half a cycle later dot 0 is at the midpoint and fully opaque.
        WorldSelectionBeam.Sample(source, target, WorldSelectionBeam.CycleSeconds / 2, dots);
        Assert.Equal(0.5f, (dots[0].Position.X - source.X) / (target.X - source.X), 3);
        Assert.Equal(1f, dots[0].Alpha, 3);

        // A full cycle wraps back to the source.
        WorldSelectionBeam.Sample(source, target, WorldSelectionBeam.CycleSeconds, dots);
        Assert.Equal(source, dots[0].Position);
    }

    [Fact]
    public void NonFiniteTimeDoesNotPoisonTheDots()
    {
        var dots = new WorldSelectionBeamDot[WorldSelectionBeam.DotCount];
        WorldSelectionBeam.Sample(Vector3.Zero, Vector3.One, double.NaN, dots);

        foreach (var dot in dots)
        {
            Assert.True(float.IsFinite(dot.Position.X));
            Assert.InRange(dot.Alpha, 0f, 1f);
            Assert.InRange(dot.Scale, 0f, 0.0751f);
        }
    }
}
