using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SecondLifeStandMotionTests
{
    private static readonly Vector3 Thigh = new(0f, 0f, -0.5f);
    private static readonly Vector3 Shin = new(0f, 0f, -0.5f);

    [Theory]
    [InlineData(0f, 0f, -0.8f)]
    [InlineData(0.2f, 0.1f, -0.85f)]
    [InlineData(-0.1f, -0.05f, -0.6f)]
    public void SolverPutsTheAnkleOnReachableGoals(float x, float y, float z)
    {
        // A slightly bent leg, like a stand pose, so the bend plane is defined.
        var kneeBase = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.2f);
        var goal = new Vector3(x, y, z);

        // With a b-axis perpendicular to the bend plane the roll turns about the goal axis: exact reach.
        var (hip, knee) = SecondLifeStandMotion.SolveRp3(
            Quaternion.Identity, Vector3.Zero, Quaternion.Identity, kneeBase, Thigh, Shin, goal,
            SecondLifeStandMotion.PoleVector, Vector3.UnitY);
        var ankle = Forward(Quaternion.Identity, hip, knee);
        Assert.True(Vector3.Distance(goal, ankle) < 1e-3f, $"{goal} vs {ankle}");

        // Upstream's (+-0.05, 1, 0) b-axis is not perpendicular, so shortestArc's roll axis is slightly off the goal
        // axis and the ankle lands within a few centimetres, as it does in the official viewer.
        (hip, knee) = SecondLifeStandMotion.SolveRp3(
            Quaternion.Identity, Vector3.Zero, Quaternion.Identity, kneeBase, Thigh, Shin, goal,
            SecondLifeStandMotion.PoleVector, SecondLifeStandMotion.LeftBAxis);
        ankle = Forward(Quaternion.Identity, hip, knee);
        Assert.True(Vector3.Distance(goal, ankle) < 0.03f, $"{goal} vs {ankle}");
    }

    [Fact]
    public void UnreachableGoalsStraightenTowardTheGoal()
    {
        var kneeBase = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.2f);
        var goal = new Vector3(0.3f, 0f, -2f);
        var (hip, knee) = SecondLifeStandMotion.SolveRp3(
            Quaternion.Identity, Vector3.Zero, Quaternion.Identity, kneeBase, Thigh, Shin, goal,
            SecondLifeStandMotion.PoleVector, SecondLifeStandMotion.LeftBAxis);
        var ankle = Forward(Quaternion.Identity, hip, knee);
        Assert.Equal(1f, ankle.Length(), 3);
        Assert.True(Vector3.Dot(Vector3.Normalize(ankle), Vector3.Normalize(goal)) > 0.9999f);
    }

    [Fact]
    public void PlantedAnkleTakesTheGroundNormalAsUp()
    {
        var normal = Vector3.Normalize(new Vector3(0.2f, 0f, 1f));
        var (hip, knee, ankle) = SecondLifeStandMotion.SolveLeg(
            Quaternion.Identity, Vector3.Zero, Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.2f),
            Thigh, Shin, Quaternion.Identity, new Vector3(0.05f, 0f, -0.9f), normal, SecondLifeStandMotion.LeftBAxis);
        // Row order: ankle, then knee, then hip.
        var ankleWorld = SecondLifeConstraintSolverAccess.Row(ankle, SecondLifeConstraintSolverAccess.Row(knee, hip));
        var up = Vector3.Transform(Vector3.UnitZ, ankleWorld);
        Assert.True(Vector3.Dot(up, normal) > 0.9999f, $"{up}");
        var forward = Vector3.Transform(Vector3.UnitX, ankleWorld);
        Assert.True(MathF.Abs(Vector3.Dot(forward, normal)) < 1e-4f, $"forward lies on the ground: {forward}");
    }

    [Fact]
    public void GroundPrefersAFootPlaneAboveTheLand()
    {
        var ankle = new Vector3(10f, 20f, 25.1f);
        var landNormal = Vector3.Normalize(new Vector3(0.1f, 0f, 1f));

        // No plane: the land under the ankle with its normal.
        var (land, normal) = SecondLifeStandMotion.ResolveGround(ankle, 24.5f, landNormal, Vector4.Zero);
        Assert.Equal(new Vector3(10f, 20f, 24.5f), land);
        Assert.Equal(landNormal, normal);

        // A floor at z = 25 is met before the land; the hit sits 0.05 m below it (Havok allowance).
        var (floor, floorNormal) = SecondLifeStandMotion.ResolveGround(ankle, 24.5f, landNormal, new Vector4(0f, 0f, 1f, 25f));
        Assert.Equal(24.95f, floor.Z, 4);
        Assert.Equal(Vector3.UnitZ, floorNormal);

        // A plane below the land loses to the land.
        var (under, _) = SecondLifeStandMotion.ResolveGround(ankle, 24.5f, landNormal, new Vector4(0f, 0f, 1f, 23f));
        Assert.Equal(24.5f, under.Z, 4);
    }

    [Fact]
    public void FootstepGroundUsesTheHalfMetreSegment()
    {
        // resolveHeightGlobal tests 0.5 m either side of the foot: a floor 0.8 m down clamps to the segment's end,
        // so the foot reads 0.5 m up (in the air), while the same floor 0.03 m down reads as standing.
        var foot = new Vector3(10f, 20f, 30f);
        var (far, _) = SecondLifeStandMotion.ResolveGround(foot, 5f, Vector3.UnitZ, new Vector4(0f, 0f, 1f, 29.2f), 0.5f);
        Assert.Equal(29.5f, far.Z, 4);

        var (near, _) = SecondLifeStandMotion.ResolveGround(foot, 5f, Vector3.UnitZ, new Vector4(0f, 0f, 1f, 30.02f), 0.5f);
        Assert.True(foot.Z - near.Z <= 0.05f);

        // Land within the segment still wins over a lower plane.
        var (land, _) = SecondLifeStandMotion.ResolveGround(foot, 29.9f, Vector3.UnitZ, new Vector4(0f, 0f, 1f, 20f), 0.5f);
        Assert.Equal(29.9f, land.Z, 4);
    }

    [Fact]
    public void ShortestArcMatchesUpstream()
    {
        var arc = SecondLifeStandMotion.ShortestArc(new Vector3(2f, 0f, 0f), new Vector3(0f, 3f, 0f));
        Assert.True(Vector3.Distance(Vector3.UnitY, Vector3.Transform(Vector3.UnitX, arc)) < 1e-5f);
        var flip = SecondLifeStandMotion.ShortestArc(Vector3.UnitX, -Vector3.UnitX);
        Assert.True(Vector3.Distance(-Vector3.UnitX, Vector3.Transform(Vector3.UnitX, flip)) < 1e-5f);
        Assert.Equal(Quaternion.Identity, SecondLifeStandMotion.ShortestArc(Vector3.UnitZ, Vector3.UnitZ * 2f));
        Assert.True(SecondLifeStandMotion.IsStandMotion(new Guid("2408fe9e-df1d-1d7d-f4ff-1384fa7b350f")));
        Assert.False(SecondLifeStandMotion.IsStandMotion(SecondLifeMotionRemap.Walk));
    }

    private static Vector3 Forward(Quaternion parent, Quaternion hip, Quaternion knee)
    {
        var hipWorld = SecondLifeConstraintSolverAccess.Row(hip, parent);
        var kneeWorld = SecondLifeConstraintSolverAccess.Row(knee, hipWorld);
        return Vector3.Transform(Thigh, hipWorld) + Vector3.Transform(Shin, kneeWorld);
    }

    private static class SecondLifeConstraintSolverAccess
    {
        public static Quaternion Row(Quaternion first, Quaternion second) => Quaternion.Normalize(Quaternion.Multiply(second, first));
    }
}
