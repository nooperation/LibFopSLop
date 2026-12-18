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

        // The pre-preset formula: focus one metre ahead and up; offset (-4, 0, -0.25) orbited and scaled.
        var defaultOffset = new Vector3(-4f, 0f, -0.25f);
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
        Assert.True(Vector3.Distance(Avatar + heading * 2.2f, front.Eye) < 1e-4f);

        var side = WorldCamera.CalculateViewPose(view, WorldCameraPreset.Side);
        Assert.True(Vector3.Distance(Avatar + heading * 1.5f + left * 0.7f + Vector3.UnitZ, side.Focus) < 1e-5f);
        Assert.True(Vector3.Distance(Avatar - heading + left * 0.7f + Vector3.UnitZ * 0.5f, side.Eye) < 1e-4f);

        var rear = WorldCamera.CalculateViewPose(view, WorldCameraPreset.Rear);
        Assert.True(Vector3.Distance(Avatar - heading * 3f + Vector3.UnitZ * 0.75f, rear.Eye) < 1e-4f);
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
}
