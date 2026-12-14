using System.Numerics;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ObjectWorldPoseResolverTests
{
    [Fact]
    public void ComposesAChildsWorldPoseThroughItsRotatedParent()
    {
        var root = Snapshot(1, 0, new Vector3(10, 0, 0), QuarterTurn());
        var child = Snapshot(2, 1, new Vector3(2, 0, 0), Quaternion.Identity);
        var resolver = new ObjectWorldPoseResolver([root, child]);

        Assert.True(resolver.TryGetWorldPose(child.Id, out var position, out var rotation));

        // +X in a parent turned 90 degrees about Z points along +Y.
        Assert.Equal(10f, position.X, 3);
        Assert.Equal(2f, position.Y, 3);
        Assert.Equal(0f, position.Z, 3);
        Assert.True(Quaternion.Dot(Quaternion.Normalize(rotation), QuarterTurn()) > 0.9999f);
    }

    [Fact]
    public void ConvertsAWorldDeltaBackIntoTheParentFrame()
    {
        var root = Snapshot(1, 0, new Vector3(10, 0, 0), QuarterTurn());
        var child = Snapshot(2, 1, new Vector3(2, 0, 0), Quaternion.Identity);
        var resolver = new ObjectWorldPoseResolver([root, child]);

        Assert.True(resolver.TryToParentLocal(child.Id, new Vector3(10, 3, 0), null, out var localPosition, out _));
        // World +Y is parent-local +X after the parent's 90 degree turn.
        Assert.Equal(3f, localPosition.X, 3);
        Assert.Equal(0f, localPosition.Y, 3);
        Assert.Equal(0f, localPosition.Z, 3);

        Assert.True(resolver.TryToWorld(child.Id, new Vector3(0, 1, 0), Quaternion.Identity, out var worldPosition, out var worldRotation));
        // Parent-local +Y is world -X before the parent translation.
        Assert.Equal(9f, worldPosition.X, 3);
        Assert.Equal(0f, worldPosition.Y, 3);
        Assert.True(Quaternion.Dot(Quaternion.Normalize(worldRotation), QuarterTurn()) > 0.9999f);
    }

    [Fact]
    public void ComposesNestedLinksetParents()
    {
        var root = Snapshot(1, 0, new Vector3(1, 0, 0), Quaternion.Identity);
        var middle = Snapshot(2, 1, new Vector3(1, 0, 0), QuarterTurn());
        var leaf = Snapshot(3, 2, new Vector3(1, 0, 0), Quaternion.Identity);
        var resolver = new ObjectWorldPoseResolver([root, middle, leaf]);

        Assert.True(resolver.TryGetWorldPose(leaf.Id, out var position, out var rotation));

        // (1,0,0) root + (1,0,0) middle + leaf's (1,0,0) turned by the middle's 90 degrees.
        Assert.Equal(2f, position.X, 3);
        Assert.Equal(1f, position.Y, 3);
        Assert.Equal(0f, position.Z, 3);
        Assert.True(Quaternion.Dot(Quaternion.Normalize(rotation), QuarterTurn()) > 0.9999f);
    }

    [Fact]
    public void AMissingParentFailsTheConversion()
    {
        var orphan = Snapshot(7, 9, Vector3.One, Quaternion.Identity);
        var resolver = new ObjectWorldPoseResolver([orphan]);

        Assert.False(resolver.TryGetWorldPose(orphan.Id, out _, out _));
        Assert.False(resolver.TryToParentLocal(orphan.Id, Vector3.Zero, null, out _, out _));
    }

    private static Quaternion QuarterTurn()
    {
        return Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);
    }

    private static WorldObjectSnapshot Snapshot(uint localId, uint parentLocalId, Vector3 position, Quaternion rotation)
    {
        return new WorldObjectSnapshot(
            Guid.NewGuid(),
            RegionHandle: 1,
            localId,
            parentLocalId,
            position,
            rotation,
            Vector3.One,
            ObjectFlags.None,
            null);
    }
}
