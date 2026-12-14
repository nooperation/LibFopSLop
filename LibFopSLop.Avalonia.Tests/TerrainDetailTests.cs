using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class TerrainDetailTests
    {
        [Theory]
        [InlineData(0f, 1)]
        [InlineData(20f, 1)]
        [InlineData(26.6f, 1)]
        [InlineData(26.7f, 2)]
        [InlineData(50f, 2)]
        [InlineData(53.3f, 2)]
        [InlineData(53.4f, 4)]
        [InlineData(400f, 4)]
        public void RenderStrideFollowsThePatchDistance(float distance, int expected)
        {
            Assert.Equal(expected, WorldMeshBuilder.TerrainDetailStepForDistance(distance));
        }

        [Fact]
        public void NonFiniteDistanceFallsBackToFullDetail()
        {
            Assert.Equal(1, WorldMeshBuilder.TerrainDetailStepForDistance(float.NaN));
        }
    }
}
