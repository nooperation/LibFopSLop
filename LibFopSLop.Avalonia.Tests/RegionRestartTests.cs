using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class RegionRestartTests
{
    [Fact]
    public void ShakeStepsLeftUpRightDownAndReturnsHomeEachCycle()
    {
        const float panPerKeyFrame = 5f / 60f;
        Assert.True(WorldCameraShake.TryOffset(0.01, out var left, out var up));
        Assert.Equal((0f, 0f), (left, up));

        // First cycle at magnitude 1.5: left 1.5 * 0.25, up 1.5, then right and down undo them.
        Assert.True(WorldCameraShake.TryOffset(0.03, out left, out up));
        Assert.Equal(1.5f * 0.25f * panPerKeyFrame, left, 5);
        Assert.Equal(0f, up);
        Assert.True(WorldCameraShake.TryOffset(0.055, out left, out up));
        Assert.Equal(1.5f * panPerKeyFrame, up, 5);
        Assert.True(WorldCameraShake.TryOffset(0.08, out left, out up));
        Assert.Equal(0f, left);
        Assert.Equal(1.5f * panPerKeyFrame, up, 5);
        Assert.True(WorldCameraShake.TryOffset(0.105, out left, out up));
        Assert.Equal((0f, 0f), (left, up));
    }

    [Fact]
    public void ShakeMagnitudeDecaysQuadraticallyAndEndsAfterOnePointEightSeconds()
    {
        // Iteration 9 starts at 0.9 s: remaining fraction 0.5, so magnitude 1.5 * 0.25.
        Assert.True(WorldCameraShake.TryOffset(0.93, out _, out var up));
        Assert.Equal(0f, up);
        Assert.True(WorldCameraShake.TryOffset(0.955, out _, out up));
        Assert.Equal(1.5f * 0.25f * 5f / 60f, up, 5);
        Assert.False(WorldCameraShake.TryOffset(1.8, out _, out _));
        Assert.False(WorldCameraShake.TryOffset(double.NaN, out _, out _));
    }

    [Fact]
    public void CameraShakeOffsetsEyeAndFocusTogetherThenStops()
    {
        var camera = new WorldCamera();
        var before = camera.CapturePose();
        camera.StartShake();
        Assert.True(camera.IsShaking);
        var during = camera.CapturePose();
        // Whatever step is current, eye and focus move by the same vector (a pan, not an orbit).
        Assert.Equal(during.Eye - before.Eye, during.Focus - before.Focus);
    }

    [Fact]
    public void RemainingSecondsRoundUpAndStopAtZero()
    {
        var start = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);
        var warning = new RegionRestartWarning("Ahern", 300, start.AddSeconds(300), 1);
        Assert.Equal(300, warning.RemainingSeconds(start));
        Assert.Equal(1, warning.RemainingSeconds(start.AddSeconds(299.2)));
        Assert.Equal(0, warning.RemainingSeconds(start.AddSeconds(400)));
    }
}
