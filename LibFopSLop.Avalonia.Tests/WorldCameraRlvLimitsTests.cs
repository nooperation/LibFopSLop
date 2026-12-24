using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldCameraRlvLimitsTests
{
    private static readonly Vector3 Avatar = new(100f, 50f, 20f);

    // The distance limits are measured from the head, the mouselook eye height (0.7 m) above the avatar position.
    private static readonly Vector3 Head = Avatar + new Vector3(0f, 0f, 0.7f);

    private static WorldCamera NewCamera()
    {
        var camera = new WorldCamera();
        camera.Update(Avatar, Vector3.UnitX);
        return camera;
    }

    private static float EyeDistance(WorldCamera camera) => Vector3.Distance(camera.CapturePose().Eye, Head);

    [Fact]
    public void MaximumDistance_PullsTheEyeIn()
    {
        var camera = NewCamera();
        Assert.True(EyeDistance(camera) > 2f);

        camera.SetRlvLimits(new WorldCameraRlvLimits(null, 1.5f, null, null, false));

        Assert.Equal(1.5f, EyeDistance(camera), 3);
        Assert.Equal(1.5f, camera.AvatarDistance(), 3);
    }

    [Fact]
    public void MinimumDistance_PushesTheEyeOut()
    {
        var camera = NewCamera();

        camera.SetRlvLimits(new WorldCameraRlvLimits(10f, null, null, null, false));

        Assert.Equal(10f, EyeDistance(camera), 3);
    }

    [Fact]
    public void ZoomingPastTheMaximum_DoesNotRunAway()
    {
        var camera = NewCamera();
        camera.SetRlvLimits(new WorldCameraRlvLimits(null, 2f, null, null, false));

        camera.Zoom(-40f);
        Assert.Equal(2f, EyeDistance(camera), 3);

        // Without the guard the stored zoom would sit far out and one step in would still be clamped at 2 m.
        camera.Zoom(3f);
        Assert.True(EyeDistance(camera) < 1.99f);
    }

    [Fact]
    public void ClearingTheLimits_FreesTheCamera()
    {
        var camera = NewCamera();
        var free = EyeDistance(camera);
        camera.SetRlvLimits(new WorldCameraRlvLimits(null, 1f, null, null, false));

        camera.SetRlvLimits(default);

        Assert.Equal(free, EyeDistance(camera), 3);
    }

    [Fact]
    public void MouselookIsNotClamped()
    {
        var camera = NewCamera();
        camera.SetRlvLimits(new WorldCameraRlvLimits(5f, null, null, null, false));

        camera.Mouselook = true;

        Assert.Equal(0f, EyeDistance(camera), 3);
    }

    [Fact]
    public void FieldOfViewLimits_HoldTheAngleAndRestoreTheUsersOwn()
    {
        var camera = NewCamera();
        camera.FieldOfView = 1.2f;

        camera.SetRlvLimits(new WorldCameraRlvLimits(null, null, 0.3f, 0.8f, false));
        Assert.Equal(0.8f, camera.CaptureFieldOfView(), 4);

        camera.FieldOfView = 0.1f;
        Assert.Equal(0.3f, camera.FieldOfView, 4);
        camera.ZoomFieldOfView(10f);
        Assert.Equal(0.8f, camera.FieldOfView, 4);

        camera.SetRlvLimits(default);
        Assert.Equal(1.2f, camera.FieldOfView, 4);
    }

    [Fact]
    public void FocusLock_ReturnsToTheAvatarAndRefusesOtherFocus()
    {
        var camera = NewCamera();
        camera.FocusAt(Avatar + new Vector3(5f, 5f, 0f));
        Assert.NotNull(camera.FocusPoint);

        camera.SetRlvLimits(new WorldCameraRlvLimits(null, null, null, null, true));
        Assert.Null(camera.FocusPoint);

        camera.FocusAt(Avatar + new Vector3(5f, 5f, 0f));
        camera.FrameAt(Avatar + new Vector3(5f, 5f, 0f), 2f);
        camera.Pan(1f, 1f);
        Assert.Null(camera.FocusPoint);

        camera.SetRlvLimits(default);
        camera.FocusAt(Avatar + new Vector3(5f, 5f, 0f));
        Assert.NotNull(camera.FocusPoint);
    }
}
