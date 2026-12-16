using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ScenePositionResolverTests
{
    [Fact]
    public void SeatedAvatarUsesTheSeatWorldPosition()
    {
        var seat = Snapshot(localId: 500, parentLocalId: 0, new Vector3(100, 100, 20), Quaternion.Identity);
        var avatar = new SceneEntity(Guid.NewGuid(), 0, 600, 500, new Vector3(0, 0, 1));

        var position = ScenePositionResolver.ResolveSeatedAvatarPosition(avatar, [seat]);

        Assert.Equal(new Vector3(100, 100, 21), position);
    }

    [Fact]
    public void NestedSeatTransformsAreComposed()
    {
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var root = Snapshot(localId: 100, parentLocalId: 0, new Vector3(10, 10, 0), rotation);
        var seat = Snapshot(localId: 101, parentLocalId: 100, new Vector3(2, 0, 0), Quaternion.Identity);
        var avatar = new SceneEntity(Guid.NewGuid(), 0, 600, 101, new Vector3(0, 0, 1));

        var position = ScenePositionResolver.ResolveSeatedAvatarPosition(avatar, [root, seat]);

        Assert.NotNull(position);
        Assert.Equal(10f, position.Value.X, 3);
        Assert.Equal(12f, position.Value.Y, 3);
        Assert.Equal(1f, position.Value.Z, 3);
    }

    [Fact]
    public void SeatedAvatarRotationIncludesRotatedSeatAndAvatarHeading()
    {
        var seatRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var avatarRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        var seat = Snapshot(localId: 500, parentLocalId: 0, new Vector3(100, 100, 20), seatRotation);
        var avatar = new SceneEntity(Guid.NewGuid(), 0, 600, 500, new Vector3(0, 0, 1))
        {
            Rotation = avatarRotation,
        };

        var transform = ScenePositionResolver.ResolveSeatedAvatarTransform(avatar, [seat]);

        Assert.NotNull(transform);
        Assert.True(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(seatRotation * avatarRotation), transform.Value.Rotation)) > 0.999f);
        Assert.Equal(new Vector3(100, 100, 21), transform.Value.Position);
    }

    [Fact]
    public void MissingSeatReturnsNull()
    {
        var avatar = new SceneEntity(Guid.NewGuid(), 0, 600, 999, new Vector3(0, 0, 1));

        Assert.Null(ScenePositionResolver.ResolveSeatedAvatarPosition(avatar, []));
    }

    [Fact]
    public void KeyedLookupMatchesTheListOverloadAndStopsParentCycles()
    {
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var root = Snapshot(localId: 100, parentLocalId: 0, new Vector3(10, 10, 0), rotation);
        var seat = Snapshot(localId: 101, parentLocalId: 100, new Vector3(2, 0, 0), Quaternion.Identity);
        var avatar = new SceneEntity(Guid.NewGuid(), 0, 600, 101, new Vector3(0, 0, 1));
        var table = new Dictionary<uint, WorldObjectSnapshot> { [100] = root, [101] = seat };

        var keyed = ScenePositionResolver.ResolveSeatedAvatarTransform(avatar, localId => table.GetValueOrDefault(localId));
        var listed = ScenePositionResolver.ResolveSeatedAvatarTransform(avatar, [root, seat]);
        Assert.Equal(listed, keyed);

        // A malformed two-prim parent cycle must terminate instead of recursing forever.
        var a = Snapshot(localId: 200, parentLocalId: 201, new Vector3(1, 0, 0), Quaternion.Identity);
        var b = Snapshot(localId: 201, parentLocalId: 200, new Vector3(1, 0, 0), Quaternion.Identity);
        var cyclic = new Dictionary<uint, WorldObjectSnapshot> { [200] = a, [201] = b };
        var seated = new SceneEntity(Guid.NewGuid(), 0, 601, 200, Vector3.Zero);
        Assert.NotNull(ScenePositionResolver.ResolveSeatedAvatarTransform(seated, localId => cyclic.GetValueOrDefault(localId)));
    }

    private static WorldObjectSnapshot Snapshot(
        uint localId,
        uint parentLocalId,
        Vector3 position,
        Quaternion rotation)
    {
        return new WorldObjectSnapshot(
            Guid.NewGuid(),
            0,
            localId,
            parentLocalId,
            position,
            rotation,
            null,
            ObjectFlags.None,
            null);
    }
}
