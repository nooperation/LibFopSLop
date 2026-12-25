using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldFlexibleScheduleTests
{
    private const float PixelsPerRadian = 1080f / 1.0472f;
    private const float ScreenArea = 1920f * 1080f;

    [Fact]
    public void PixelAreaIsTheCircleAroundTheHalfSizeFromTheNearSide()
    {
        // LLFace::calcPixelArea: dist - |half|, atan(|half| / dist) * sCurPixelAngle, pi r^2.
        var scale = new Vector3(1f, 1f, 2f);
        var half = (scale * 0.5f).Length();
        var radius = MathF.Atan(half / (10f - half)) * PixelsPerRadian;
        Assert.Equal(radius * radius * 3.14159f, WorldFlexibleSimulator.PixelArea(scale, 10f, PixelsPerRadian), 1);
    }

    [Fact]
    public void UpdatePeriodFollowsDoIdleUpdate()
    {
        // period_ratio = screen * 0.01 / (area * 2); >= 31 -> 32, else ratio + 1, never below 1.
        Assert.Equal(1, WorldFlexibleSimulator.UpdatePeriod(ScreenArea, ScreenArea));
        Assert.Equal(2, WorldFlexibleSimulator.UpdatePeriod(ScreenArea, ScreenArea * 0.01f / 2f / 1.5f));
        Assert.Equal(32, WorldFlexibleSimulator.UpdatePeriod(ScreenArea, 300f));
    }

    [Fact]
    public void UpdatesAreStaggeredByIdAndCatchUpAfterAMissedFrame()
    {
        long last = 100;
        // Period 4: id 1 is due when (frame + 1) % 4 == 0.
        Assert.False(WorldFlexibleSimulator.IsUpdateDue(101, 1, 4, ref last));
        Assert.True(WorldFlexibleSimulator.IsUpdateDue(103, 1, 4, ref last));
        Assert.Equal(103, last);
        Assert.False(WorldFlexibleSimulator.IsUpdateDue(105, 1, 4, ref last));
        // Missed frames: a late call updates and subtracts the stagger delay.
        Assert.True(WorldFlexibleSimulator.IsUpdateDue(109, 1, 4, ref last));
        Assert.Equal(109 - (110 % 4), last);
        // A clock reset (last ahead of now) updates.
        last = 500;
        Assert.True(WorldFlexibleSimulator.IsUpdateDue(10, 1, 4, ref last));
    }

    [Fact]
    public void SmallFlexiesFreezeAndLargeOnesKeepMoving()
    {
        var simulator = new WorldFlexibleSimulator();
        simulator.SetViewport(PixelsPerRadian, ScreenArea);
        var attributes = WorldFlexibleParameters.Default;
        var shape = new WorldFlexibleShape(Vector2.One, Vector2.One, 0f, 0f);
        var wind = WorldWindField.Uniform(8f, 0f);
        var scale = new Vector3(0.1f, 0.1f, 1f);
        var near = Guid.NewGuid();
        var far = Guid.NewGuid();

        var nearFirst = Run(simulator, near, attributes, shape, scale, 2f, wind, 0f);
        var farFirst = Run(simulator, far, attributes, shape, scale, 200f, wind, 0f);
        WorldFlexiblePathPoint[] nearLast = nearFirst;
        WorldFlexiblePathPoint[] farLast = farFirst;
        for (var time = 0.1f; time < 2f; time += 0.1f)
        {
            nearLast = Run(simulator, near, attributes, shape, scale, 2f, wind, time);
            farLast = Run(simulator, far, attributes, shape, scale, 200f, wind, time);
        }

        Assert.NotEqual(nearFirst[^1].Position, nearLast[^1].Position);
        Assert.Equal(farFirst, farLast);
        Assert.True(simulator.FrozenUpdates > 0);
    }

    [Fact]
    public void WithoutAViewportEveryRequestSteps()
    {
        var simulator = new WorldFlexibleSimulator();
        var shape = new WorldFlexibleShape(Vector2.One, Vector2.One, 0f, 0f);
        var scale = new Vector3(0.1f, 0.1f, 1f);
        var id = Guid.NewGuid();
        var first = Run(simulator, id, WorldFlexibleParameters.Default, shape, scale, 200f, WorldWindField.Uniform(8f, 0f), 0f);
        var later = Run(simulator, id, WorldFlexibleParameters.Default, shape, scale, 200f, WorldWindField.Uniform(8f, 0f), 1f);
        Assert.NotEqual(first, later);
        Assert.Equal(0, simulator.FrozenUpdates + simulator.SkippedUpdates);
    }

    [Fact]
    public void ACalmSimulatorIgnoresTheWind()
    {
        var shape = new WorldFlexibleShape(Vector2.One, Vector2.One, 0f, 0f);
        var scale = new Vector3(0.1f, 0.1f, 1f);
        var id = Guid.NewGuid();
        var held = new WorldFlexibleSimulator { IsCalm = true };
        var still = new WorldFlexibleSimulator();
        for (var time = 0f; time < 1f; time += 0.1f)
        {
            var inWind = Run(held, id, WorldFlexibleParameters.Default, shape, scale, 2f, WorldWindField.Uniform(8f, 3f), time);
            var withoutWind = Run(still, id, WorldFlexibleParameters.Default, shape, scale, 2f, WorldWindField.Uniform(0f, 0f), time);
            Assert.Equal(withoutWind, inWind);
        }
    }

    private static WorldFlexiblePathPoint[] Run(
        WorldFlexibleSimulator simulator,
        Guid id,
        WorldFlexibleParameters attributes,
        WorldFlexibleShape shape,
        Vector3 scale,
        float distance,
        WorldWindField wind,
        float time)
    {
        var points = new WorldFlexiblePathPoint[WorldFlexibleSimulator.MaximumPathPoints];
        var count = simulator.Simulate(
            id,
            attributes,
            shape,
            new Vector3(128f, 128f, 30f),
            // Horizontal, so gravity bends the chain instead of pulling along it.
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f),
            scale,
            distance,
            wind,
            time,
            points,
            staggerId: 7);
        return points[..count];
    }
}
