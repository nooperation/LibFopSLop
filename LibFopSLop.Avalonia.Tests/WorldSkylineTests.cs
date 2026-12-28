using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>The distance itself is shared by the whole process, so the tests pass theirs along.</summary>
    public sealed class WorldSkylineTests
    {
        [Theory]
        [InlineData(200f, 10f, 256f, true)]
        [InlineData(260f, 10f, 256f, true)]
        [InlineData(267f, 10f, 256f, false)]
        [InlineData(200f, 4.9f, 256f, false)]
        [InlineData(60f, 10f, 0f, false)]
        [InlineData(float.NaN, 10f, 256f, false)]
        [InlineData(100f, float.NaN, 256f, false)]
        public void OnlyLargeObjectsInsideTheLongerDistanceAreIncluded(float distance, float radius, float skyline, bool expected)
        {
            Assert.Equal(expected, WorldSkyline.Includes(distance, radius, skyline));
        }

        [Fact]
        public void WithoutASkylineEverythingEndsAtTheDrawDistance()
        {
            Assert.Equal(80f, WorldSkyline.Reach(20f, 80f, 0f));
            Assert.Equal(112f, WorldSkyline.FarPlane(48f, 0f));
        }

        [Fact]
        public void TheSkylineGoesWithTheThirdStepDownAndComesBackAtFullDetail()
        {
            Assert.True(WorldViewport.SelectSkylineShown(true, 0.75f));
            Assert.False(WorldViewport.SelectSkylineShown(true, 0.625f));
            Assert.False(WorldViewport.SelectSkylineShown(false, 0.875f));
            Assert.True(WorldViewport.SelectSkylineShown(false, 1f));
        }

        [Fact]
        public void ASingleSlowFrameOfAStandingCameraIsNotJudged()
        {
            var count = 0;
            for (var hitch = 0; hitch < 50; hitch++)
            {
                count = WorldViewport.CountSlowRestingFrames(count, 0.2, 30);
                Assert.True(count < WorldViewport.SlowRestingFramesJudged);
                count = WorldViewport.CountSlowRestingFrames(count, 0.034, 30);
            }

            for (var frame = 0; frame < WorldViewport.SlowRestingFramesJudged; frame++)
            {
                count = WorldViewport.CountSlowRestingFrames(count, 0.08, 30);
            }

            Assert.Equal(WorldViewport.SlowRestingFramesJudged, count);
        }

        [Fact]
        public void LargeObjectsReachFurtherAndTheFarPlaneFollows()
        {
            Assert.Equal(256f, WorldSkyline.Reach(20f, 80f, 256f));
            Assert.Equal(80f, WorldSkyline.Reach(1f, 80f, 256f));
            Assert.Equal(512f, WorldSkyline.Reach(20f, 512f, 256f));
            Assert.Equal(320f, WorldSkyline.FarPlane(48f, 256f));
        }
    }
}
