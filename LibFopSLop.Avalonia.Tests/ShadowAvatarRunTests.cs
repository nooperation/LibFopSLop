using System.Numerics;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ShadowAvatarRunTests
{
    private static WorldDrawBatch Batch(int start, int count, int root = 3, int skinBase = 0, WorldAlphaMode alpha = WorldAlphaMode.Opaque, bool doubleSided = false)
    {
        return new WorldDrawBatch(start, count, new WorldSurfaceMaterial { AlphaMode = alpha, DoubleSided = doubleSided }, Vector3.Zero, false, [])
        {
            SkinRoot = root,
            SkinBase = skinBase,
        };
    }

    [Fact]
    public void AdjacentOpaqueBatchesOfOnePaletteExtendARun()
    {
        var run = Batch(0, 30);
        Assert.True(WorldViewport.CanExtendShadowRun(run, 0, 30, Batch(30, 12)));
        // A gap, another avatar, another attachment palette or a different cull mode starts a new draw.
        Assert.False(WorldViewport.CanExtendShadowRun(run, 0, 30, Batch(33, 12)));
        Assert.False(WorldViewport.CanExtendShadowRun(run, 0, 30, Batch(30, 12, root: 4)));
        Assert.False(WorldViewport.CanExtendShadowRun(run, 0, 30, Batch(30, 12, skinBase: 70)));
        Assert.False(WorldViewport.CanExtendShadowRun(run, 0, 30, Batch(30, 12, doubleSided: true)));
    }

    [Fact]
    public void OnlyOpaqueBatchesJoinRuns()
    {
        Assert.True(WorldViewport.IsOpaqueShadowCaster(Batch(0, 3)));
        Assert.False(WorldViewport.IsOpaqueShadowCaster(Batch(0, 3, alpha: WorldAlphaMode.Mask)));
        Assert.False(WorldViewport.IsOpaqueShadowCaster(Batch(0, 3, alpha: WorldAlphaMode.Blend)));
    }
}
