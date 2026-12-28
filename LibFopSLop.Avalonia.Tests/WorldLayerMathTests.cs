using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldLayerMathTests
{
    private static WorldCameraPose Pose(Vector3 eye, float yaw, float pitch = 0f)
    {
        var forward = new Vector3(MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Cos(pitch) * MathF.Cos(yaw), MathF.Sin(pitch));
        return new WorldCameraPose(eye, eye + (forward * 4f));
    }

    private static void AssertClose(Vector3 expected, Vector3 actual, float tolerance = 0.001f)
    {
        Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"{expected} against {actual}");
    }

    [Fact]
    public void AStandingCameraIsExpectedWhereItIs()
    {
        var pose = Pose(new Vector3(200f, 40f, 25f), 1f, -0.3f);
        var lead = WorldLayerMath.Lead(pose, pose, 6f, 1.5f, 0.12f);
        AssertClose(pose.Eye, lead.Eye);
        AssertClose(pose.Focus, lead.Focus);
        AssertClose(pose.Up, lead.Up);
    }

    [Theory]
    [InlineData(0.01f, 0f)]
    [InlineData(-0.01f, 0f)]
    [InlineData(0f, 0.01f)]
    public void ATurnGoesOn(float yaw, float pitch)
    {
        var eye = new Vector3(128f, 128f, 25f);
        var lead = WorldLayerMath.Lead(Pose(eye, 0.5f), Pose(eye, 0.5f + yaw, pitch), 4f, 1.5f, 0.12f);
        AssertClose(eye, lead.Eye);
        AssertClose(Pose(eye, 0.5f + (yaw * 5f), pitch * 5f).Focus, lead.Focus);
    }

    [Fact]
    public void AMoveGoesOnButNotTooFar()
    {
        var before = Pose(new Vector3(10f, 10f, 25f), 0f);
        AssertClose(new Vector3(10.5f, 10f, 25f), WorldLayerMath.Lead(before, Pose(new Vector3(10.1f, 10f, 25f), 0f), 4f, 1.5f, 0.12f).Eye);
        AssertClose(new Vector3(12.5f, 10f, 25f), WorldLayerMath.Lead(before, Pose(new Vector3(11f, 10f, 25f), 0f), 4f, 1.5f, 0.12f).Eye);
        var turned = WorldLayerMath.Lead(before, Pose(before.Eye, 0.1f), 4f, 1.5f, 0.12f);
        AssertClose(Pose(before.Eye, 0.22f).Focus, turned.Focus);
    }

    [Fact]
    public void DriftIsTheWorseOfMovementAndTurn()
    {
        var eye = new Vector3(10f, 10f, 25f);
        var pose = Pose(eye, 0.5f);
        Assert.Equal(0f, WorldLayerMath.Drift(pose, pose, 0.1f, 0.04f));
        Assert.Equal(0.5f, WorldLayerMath.Drift(pose, Pose(eye, 0.52f), 0.1f, 0.04f), 0.01f);
        Assert.Equal(2f, WorldLayerMath.Drift(pose, Pose(eye + new Vector3(0.2f, 0f, 0f), 0.52f), 0.1f, 0.04f), 0.01f);
        Assert.Equal(1f, WorldLayerMath.Drift(pose, pose with { Up = Vector3.Normalize(new Vector3(0.04f, 0f, 1f)) }, 0.1f, 0.04f), 0.01f);
    }

    [Theory]
    [InlineData(0f, 4, 6f)]
    [InlineData(1f, 4, 6f)]
    [InlineData(0.5f, 4, 6f)]
    [InlineData(0.1f, 6, 16f)]
    [InlineData(0.001f, 12, 1012f)]
    public void ASlowCameraTakesItsTime(float drift, int frames, float lead)
    {
        var plan = WorldLayerMath.PlanPicture(drift, 4, 12);
        Assert.Equal(frames, plan.Frames);
        Assert.Equal(lead, plan.Lead, 0.01f);
    }

    [Theory]
    [InlineData(0.02f)]
    [InlineData(0.1f)]
    [InlineData(0.15f)]
    public void APictureIsReadyAndGoneWithinItsReach(float drift)
    {
        // At an even speed: how far the camera is from the picture's own when the picture is ready
        var plan = WorldLayerMath.PlanPicture(drift, 4, 12);
        Assert.True(MathF.Abs(plan.Lead - plan.Frames) * drift <= 1.001f);
    }

    [Fact]
    public void LookingStraightDownIsNoSpecialCase()
    {
        var eye = new Vector3(10f, 10f, 25f);
        var down = new WorldCameraPose(eye, eye - (Vector3.UnitZ * 4f));
        var lead = WorldLayerMath.Lead(down, down, 4f, 1.5f, 0.12f);
        AssertClose(down.Focus, lead.Focus);
    }
}
