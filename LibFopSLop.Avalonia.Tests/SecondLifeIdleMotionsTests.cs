using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SecondLifeIdleMotionsTests
{
    [Fact]
    public void EulerMatchesTheHamiltonProductXYZ()
    {
        var (roll, pitch, yaw) = (0.3f, -0.2f, 0.1f);
        var qx = Quaternion.CreateFromAxisAngle(Vector3.UnitX, roll);
        var qy = Quaternion.CreateFromAxisAngle(Vector3.UnitY, pitch);
        var qz = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, yaw);
        // LLQuaternion::setQuat's closed form is the Hamilton product qx * qy * qz.
        var expected = Quaternion.Multiply(qx, Quaternion.Multiply(qy, qz));
        var actual = SecondLifeIdleMotions.FromEuler(roll, pitch, yaw);
        Assert.True(MathF.Abs(Quaternion.Dot(expected, actual)) > 0.99999f, $"{expected} vs {actual}");
    }

    [Fact]
    public void BodyNoiseIsASmallSmoothSway()
    {
        var maxAngle = 0f;
        var previous = SecondLifeIdleMotions.BodyNoise(0);
        var moved = false;
        for (var step = 1; step < 2000; step++)
        {
            var rotation = SecondLifeIdleMotions.BodyNoise(step * 0.25);
            var angle = 2f * MathF.Acos(Math.Clamp(MathF.Abs(rotation.W), 0f, 1f));
            maxAngle = MathF.Max(maxAngle, angle);
            var change = 2f * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(previous, rotation)), 0f, 1f));
            Assert.True(change < 0.01f, $"jump {change} at {step}");
            moved |= change > 1e-5f;
            previous = rotation;
            // setQuat(rx, ry, 0) keeps only the sin(rx/2)sin(ry/2) cross term in Z.
            Assert.True(MathF.Abs(rotation.Z) < 1e-3f);
        }

        Assert.True(moved);
        // 1 degree x noise2 / 0.42 on two axes: a few degrees at most.
        Assert.InRange(maxAngle, 0.2f * MathF.PI / 180f, 4f * MathF.PI / 180f);
    }

    [Fact]
    public void BreatheRotatesTheChestAboutY()
    {
        var rotation = SecondLifeIdleMotions.Breathe(MathF.PI / 2);
        Assert.Equal(Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.05f), rotation);
        Assert.Equal(Quaternion.Identity, SecondLifeIdleMotions.Breathe(0));
    }

    [Fact]
    public void AdditiveUsesTheRemainingWeightAndAppliesFirst()
    {
        var blended = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        var additive = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.02f);
        Assert.Equal(blended, SecondLifeIdleMotions.ApplyAdditive(blended, additive, 0f));
        var full = SecondLifeIdleMotions.ApplyAdditive(blended, additive, 1f);
        Assert.True(MathF.Abs(Quaternion.Dot(Quaternion.Multiply(blended, additive), full)) > 0.99999f);
        Assert.Equal(additive, SecondLifeIdleMotions.ApplyAdditive(null, additive, 1f));
        Assert.True(SecondLifeIdleMotions.IsGunAim(new Guid("ea633413-8006-180a-c3ba-96dd1d756720")));
        Assert.False(SecondLifeIdleMotions.IsGunAim(SecondLifeMotionRemap.Walk));
    }
}
