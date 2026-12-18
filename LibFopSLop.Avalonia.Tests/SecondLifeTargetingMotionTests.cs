using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SecondLifeTargetingMotionTests
{
    [Fact]
    public void AimRotationTakesXToTheDirectionWithSkyUp()
    {
        Assert.True(MathF.Abs(Quaternion.Dot(Quaternion.Identity, SecondLifeTargetingMotion.AimRotation(Vector3.UnitX))) > 0.99999f);
        var aim = SecondLifeTargetingMotion.AimRotation(Vector3.UnitY);
        AssertClose(Vector3.UnitY, Vector3.Transform(Vector3.UnitX, aim));
        AssertClose(Vector3.UnitZ, Vector3.Transform(Vector3.UnitZ, aim));
    }

    [Fact]
    public void ServoSettlesAtHalfTheAimAngleLikeUpstream()
    {
        // The torso world rotation already contains the previous additive, so each update moves toward
        // aim - current: theta += k (aim - 2 theta), which settles at half the aim angle.
        var yaw = Settle(40f);
        Assert.Equal(20f, yaw, 0.5f);
    }

    [Fact]
    public void LargeTargetsStayInsideTheTorsoCone()
    {
        var yaw = Settle(150f);
        Assert.InRange(MathF.Abs(yaw), 1f, SecondLifeTargetingMotion.MaximumTorsoAngle * 180f / MathF.PI + 0.5f);
    }

    [Fact]
    public void NoLookAtKeepsThePreviousRotation()
    {
        var previous = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f);
        Assert.Equal(previous, SecondLifeTargetingMotion.Update(previous, Vector3.Zero, Quaternion.Identity, Quaternion.Identity, Quaternion.Identity, 0.1f));
    }

    private static float Settle(float targetDegrees)
    {
        // The right wrist aims along +X (its -Y axis) when the torso is unrotated.
        var hand = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);
        var target = Vector3.Transform(Vector3.UnitX, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, targetDegrees * MathF.PI / 180f));
        var state = Quaternion.Identity;
        for (var step = 0; step < 600; step++)
        {
            var torso = state; // animation torso is identity: torso local = world = additive
            var wrist = Quaternion.Multiply(torso, hand); // row order: hand, then torso
            state = SecondLifeTargetingMotion.Update(state, target, torso, wrist, torso, 1f / 30f);
        }

        var angle = 2f * MathF.Acos(Math.Clamp(MathF.Abs(state.W), 0f, 1f)) * 180f / MathF.PI;
        return state.Z * state.W >= 0 ? angle : -angle;
    }

    private static void AssertClose(Vector3 expected, Vector3 actual)
        => Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"{expected} vs {actual}");
}
