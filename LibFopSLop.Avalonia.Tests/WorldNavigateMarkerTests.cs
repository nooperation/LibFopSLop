using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldNavigateMarkerTests
{
    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(1.5f, 0.5f)]
    [InlineData(3f, 0f)]
    [InlineData(4f, 0f)]
    [InlineData(-1f, 1f)]
    public void AlphaFadesLinearlyOverThreeSeconds(float ageSeconds, float expected)
    {
        Assert.Equal(expected, WorldNavigateMarker.AlphaAt(ageSeconds), 3);
    }

    [Fact]
    public void AlphaIsZeroForNonFiniteAges()
    {
        Assert.Equal(0f, WorldNavigateMarker.AlphaAt(float.NaN));
        Assert.Equal(0f, WorldNavigateMarker.AlphaAt(float.PositiveInfinity));
        Assert.Equal(0f, WorldNavigateMarker.AlphaAt(0.5f, 0f));
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(1f, 0.5f)]
    [InlineData(2f, 0f)]
    public void SteeringBlobFadesOverItsOwnTwoSecondDuration(float ageSeconds, float expected)
    {
        // startCameraSteering reuses the blob with a 2 s duration (lltoolpie.cpp:2102).
        Assert.Equal(
            expected,
            WorldNavigateMarker.AlphaAt(ageSeconds, WorldNavigateMarker.SteeringDurationSeconds),
            3);
    }

    [Fact]
    public void HalfExtentFollowsTheCameraPixelVectors()
    {
        // 60-degree vertical FOV at 10 m on a 720 px view: metres per pixel is
        // 10 m * tan(30 deg) / 360 px = 0.01605, and the blob is 5 pixels in radius.
        var half = WorldNavigateMarker.HalfExtentMeters(10f, 720, MathF.PI / 3f);

        Assert.True(half > 0.078f && half < 0.082f, $"half extent was {half}");
    }

    [Fact]
    public void HalfExtentIsZeroForDegenerateInputs()
    {
        Assert.Equal(0f, WorldNavigateMarker.HalfExtentMeters(0f, 720, MathF.PI / 3f));
        Assert.Equal(0f, WorldNavigateMarker.HalfExtentMeters(-1f, 720, MathF.PI / 3f));
        Assert.Equal(0f, WorldNavigateMarker.HalfExtentMeters(10f, 0, MathF.PI / 3f));
        Assert.Equal(0f, WorldNavigateMarker.HalfExtentMeters(float.NaN, 720, MathF.PI / 3f));
    }
}
