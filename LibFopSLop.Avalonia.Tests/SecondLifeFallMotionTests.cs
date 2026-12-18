using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SecondLifeFallMotionTests
{
    [Fact]
    public void GroundRotationTakesTheNormalAsUpAndKeepsForwardOnTheSlope()
    {
        var normal = Vector3.Normalize(new Vector3(-0.3f, 0.1f, 1f));
        var rotation = SecondLifeFallMotion.GroundRotation(normal);
        Assert.True(Vector3.Dot(Vector3.Transform(Vector3.UnitZ, rotation), normal) > 0.9999f);
        var forward = Vector3.Transform(Vector3.UnitX, rotation);
        Assert.True(MathF.Abs(Vector3.Dot(forward, normal)) < 1e-5f);
        Assert.True(forward.X > 0.9f);
        Assert.Equal(Quaternion.Identity, SecondLifeFallMotion.GroundRotation(Vector3.UnitZ));
    }

    [Fact]
    public void TiltReturnsToUprightBetweenHalfAndThreeQuartersOfTheMotion()
    {
        Assert.Equal(0f, SecondLifeFallMotion.SlerpAmount(0.4f, 1f));
        Assert.Equal(0f, SecondLifeFallMotion.SlerpAmount(0.5f, 1f));
        Assert.Equal(0.5f, SecondLifeFallMotion.SlerpAmount(0.625f, 1f), 5);
        Assert.Equal(1f, SecondLifeFallMotion.SlerpAmount(0.75f, 1f));
        Assert.Equal(1f, SecondLifeFallMotion.SlerpAmount(2f, 1f));

        var tilt = SecondLifeFallMotion.GroundRotation(Vector3.Normalize(new Vector3(0.4f, 0f, 1f)));
        var pelvis = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f);
        var start = SecondLifeFallMotion.ApplyToPelvis(pelvis, tilt, 0f);
        Assert.True(MathF.Abs(Quaternion.Dot(start, Quaternion.Normalize(Quaternion.Multiply(tilt, pelvis)))) > 0.99999f);
        var end = SecondLifeFallMotion.ApplyToPelvis(pelvis, tilt, 1f);
        Assert.True(MathF.Abs(Quaternion.Dot(end, pelvis)) > 0.99999f);
    }

    [Fact]
    public void EaseInIsZeroWhileFallingAndPointFourOnceLanded()
    {
        Assert.Equal(0.4f, SecondLifeFallMotion.EaseIn(0f));
        Assert.Equal(0f, SecondLifeFallMotion.EaseIn(-3f));
        Assert.Equal(0f, SecondLifeFallMotion.EaseIn(1f));
    }
}
