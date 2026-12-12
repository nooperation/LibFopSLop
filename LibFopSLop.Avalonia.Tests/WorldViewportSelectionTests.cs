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
    public void RightPressRaisesTheContextRequestBeforeRelease()
    {
        var viewport = new WorldViewport();
        var requests = new List<WorldViewport.WorldObjectContextRequest>();
        viewport.ObjectContextRequested += (_, request) => requests.Add(request);

        viewport.InjectPointerPressed(10, 10, "right");

        var request = Assert.Single(requests);
        Assert.Equal(Guid.Empty, request.ObjectId);
        Assert.Null(request.FocusPosition);
        Assert.Null(request.Surface);
        Assert.False(request.IsAvatar);
        Assert.False(request.IsAttachment);
        Assert.True(request.IsTransientSelection);

        // Releasing the button must not raise a second request now that the menu opens on press.
        viewport.InjectPointerReleased();
        Assert.Single(requests);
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
