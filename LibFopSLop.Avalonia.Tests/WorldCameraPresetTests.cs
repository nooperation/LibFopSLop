using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldCameraPresetTests
{
    private static readonly Vector3 Avatar = new(100f, 50f, 20f);

    [Fact]
    public void RearPresetMatchesTheOriginalRearViewFormula()
    {
        var heading = Vector3.Normalize(new Vector3(0.6f, 0.8f, 0f));
        var pitch = MathF.Atan2(0.75f, 3f) + 0.2f;
        var distance = MathF.Sqrt(9f + 0.5625f) * 1.7f;
        var pose = WorldCamera.CalculateViewPose((Avatar, heading, 0.4f, pitch, distance));

        // Focus one metre ahead and up; the camera offset is measured from mThirdPersonHeadOffset (0, 0, 1), so the
        // default eye-from-focus is (-4, 0, 0.75), orbited and scaled.
        var defaultOffset = new Vector3(-4f, 0f, 0.75f);
        var viewHeading = Vector3.Transform(heading, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.4f));
        var focus = Avatar + heading + Vector3.UnitZ;
        var elevation = MathF.Atan2(defaultOffset.Z, -defaultOffset.X) + pitch - MathF.Atan2(0.75f, 3f);
        var radius = defaultOffset.Length() * distance / MathF.Sqrt(9f + 0.5625f);
        var eye = focus - viewHeading * (MathF.Cos(elevation) * radius) + Vector3.UnitZ * (MathF.Sin(elevation) * radius);

        Assert.Equal(focus, pose.Focus);
        Assert.True(Vector3.Distance(eye, pose.Eye) < 1e-5f);
    }

    [Fact]
    public void DefaultPosesPlaceTheCameraAtEachPresetsOfficialOffset()
    {
        var heading = Vector3.UnitY;
        var left = -Vector3.UnitX;
        var view = (Avatar, heading, 0f, MathF.Atan2(0.75f, 3f), MathF.Sqrt(9f + 0.5625f));

        var front = WorldCamera.CalculateViewPose(view, WorldCameraPreset.Front);
        Assert.True(Vector3.Distance(Avatar, front.Focus) < 1e-5f);
        Assert.True(Vector3.Distance(Avatar + heading * 2.2f + Vector3.UnitZ, front.Eye) < 1e-4f);

        var side = WorldCamera.CalculateViewPose(view, WorldCameraPreset.Side);
        Assert.True(Vector3.Distance(Avatar + heading * 1.5f + left * 0.7f + Vector3.UnitZ, side.Focus) < 1e-5f);
        Assert.True(Vector3.Distance(Avatar - heading + left * 0.7f + Vector3.UnitZ * 1.5f, side.Eye) < 1e-4f);

        var rear = WorldCamera.CalculateViewPose(view, WorldCameraPreset.Rear);
        Assert.True(Vector3.Distance(Avatar - heading * 3f + Vector3.UnitZ * 1.75f, rear.Eye) < 1e-4f);
    }

    [Fact]
    public void ChangingThePresetResetsOrbitAndZoom()
    {
        var camera = new WorldCamera();
        camera.Orbit(0.5f, 0.1f);
        camera.Preset = WorldCameraPreset.Front;
        var view = camera.CaptureView();
        Assert.Equal(0f, view.OrbitYaw);
        Assert.Equal(MathF.Atan2(0.75f, 3f), view.OrbitPitch, 5);
        Assert.Equal(WorldCameraPreset.Front, camera.Preset);
    }

    [Fact]
    public void ASavedViewShowsTheSameAgainAndFollowsTheAvatar()
    {
        var camera = new WorldCamera();
        camera.Update(Avatar, Vector3.UnitX);
        camera.Orbit(0.8f, 0.2f);
        camera.Zoom(2f);
        Settle(camera);
        var wanted = camera.CapturePose();
        var offsets = camera.MeasureOwnView()!.Value;

        camera.SetOwnView(offsets);
        Settle(camera);
        var saved = camera.CapturePose();
        Assert.True(Vector3.Distance(wanted.Eye, saved.Eye) < 1e-3f);
        Assert.True(Vector3.Distance(wanted.Focus, saved.Focus) < 1e-3f);
        Assert.Equal(0f, camera.CaptureView().OrbitYaw);

        // A quarter turn of the avatar turns the view with it
        Settle(camera, Vector3.UnitY);
        var offset = wanted.Eye - Avatar;
        Assert.True(Vector3.Distance(Avatar + new Vector3(-offset.Y, offset.X, offset.Z), camera.CapturePose().Eye) < 1e-3f);

        camera.SetOwnView(null);
        Settle(camera, Vector3.UnitY);
        Assert.True(Vector3.Distance(Avatar - Vector3.UnitY * 3f + Vector3.UnitZ * 1.75f, camera.CapturePose().Eye) < 1e-3f);
    }

    [Fact]
    public void AViewFarFromTheAvatarCannotBeSaved()
    {
        var camera = new WorldCamera();
        camera.Update(Avatar, Vector3.UnitX);
        camera.AnimateTo(Avatar + new Vector3(100f, 0f, 0f), Avatar + new Vector3(102f, 0f, 0f));
        Assert.Null(camera.MeasureOwnView());
    }

    [Fact]
    public void CustomizeZoomStaysWithinTheAppearanceRange()
    {
        var camera = new WorldCamera();
        camera.Update(Avatar, Vector3.UnitX);
        camera.AnimateTo(Avatar + new Vector3(-2f, 0f, 0f), Avatar);
        camera.CustomizeZoomLimits = true;
        camera.Zoom(-100f);
        Settle(camera);
        var far = camera.CapturePose();
        Assert.Equal(8f, Vector3.Distance(far.Eye, far.Focus), 3);
        camera.Zoom(200f);
        Settle(camera);
        var near = camera.CapturePose();
        Assert.Equal(0.39f, Vector3.Distance(near.Eye, near.Focus), 3);

        camera.CustomizeZoomLimits = false;
        camera.Zoom(-100f);
        Settle(camera);
        var free = camera.CapturePose();
        Assert.True(Vector3.Distance(free.Eye, free.Focus) > 8.5f);
    }

    /// <summary>Runs the camera past its transition and smoothing so the captured pose is the target.</summary>
    private static void Settle(WorldCamera camera) => Settle(camera, Vector3.UnitX);

    private static void Settle(WorldCamera camera, Vector3 heading)
    {
        for (var step = 0; step < 200; step++)
        {
            camera.Update(Avatar, heading);
            camera.Advance(0.05f);
        }
    }
}
