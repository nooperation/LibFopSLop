using System.Numerics;
using System.Runtime.CompilerServices;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldSceneReleaseTests
{
    /// <summary>The phone clears the scene when the 3D world is closed, and then nobody asks for another capture.</summary>
    [Fact]
    public void AClearedSceneKeepsNoneOfItsObjects()
    {
        var scene = new WorldScene();
        var worldObject = FillAndCapture(scene);

        scene.Clear();
        WorldSnapshotIndex.Forget();
        for (var round = 0; round < 3 && worldObject.IsAlive; round++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(worldObject.IsAlive);
        Assert.Empty(scene.Capture().Objects);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference FillAndCapture(WorldScene scene)
    {
        var worldObject = new WorldSceneObject(Guid.NewGuid(), 7, 0, Vector3.Zero, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One);
        scene.AddOrUpdate(worldObject);
        var full = scene.Capture();
        Assert.Single(WorldSnapshotIndex.ObjectsById(full));
        Assert.Single(full.Objects);
        Assert.Single(scene.Capture(includeAttachmentState: false).Objects);
        return new WeakReference(full.Objects[0]);
    }
}
