using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldViewportSelectionTests
{
    [Fact]
    public void CaptureCameraStateReportsTheLiveCamera()
    {
        var viewport = new WorldViewport { Camera = new WorldCamera() };
        viewport.Camera.Update(new System.Numerics.Vector3(100, 100, 30), System.Numerics.Vector3.UnitY);

        var state = viewport.CaptureCameraState();
        Assert.True(state.FollowingAvatar);
        Assert.False(state.Mouselook);
        Assert.False(state.ViewportMouselook);
        Assert.Equal(Guid.Empty, state.FocusObjectId);
        Assert.Equal(WorldCameraInput.None, state.HeldInput);
        Assert.Null(state.ConstraintPlane);
        Assert.Equal(viewport.Camera.CapturePose().Eye, state.Pose.Eye);
    }

    [Fact]
    public void RightPressOnEmptySkyRaisesNoContextRequest()
    {
        var viewport = new WorldViewport();
        var requests = new List<WorldViewport.WorldObjectContextRequest>();
        viewport.ObjectContextRequested += (_, request) => requests.Add(request);

        // LLToolPie::handleRightMouseDown shows no pie for an empty sky/pick.
        viewport.InjectPointerPressed(10, 10, "right");
        Assert.Empty(requests);

        viewport.InjectPointerReleased();
        Assert.Empty(requests);
    }

    [Fact]
    public void SelectObjectExtendBuildsAUnionSelectionAndTogglesFamilies()
    {
        var scene = new WorldScene();
        var rootA = CreateObject(1, 0);
        var childA = CreateObject(2, 1);
        var rootB = CreateObject(3, 0);
        scene.AddOrUpdate(rootA);
        scene.AddOrUpdate(childA);
        scene.AddOrUpdate(rootB);
        var viewport = new WorldViewport { Scene = scene };

        // Selecting a child expands to its linkset root.
        Assert.True(viewport.SelectObject(childA.Id));
        Assert.Equal([rootA.Id], viewport.SelectedRootIds);
        Assert.Equal(childA.Id, viewport.SelectedObjectId);

        // Extend adds the other family and keeps the focus on the newly clicked root.
        Assert.True(viewport.SelectObject(rootB.Id, extend: true));
        Assert.Equal(new[] { rootA.Id, rootB.Id }.Order().ToArray(), viewport.SelectedRootIds);
        Assert.Equal(2, viewport.SelectedRootCount);
        Assert.Equal(rootB.Id, viewport.SelectedObjectId);

        // Extending over a selected family removes it; the focus moves to the survivor.
        Assert.True(viewport.SelectObject(childA.Id, extend: true));
        Assert.Equal([rootB.Id], viewport.SelectedRootIds);
        Assert.Equal(rootB.Id, viewport.SelectedObjectId);
        Assert.True(viewport.HasSelectedObject);

        viewport.ClearSelection();
        Assert.Empty(viewport.SelectedRootIds);
        Assert.Null(viewport.SelectedObjectId);
        Assert.False(viewport.HasSelectedObject);

        Assert.False(viewport.SelectObject(Guid.NewGuid(), extend: true));
    }

    [Fact]
    public void SelectingAnAttachmentStopsAtTheAttachedRoot()
    {
        var scene = new WorldScene();
        var avatar = CreateObject(100, 0) with { Shape = WorldPrimitiveShape.Avatar };
        var attachmentRoot = CreateObject(1, 100) with { AttachmentPoint = 34 };
        var attachmentChild = CreateObject(2, 1);
        scene.AddOrUpdate(avatar);
        scene.AddOrUpdate(attachmentRoot);
        scene.AddOrUpdate(attachmentChild);
        var viewport = new WorldViewport { Scene = scene };

        Assert.True(viewport.SelectObject(attachmentChild.Id));
        // The avatar is the parent, not part of the attachment linkset.
        Assert.Equal([attachmentRoot.Id], viewport.SelectedRootIds);
    }

    [Fact]
    public void EditLinkedPartsSelectsIndividualPrimsAndDoesNotExpandTheFamily()
    {
        var scene = new WorldScene();
        var root = CreateObject(1, 0);
        var child = CreateObject(2, 1);
        var sibling = CreateObject(3, 1);
        scene.AddOrUpdate(root);
        scene.AddOrUpdate(child);
        scene.AddOrUpdate(sibling);
        var viewport = new WorldViewport { Scene = scene, EditLinkedParts = true };

        // The clicked child is the selection; the root and sibling stay unselected.
        Assert.True(viewport.SelectObject(child.Id));
        Assert.Equal([child.Id], viewport.SelectedRootIds);
        Assert.Equal(child.Id, viewport.SelectedObjectId);
        // The silhouette family is the exact part, not its linkset.
        Assert.Equal([child.Id], viewport.SelectionFamilyIds);

        // Shift-click adds another individual part.
        Assert.True(viewport.SelectObject(sibling.Id, extend: true));
        Assert.Equal(new[] { child.Id, sibling.Id }.Order().ToArray(), viewport.SelectedRootIds);
        Assert.Equal(new[] { child.Id, sibling.Id }.Order().ToArray(), viewport.SelectionFamilyIds.Order().ToArray());

        // Toggling the tool clears the selection so the root/part topology can never mix.
        viewport.EditLinkedParts = false;
        Assert.Empty(viewport.SelectedRootIds);
        Assert.Empty(viewport.SelectionFamilyIds);
    }

    [Fact]
    public void FaceSelectionTracksTextureEntriesAndTargetsTheExactPrim()
    {
        var scene = new WorldScene();
        var root = CreateObject(1, 0);
        var child = CreateObject(2, 1);
        var avatar = CreateObject(9, 0) with { Shape = WorldPrimitiveShape.Avatar };
        scene.AddOrUpdate(root);
        scene.AddOrUpdate(child);
        scene.AddOrUpdate(avatar);
        var viewport = new WorldViewport { Scene = scene, FaceSelectionEnabled = true };

        // LLToolFace selects the clicked prim, not its linkset root or family.
        Assert.True(viewport.SelectFace(child.Id, 3));
        Assert.Equal([child.Id], viewport.SelectedRootIds);
        Assert.Equal([child.Id], viewport.SelectionFamilyIds);
        Assert.Equal(new WorldFaceSelection(child.Id, 3), Assert.Single(viewport.SelectedFaces));

        // Shift adds another face on the same prim, then toggles it back off.
        Assert.True(viewport.SelectFace(child.Id, 4, extend: true));
        Assert.Equal(2, viewport.SelectedFaceCount);
        Assert.True(viewport.SelectFace(child.Id, 4, extend: true));
        Assert.Equal(1, viewport.SelectedFaceCount);
        Assert.Equal([child.Id], viewport.SelectedRootIds);

        // Plain selection replaces the face set.
        Assert.True(viewport.SelectFace(child.Id, 0));
        Assert.Equal(new WorldFaceSelection(child.Id, 0), Assert.Single(viewport.SelectedFaces));

        // Leaving the tool clears the TE-level selection but keeps the object selection.
        viewport.FaceSelectionEnabled = false;
        Assert.Empty(viewport.SelectedFaces);
        Assert.True(viewport.HasSelectedObject);

        // Avatars are never face-selectable.
        Assert.False(viewport.SelectFace(avatar.Id, 0));
        Assert.False(viewport.SelectFace(Guid.NewGuid(), 0));
        Assert.False(viewport.SelectFace(child.Id, -1));
    }

    [Fact]
    public void ClearingTheObjectSelectionAlsoClearsTheSelectedFaces()
    {
        var scene = new WorldScene();
        var prim = CreateObject(1, 0);
        scene.AddOrUpdate(prim);
        var viewport = new WorldViewport { Scene = scene };

        Assert.True(viewport.SelectFace(prim.Id, 2));
        Assert.True(viewport.HasSelectedObject);

        viewport.ClearSelection();
        Assert.Empty(viewport.SelectedFaces);
        Assert.False(viewport.HasSelectedObject);
    }

    private static WorldSceneObject CreateObject(uint localId, uint parentLocalId)
    {
        return new WorldSceneObject(
            Guid.NewGuid(),
            localId,
            parentLocalId,
            new System.Numerics.Vector3(localId * 4, parentLocalId * 4, 20),
            System.Numerics.Quaternion.Identity,
            System.Numerics.Vector3.One,
            WorldPrimitiveShape.Box,
            System.Numerics.Vector4.One);
    }

    [Fact]
    public void LeftPressDoesNotRaiseTheContextRequest()
    {
        var viewport = new WorldViewport();
        var requests = new List<WorldViewport.WorldObjectContextRequest>();
        viewport.ObjectContextRequested += (_, request) => requests.Add(request);

        viewport.InjectPointerPressed(10, 10, "left");
        viewport.InjectPointerReleased();

        Assert.Empty(requests);
    }

    [Theory]
    // A typed action on the clicked part wins over the linkset root.
    [InlineData(ObjectClickAction.Sit, ObjectClickAction.Pay, ObjectClickAction.Sit)]
    // An untouched part inherits the root's action.
    [InlineData(ObjectClickAction.Touch, ObjectClickAction.Sit, ObjectClickAction.Sit)]
    [InlineData(ObjectClickAction.Touch, ObjectClickAction.Pay, ObjectClickAction.Pay)]
    // A disabled root disables the linkset unless the part defines its own action.
    [InlineData(ObjectClickAction.Touch, ObjectClickAction.Disabled, ObjectClickAction.Touch)]
    [InlineData(ObjectClickAction.Zoom, ObjectClickAction.Disabled, ObjectClickAction.Zoom)]
    // Nothing set on either: plain touch.
    [InlineData(ObjectClickAction.Touch, ObjectClickAction.Touch, ObjectClickAction.Touch)]
    public void ClickActionsResolveLikeFinalClickAction(
        ObjectClickAction objectAction,
        ObjectClickAction parentAction,
        ObjectClickAction expected)
    {
        Assert.Equal(expected, WorldViewport.ResolveClickAction(objectAction, parentAction));
    }
}
