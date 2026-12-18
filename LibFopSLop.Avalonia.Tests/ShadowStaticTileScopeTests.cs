using System.Numerics;
using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>
/// Bounded static shadow invalidation: a changed static cell only stales the cascade tiles whose static cull
/// sphere (tile centre, extent * 1.5) it reaches, the same test DrawShadowBatches culls cells with.
/// </summary>
public sealed class ShadowStaticTileScopeTests
{
    [Theory]
    [InlineData(500, 2000, 4, false, true)]   // inside the interval: wait
    [InlineData(2500, 2000, 4, false, false)] // interval elapsed: apply
    [InlineData(500, 0, 4, false, false)]     // pacing off: apply every capture
    [InlineData(500, 2000, 128, false, false)] // half of the 256 limit pending: apply before overflow invalidates all
    [InlineData(500, 2000, 4, true, false)]   // frozen clock (fixture/regression): apply immediately
    public void BoundedStaticChangesArePacedUnlessFullOrFrozen(long since, long interval, int pending, bool frozen, bool defer)
    {
        Assert.Equal(defer, WorldViewport.ShouldDeferShadowStaticApply(since, interval, pending, 256, frozen));
    }

    [Fact]
    public void CellInsideTheTileCullSphereTouchesIt()
    {
        Vector4[] bounds = [new Vector4(10, 0, 0, 2)];

        Assert.True(WorldViewport.AnyBoundsTouchSphere(bounds, Vector3.Zero, 50.4f));
    }

    [Fact]
    public void CellReachingTheSphereEdgeWithItsRadiusTouchesIt()
    {
        // 55 m away, 5 m radius, 50.4 m cull range: the cell's edge is 0.4 m inside.
        Vector4[] bounds = [new Vector4(0, 0, 55, 5)];

        Assert.True(WorldViewport.AnyBoundsTouchSphere(bounds, Vector3.Zero, 50.4f));
    }

    [Fact]
    public void DistantCellsLeaveTheTileAlone()
    {
        // The near tile (33.6 m extent → 50.4 m cull) of a camera at the origin ignores a cell 120 m away.
        Vector4[] bounds = [new Vector4(120, 0, 0, 16), new Vector4(0, 0, -90, 20)];

        Assert.False(WorldViewport.AnyBoundsTouchSphere(bounds, Vector3.Zero, 50.4f));
    }

    [Fact]
    public void AnyTouchingCellInTheListCounts()
    {
        Vector4[] bounds = [new Vector4(300, 0, 0, 10), new Vector4(0, 20, 0, 1)];

        Assert.True(WorldViewport.AnyBoundsTouchSphere(bounds, Vector3.Zero, 50.4f));
        Assert.False(WorldViewport.AnyBoundsTouchSphere(ReadOnlySpan<Vector4>.Empty, Vector3.Zero, 50.4f));
    }
}
