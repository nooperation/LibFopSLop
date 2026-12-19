using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldBuildGridTests
    {
        [Theory]
        [InlineData(1.2f, 0.5f, 1f, 1.0f)]
        [InlineData(1.3f, 0.5f, 1f, 1.5f)]
        [InlineData(-1.3f, 0.5f, 1f, -1.5f)]
        [InlineData(0.26f, 0.5f, 2f, 0.25f)]
        [InlineData(3.01f, 1f, 4f, 3.0f)]
        public void AxisSnapLandsOnTheNearestSubdividedLine(float cursor, float scale, float subdivisions, float expected)
        {
            Assert.Equal(expected, WorldBuildGrid.SnapAxisDistance(cursor, scale, subdivisions), 4);
        }

        [Theory]
        [InlineData(1.2f, 0.5f, 1.0f)]
        [InlineData(1.26f, 0.5f, 1.5f)]
        [InlineData(-0.2f, 0.5f, 0f)]
        // C fmod keeps the dividend's sign, so the official formula pulls -0.3 up to 0 rather than down to -0.5;
        // region coordinates are positive, so the quirk is kept.
        [InlineData(-0.3f, 0.5f, 0f)]
        public void PlaneSnapRoundsEachGridCoordinate(float value, float step, float expected)
        {
            Assert.Equal(expected, WorldBuildGrid.SnapPlaneCoordinate(value, step), 4);
        }

        [Fact]
        public void SubdivisionsArePowersOfTwoClampedToTheSubUnitSetting()
        {
            var ratio = WorldBuildGrid.PixelMeterRatio(1000f, MathF.PI / 3f);
            // 0.5 m unit seen side-on from 2 m spans ~216 px: 64 three-pixel divisions, clamped to 32 with sub-units.
            var near = WorldBuildGrid.SubdivisionLevel(new Vector3(0, 2, 0), Vector3.Zero, Vector3.UnitX, 0.5f, ratio, 32f);
            Assert.Equal(32f, near);
            Assert.Equal(1f, WorldBuildGrid.SubdivisionLevel(new Vector3(0, 2, 0), Vector3.Zero, Vector3.UnitX, 0.5f, ratio, WorldBuildGrid.MaxSubdivisionLevel(false, 32)));
            // Far away the unit shrinks below three pixels and the grid coarsens past one unit.
            var far = WorldBuildGrid.SubdivisionLevel(new Vector3(0, 400, 0), Vector3.Zero, Vector3.UnitX, 0.5f, ratio, 32f);
            Assert.Equal(0.25f, far);
            // Looking straight down the axis there is nothing to resolve.
            Assert.Equal(WorldBuildGrid.MinSubdivisionLevel, WorldBuildGrid.SubdivisionLevel(new Vector3(5, 0, 0), Vector3.Zero, Vector3.UnitX, 0.5f, ratio, 32f));
        }

        [Theory]
        [InlineData(0, 0f, 0f, 1f, 1)]
        [InlineData(0, 0f, 1f, 0.2f, 2)]
        [InlineData(1, 1f, 0f, 0.2f, 2)]
        [InlineData(1, 0f, 1f, 0.2f, 0)]
        [InlineData(2, 1f, 0.2f, 0f, 1)]
        [InlineData(2, 0.2f, 1f, 0f, 0)]
        public void RulerOffsetAxisAvoidsTheDragAndViewAxes(int drag, float x, float y, float z, int expected)
        {
            Assert.Equal(expected, WorldBuildGrid.SnapOffsetAxisIndex(drag, new Vector3(x, y, z)));
        }

        [Fact]
        public void TickScalesShrinkPerHalvingAndLabelsFormatLikeTheViewer()
        {
            Assert.Equal(1f, WorldBuildGrid.TickScale(0, 0, 32f));
            Assert.Equal(0.7f, WorldBuildGrid.TickScale(16, 0, 32f), 4);
            Assert.Equal(0.7f * 0.7f * 0.7f * 0.7f * 0.7f, WorldBuildGrid.TickScale(1, 0, 32f), 4);
            Assert.Equal(1f, WorldBuildGrid.TickScale(3, 0, 1f));

            Assert.Equal("12m", WorldBuildGrid.FormatTickValue(12f, "m"));
            Assert.Equal("12.25m", WorldBuildGrid.FormatTickValue(12.25f, "m"));
            Assert.Equal("-0.50x", WorldBuildGrid.FormatTickValue(-0.5f, "x"));
            Assert.Equal("3m", WorldBuildGrid.FormatTickValue(2.999f, "m"));
        }

        [Fact]
        public void RulerLayoutAlignsTicksToTheGridOrigin()
        {
            WorldBuildGrid.RulerLayout(
                new Vector3(10.3f, 0, 0),
                Vector3.Zero,
                Vector3.UnitX,
                0.5f,
                1f,
                8f,
                out var smallest,
                out var offsetNearest,
                out var subdivisionOffset,
                out var ticks);
            Assert.Equal(0.5f, smallest);
            Assert.Equal(0.3f, offsetNearest, 4);
            Assert.Equal(20, subdivisionOffset);
            Assert.Equal(8, ticks);

            WorldBuildGrid.RulerLayout(Vector3.Zero, Vector3.Zero, Vector3.UnitX, 0.01f, 32f, 500f, out _, out _, out _, out var capped);
            Assert.Equal(WorldBuildGrid.MaximumTicksPerSide, capped);
        }

        [Fact]
        public void FramesConvertBetweenRegionAndGridSpace()
        {
            var world = WorldGridFrame.World(0.25f);
            Assert.Equal(new Vector3(0.25f), world.Scale);
            Assert.Equal(new Vector3(0.01f), WorldGridFrame.World(0f).Scale);

            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);
            var local = new WorldGridFrame(new Vector3(10, 20, 30), rotation, new Vector3(1, 2, 3));
            var grid = local.ToGrid(new Vector3(10, 21, 30));
            Assert.Equal(1f, grid.X, 4);
            Assert.Equal(0f, grid.Y, 4);
            Assert.Equal(new Vector3(10, 21, 30), local.FromGrid(grid));
            Assert.Equal(1f, local.Axis(0).Y, 4);
            Assert.Equal(1f, WorldBuildGrid.MinGridScale(local, -1, 2));
            Assert.Equal(2f, WorldBuildGrid.MinGridScale(local, -1, 0));
            Assert.Equal(3f, WorldBuildGrid.MinGridScale(local, 2, -1));
        }

        [Fact]
        public void PlanarGridSpacingBalancesAxesAndCapsTheLineCount()
        {
            Assert.Equal((0.5f, 0.5f), WorldBuildGrid.PlanarGridSpacing(0.5f, 0.5f, 12f));
            var (u, v) = WorldBuildGrid.PlanarGridSpacing(0.1f, 2f, 12f);
            Assert.True(v <= u * 4f);
            var (cu, cv) = WorldBuildGrid.PlanarGridSpacing(0.01f, 0.01f, 50f);
            Assert.True(50f / MathF.Min(cu, cv) <= 64f);
            Assert.Equal(1f, WorldBuildGrid.PlanarGridFade(0, 0, 12f));
            Assert.Equal(0f, WorldBuildGrid.PlanarGridFade(12f, 0, 12f));
        }
    }
}
