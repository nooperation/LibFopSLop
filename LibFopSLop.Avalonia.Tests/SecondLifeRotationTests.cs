using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SecondLifeRotationTests
{
    [Fact]
    public void IdentityDisplaysZeroDegrees()
    {
        Assert.Equal(Vector3.Zero, SecondLifeRotation.ToEulerDegrees(Quaternion.Identity));
        Assert.True(MathF.Abs(Quaternion.Dot(Quaternion.Identity, SecondLifeRotation.FromEulerDegrees(Vector3.Zero))) > 0.99999f);
    }

    [Fact]
    public void AxisRotationsMapToRollPitchAndYaw()
    {
        AssertEuler(
            new Vector3(90, 0, 0),
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2));
        AssertEuler(
            new Vector3(0, 90, 0),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2));
        AssertEuler(
            new Vector3(0, 0, 90),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2));
        AssertEuler(
            new Vector3(-45, 0, 0),
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 4));
        AssertEuler(
            new Vector3(0, 0, -60),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 3));
    }

    [Theory]
    [InlineData(30f, 0f, 0f)]
    [InlineData(0f, 45f, 0f)]
    [InlineData(0f, 0f, -60f)]
    [InlineData(20f, 35f, 50f)]
    [InlineData(-70f, 10f, 120f)]
    public void EulerDegreesRoundTrip(float roll, float pitch, float yaw)
    {
        var expected = new Vector3(roll, pitch, yaw);
        var actual = SecondLifeRotation.ToEulerDegrees(SecondLifeRotation.FromEulerDegrees(expected));

        Assert.Equal(expected.X, actual.X, 2);
        Assert.Equal(expected.Y, actual.Y, 2);
        Assert.Equal(expected.Z, actual.Z, 2);
    }

    [Fact]
    public void QuaternionRoundTripsThroughTheEditorFields()
    {
        var rotation = Quaternion.Normalize(new Quaternion(0.2f, -0.4f, 0.6f, 0.5f));
        var rebuilt = SecondLifeRotation.FromEulerDegrees(SecondLifeRotation.ToEulerDegrees(rotation));
        Assert.True(MathF.Abs(Quaternion.Dot(rotation, rebuilt)) > 0.99999f);

        // Wi=0 quaternions (a 180-degree turn) are common on live prims and must round-trip too;
        // the Euler display is 180/0/180 rather than a single axis angle.
        var halfTurnY = new Quaternion(0, 1, 0, 0);
        var halfTurnRebuilt = SecondLifeRotation.FromEulerDegrees(
            SecondLifeRotation.ToEulerDegrees(halfTurnY));
        Assert.True(MathF.Abs(Quaternion.Dot(halfTurnY, halfTurnRebuilt)) > 0.99999f);
    }

    [Fact]
    public void FromEulerUsesTheViewerAxisDirections()
    {
        var roll = SecondLifeRotation.FromEulerDegrees(new Vector3(90, 0, 0));
        AssertVector(Vector3.UnitZ, Vector3.Transform(Vector3.UnitY, roll));

        var yaw = SecondLifeRotation.FromEulerDegrees(new Vector3(0, 0, 90));
        AssertVector(Vector3.UnitY, Vector3.Transform(Vector3.UnitX, yaw));
    }

    [Fact]
    public void GimbalLockStillProducesIdentityEquivalentAngles()
    {
        var atPitchLimit = SecondLifeRotation.ToEulerDegrees(
            SecondLifeRotation.FromEulerDegrees(new Vector3(0, 90, 0)));

        Assert.Equal(0f, atPitchLimit.X, 3);
        Assert.Equal(90f, atPitchLimit.Y, 3);
        Assert.Equal(0f, atPitchLimit.Z, 3);
    }

    [Fact]
    public void DisplayEulerWrapsIntoZeroToThreeSixtyAndRoundsToFiveHundredths()
    {
        var negativeYaw = SecondLifeRotation.ToDisplayEulerDegrees(
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2));
        Assert.Equal(270f, negativeYaw.Z, 2);

        var negativeThreeQuarter = SecondLifeRotation.ToDisplayEulerDegrees(
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI * 0.75f));
        Assert.Equal(225f, negativeThreeQuarter.Z, 2);

        // Positive zero, never the "-0" that a bare negative-rounded zero would format as.
        var identity = SecondLifeRotation.ToDisplayEulerDegrees(Quaternion.Identity);
        Assert.Equal(0, BitConverter.SingleToInt32Bits(identity.X));
        Assert.Equal(0, BitConverter.SingleToInt32Bits(identity.Y));
        Assert.Equal(0, BitConverter.SingleToInt32Bits(identity.Z));

        var rounded = SecondLifeRotation.ToDisplayEulerDegrees(
            SecondLifeRotation.FromEulerDegrees(new Vector3(10.03f, 20.04f, 30.06f)));
        Assert.Equal(10.05f, rounded.X, 2);
        Assert.Equal(20.05f, rounded.Y, 2);
        Assert.Equal(30.05f, rounded.Z, 2);

        // The displayed angles still rebuild the same orientation.
        var original = Quaternion.Normalize(new Quaternion(-0.2f, 0.3f, 0.5f, 0.7f));
        var rebuilt = SecondLifeRotation.FromEulerDegrees(
            SecondLifeRotation.ToDisplayEulerDegrees(original));
        Assert.True(MathF.Abs(Quaternion.Dot(original, rebuilt)) > 0.99999f);
    }

    [Fact]
    public void NonFiniteEulerInputIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SecondLifeRotation.FromEulerDegrees(new Vector3(float.NaN, 0, 0)));
        Assert.Equal(
            Vector3.Zero,
            SecondLifeRotation.ToEulerDegrees(new Quaternion(0, 0, 0, 0)));
    }

    private static void AssertEuler(Vector3 expected, Quaternion rotation)
    {
        var actual = SecondLifeRotation.ToEulerDegrees(rotation);
        Assert.Equal(expected.X, actual.X, 2);
        Assert.Equal(expected.Y, actual.Y, 2);
        Assert.Equal(expected.Z, actual.Z, 2);
    }

    private static void AssertVector(Vector3 expected, Vector3 actual)
    {
        Assert.True(
            Vector3.Distance(expected, actual) < 0.0001f,
            $"Expected {expected}, got {actual}.");
    }
}
