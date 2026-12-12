using System.Numerics;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldPointAtTests
{
    private static WorldSceneObject Box(Guid id, WorldPrimitiveShape shape = WorldPrimitiveShape.Box) => new(
        id,
        7,
        0,
        Vector3.Zero,
        Quaternion.Identity,
        Vector3.One,
        shape,
        Vector4.One);

    [Fact]
    public void SelectionRequestCarriesTheObjectLocalOffset()
    {
        var box = Box(Guid.NewGuid());
        var offset = new Vector3(1, 2, 3);

        var request = WorldViewport.CreatePointAtRequest(box, offset, grab: false);

        Assert.NotNull(request);
        Assert.Equal(box.Id, request!.ObjectId);
        Assert.Equal(offset, request.LocalOffset);
        Assert.False(request.Grab);
    }

    [Fact]
    public void GrabRequestsCarryTheGrabFlag()
    {
        var box = Box(Guid.NewGuid());

        var request = WorldViewport.CreatePointAtRequest(box, Vector3.Zero, grab: true);

        Assert.NotNull(request);
        Assert.Equal(box.Id, request!.ObjectId);
        Assert.True(request.Grab);
    }

    [Fact]
    public void ClearingAndUnhintableTargetsProduceNoRequest()
    {
        var avatar = Box(Guid.NewGuid(), WorldPrimitiveShape.Avatar);
        var attachment = Box(Guid.NewGuid()) with { AttachmentPoint = 1 };

        // LLAgentCamera::setPointAt refuses avatars and attachments; the viewport then publishes a clear.
        Assert.Null(WorldViewport.CreatePointAtRequest(null, Vector3.Zero, grab: false));
        Assert.Null(WorldViewport.CreatePointAtRequest(avatar, Vector3.Zero, grab: false));
        Assert.Null(WorldViewport.CreatePointAtRequest(attachment, Vector3.Zero, grab: false));
    }

    [Fact]
    public void AChildOfAnAvatarIsUnhintableThroughTheParentChain()
    {
        var parentId = 4242u;
        var avatarParent = Box(Guid.NewGuid(), WorldPrimitiveShape.Avatar) with { LocalId = parentId };
        var child = Box(Guid.NewGuid()) with { ParentLocalId = parentId };

        var request = WorldViewport.CreatePointAtRequest(
            child,
            Vector3.Zero,
            grab: false,
            localId => localId == parentId ? avatarParent : null);

        Assert.Null(request);
    }

    [Fact]
    public void LocalOffsetUndoesTheObjectRotation()
    {
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2);
        var box = Box(Guid.NewGuid()) with { Position = new Vector3(10, 20, 30), Rotation = rotation };

        // A hit one metre along world +X from a prim yawed -90° is one metre along its local +Y.
        var offset = WorldViewport.PointAtLocalOffset(box, new Vector3(11, 20, 30));

        Assert.Equal(0f, offset.X, 4);
        Assert.Equal(1f, offset.Y, 4);
        Assert.Equal(0f, offset.Z, 4);
    }
}
