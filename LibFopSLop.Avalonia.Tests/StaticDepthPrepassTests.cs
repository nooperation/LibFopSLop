using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class StaticDepthPrepassTests
{
    [Fact]
    public void CoalescingSortsAndMergesTouchingAndOverlappingRangesOnly()
    {
        // Unsorted input: [30,36) touches [36,42); [0,6) touches [6,12); [12,15) touches [6,12) too;
        // [50,53) has a gap before it; [40,44) overlaps [36,42).
        int[] starts = [36, 0, 50, 6, 30, 40, 12];
        int[] counts = [6, 6, 3, 6, 6, 4, 3];

        var ranges = WorldViewport.CoalesceIndexRanges(starts, counts, starts.Length);

        Assert.Equal(3, ranges);
        Assert.Equal([0, 30, 50], starts[..ranges]);
        Assert.Equal([15, 14, 3], counts[..ranges]);
    }

    [Fact]
    public void CoalescingHandlesEmptyAndSingleRanges()
    {
        Assert.Equal(0, WorldViewport.CoalesceIndexRanges([], [], 0));
        int[] starts = [9];
        int[] counts = [3];
        Assert.Equal(1, WorldViewport.CoalesceIndexRanges(starts, counts, 1));
        Assert.Equal(9, starts[0]);
        Assert.Equal(3, counts[0]);
    }

    [Theory]
    [InlineData(GlProfileType.OpenGLES)]
    [InlineData(GlProfileType.OpenGL)]
    public void PrepassAndWorldShadersShareTheInvariantPositionChain(GlProfileType profile)
    {
        // The colour pass relies on LEQUAL against the pre-pass depth: both programs must declare gl_Position
        // invariant and compute it as uViewProjection * (uModel * position).
        foreach (var (_, vertex, _) in WorldViewport.GetDepthPrepassShaderSources(profile))
        {
            Assert.Contains("invariant gl_Position;", vertex, StringComparison.Ordinal);
            Assert.Contains("vec4 worldPosition = uModel * vec4(aPosition, 1.0);", vertex, StringComparison.Ordinal);
            Assert.Contains("gl_Position = uViewProjection * worldPosition;", vertex, StringComparison.Ordinal);
        }

        foreach (var (_, vertex, _) in WorldViewport.GetShaderSources(profile))
        {
            Assert.Contains("invariant gl_Position;", vertex, StringComparison.Ordinal);
            Assert.Contains("vec4 worldPosition = uModel * skinnedPosition;", vertex, StringComparison.Ordinal);
            Assert.Contains("gl_Position = uViewProjection * worldPosition;", vertex, StringComparison.Ordinal);
        }
    }
}
