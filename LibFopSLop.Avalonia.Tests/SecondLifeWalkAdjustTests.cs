using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SecondLifeWalkAdjustTests
{
    private const float Step = 1f / 30f;

    [Fact]
    public void InterpolantIsTheCriticalDampFormula()
    {
        Assert.Equal(1f - MathF.Pow(2f, -Step / 0.1f), SecondLifeWalkAdjust.Interpolant(0.1f, Step), 5);
        Assert.Equal(1f, SecondLifeWalkAdjust.Interpolant(0f, Step));
    }

    [Fact]
    public void ActivationRampsFromZeroAtTheRateLimit()
    {
        var state = new SecondLifeWalkAdjustState();
        SecondLifeWalkAdjust.Activate(state, Vector2.Zero, Vector2.Zero);
        Assert.Equal(0f, state.WalkSpeed);

        // A planted foot that keeps exact pace wants 1; the first step may only move 2/s.
        SecondLifeWalkAdjust.Update(state, new Vector3(2f, 0, 0), Quaternion.Identity, new Vector2(-2f * Step, 0), Vector2.Zero, Step);
        Assert.InRange(state.AdjustedSpeed, 0f, SecondLifeWalkAdjust.SpeedAdjustMaxPerSecond * Step + 1e-5f);
    }

    [Theory]
    [InlineData(1f, 1f)]      // feet keep pace: 1
    [InlineData(0.5f, 1.5f)]  // feet too slow: speeds up to the 1.5 cap
    [InlineData(1.25f, 0.8f)] // feet too fast: slows down
    public void ConvergesToSpeedOverFootSpeed(float footPace, float expected)
    {
        var state = new SecondLifeWalkAdjustState();
        SecondLifeWalkAdjust.Activate(state, Vector2.Zero, Vector2.Zero);
        var velocity = new Vector3(2f, 0, 0);
        var planted = Vector2.Zero;
        for (var step = 0; step < 300; step++)
        {
            // The planted (left) foot slides back at footPace x the avatar speed; the other swings forward.
            planted -= new Vector2(2f * footPace * Step, 0);
            SecondLifeWalkAdjust.Update(state, velocity, Quaternion.Identity, planted, new Vector2(step * 0.01f, 0), Step);
        }

        Assert.Equal(expected, state.WalkSpeed, 2);
    }

    [Fact]
    public void BackwardsReversesAndSidewaysStalls()
    {
        var facingX = Quaternion.Identity;
        var backwards = Converge(new Vector3(-2f, 0, 0), facingX);
        Assert.True(backwards.WalkSpeed < -0.9f, $"backwards {backwards.WalkSpeed}");
        var sideways = Converge(new Vector3(0, 2f, 0), facingX);
        Assert.Equal(0f, sideways.WalkSpeed, 3);
        var turned = Converge(new Vector3(0, 2f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f));
        Assert.True(turned.WalkSpeed > 0.9f, $"facing the motion {turned.WalkSpeed}");
    }

    [Fact]
    public void StandingDampsBackToOneAndInactiveIsOne()
    {
        var state = new SecondLifeWalkAdjustState();
        SecondLifeWalkAdjust.Activate(state, Vector2.Zero, Vector2.Zero);
        for (var step = 0; step < 90; step++)
        {
            SecondLifeWalkAdjust.Update(state, new Vector3(0.05f, 0, 0), Quaternion.Identity, Vector2.Zero, Vector2.Zero, Step);
        }

        Assert.Equal(1f, state.WalkSpeed, 2);
        state.AnimSpeed = 0.3f;
        SecondLifeWalkAdjust.Deactivate(state);
        Assert.Equal(1f, state.WalkSpeed);
    }

    [Fact]
    public void WalkClockScalesAndWrapsBackwards()
    {
        var clock = new SecondLifeWalkMotionClock();
        Assert.Equal(0.5f, clock.Advance(1f, 0.5f, 2f), 5);
        Assert.Equal(1.5f, clock.Advance(2f, 1f, 2f), 5);
        // Running backwards past zero wraps into the cycle (duration + fmod).
        Assert.Equal(1.5f, clock.Advance(4f, -1f, 2f), 5);
    }

    [Fact]
    public void MotionIdsAndCrowdGate()
    {
        Assert.True(SecondLifeWalkAdjust.StartsWalkAdjust(SecondLifeMotionRemap.Walk));
        Assert.False(SecondLifeWalkAdjust.StartsWalkAdjust(SecondLifeMotionRemap.FemaleWalkNew));
        Assert.True(SecondLifeWalkAdjust.IsKeyframeWalkMotion(SecondLifeMotionRemap.FemaleWalkNew));
        Assert.True(SecondLifeWalkAdjust.IsKeyframeWalkMotion(SecondLifeMotionRemap.RunNew));
        Assert.False(SecondLifeWalkAdjust.IsKeyframeWalkMotion(SecondLifeMotionRemap.Sit));
        Assert.True(SecondLifeWalkAdjust.AllowedFor(isSelf: true, 50, 10f));
        Assert.True(SecondLifeWalkAdjust.AllowedFor(isSelf: false, 10, 10f));
        Assert.True(SecondLifeWalkAdjust.AllowedFor(isSelf: false, 50, 6000f));
        Assert.False(SecondLifeWalkAdjust.AllowedFor(isSelf: false, 11, 4999f));
    }

    [Fact]
    public void FlyBankingStartsAboveSevenMetresPerSecond()
    {
        Assert.Equal(0f, SecondLifeWalkAdjust.FlyTargetRoll(6.9f, 2f));
        Assert.Equal(-0.6f, SecondLifeWalkAdjust.FlyTargetRoll(15f, 1f), 5);
        // Yaw rate clamps to +-4 rad/s; half way through the speed ramp gives -0.3 per rad/s.
        Assert.Equal(-1.2f, SecondLifeWalkAdjust.FlyTargetRoll(11f, 10f), 5);
        Assert.Equal(0.6f, SecondLifeWalkAdjust.FlyTargetRoll(20f, -1f), 5);

        var roll = 0f;
        roll = SecondLifeWalkAdjust.NextFlyRoll(roll, -0.6f, 0.1f);
        Assert.Equal(-0.3f, roll, 4); // one time constant halves the gap (2^-1)
        for (var step = 0; step < 60; step++)
        {
            roll = SecondLifeWalkAdjust.NextFlyRoll(roll, -0.6f, 1f / 30f);
        }

        Assert.Equal(-0.6f, roll, 3);
    }

    private static SecondLifeWalkAdjustState Converge(Vector3 velocity, Quaternion rotation)
    {
        var state = new SecondLifeWalkAdjustState();
        SecondLifeWalkAdjust.Activate(state, Vector2.Zero, Vector2.Zero);
        var planted = Vector2.Zero;
        var direction = Vector2.Normalize(new Vector2(velocity.X, velocity.Y));
        for (var step = 0; step < 300; step++)
        {
            planted -= direction * velocity.Length() * Step;
            SecondLifeWalkAdjust.Update(state, velocity, rotation, planted, -planted, Step);
        }

        return state;
    }
}
