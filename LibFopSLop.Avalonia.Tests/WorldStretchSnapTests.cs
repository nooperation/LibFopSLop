using System.Numerics;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldStretchSnapTests
    {
        [Fact]
        public void FaceGuidePicksTheBoxAxisFacingUpOnScreen()
        {
            // Stretching +X while looking along +Y: the off-axis direction is Z, turned to point up.
            var guide = WorldStretchSnap.FaceGuideDirection(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Quaternion.Identity);
            Assert.Equal(Vector3.UnitZ, guide);

            // Looking down -Z with screen up +Y: the guide is the box Y axis.
            guide = WorldStretchSnap.FaceGuideDirection(Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY, Quaternion.Identity);
            Assert.Equal(Vector3.UnitY, guide);
        }

        [Fact]
        public void FaceGuidesAreTenTimesTheScreenLength()
        {
            var length = WorldStretchSnap.GuideLength(2f, Vector3.UnitZ, -Vector3.UnitZ, Vector3.UnitY);
            Assert.Equal(20f, length, 4);
        }

        [Fact]
        public void CornerGuidesUseTheFaceMostTurnedTowardTheCamera()
        {
            // Corner NNN (index 0) seen from far along -Z of a cube: the Z face is scaled, guides run along X and Y.
            var (guide1, unit1, guide2, unit2) = WorldStretchSnap.CornerGuidesLocal(
                0,
                Vector3.Normalize(new Vector3(-0.1f, -0.1f, -1f)),
                Vector3.One,
                new Vector3(0.25f, 0.5f, 1f));
            Assert.Equal(Vector3.UnitX, guide1);
            Assert.Equal(0.5f, unit1);
            Assert.Equal(Vector3.UnitY, guide2);
            Assert.Equal(0.25f, unit2);

            // Corner PPP (index 7) flips every axis.
            (guide1, _, guide2, _) = WorldStretchSnap.CornerGuidesLocal(
                7,
                Vector3.Normalize(new Vector3(0.1f, 0.1f, 1f)),
                Vector3.One,
                Vector3.One);
            Assert.Equal(-Vector3.UnitX, guide1);
            Assert.Equal(-Vector3.UnitY, guide2);
        }

        [Fact]
        public void CornerGuidesPickTheOddAxisWhenSignsDisagree()
        {
            // X and Y agree, Z disagrees: the Z face is scaled.
            var (guide1, _, guide2, _) = WorldStretchSnap.CornerGuidesLocal(0, new Vector3(1f, 1f, -1f), Vector3.One, Vector3.One);
            Assert.Equal(Vector3.UnitX, guide1);
            Assert.Equal(Vector3.UnitY, guide2);

            // X disagrees with Y and Z: the X face is scaled, guides along Y and Z.
            (guide1, _, guide2, _) = WorldStretchSnap.CornerGuidesLocal(0, new Vector3(-1f, 1f, 1f), Vector3.One, Vector3.One);
            Assert.Equal(Vector3.UnitY, guide1);
            Assert.Equal(Vector3.UnitZ, guide2);
        }

        [Fact]
        public void PartLimitsFollowThePrimScaleLimits()
        {
            var face = WorldStretchSnap.PartLimits(Vector3.UnitX, new Vector3(0.5f, 1f, 2f));
            Assert.Equal(0.01f, face.Min, 5);
            Assert.Equal(64f, face.Max, 4);

            // A cube's corner: the diagonal reaches 64 m on every axis at sqrt(3) * 64.
            var corner = WorldStretchSnap.PartLimits(Vector3.One, new Vector3(0.5f));
            Assert.Equal(MathF.Sqrt(3f) * 64f, corner.Max, 3);
            Assert.Equal(MathF.Sqrt(3f) * 0.01f, corner.Min, 5);
        }

        [Theory]
        [InlineData(1.2f, 0.5f, 1f, 1.0f)]
        [InlineData(1.3f, 0.5f, 1f, 1.5f)]
        [InlineData(1.3f, 0.5f, 2f, 1.25f)]
        [InlineData(70f, 0.5f, 1f, 64f)]
        [InlineData(0.001f, 0.5f, 1f, 0.01f)]
        public void FaceDistanceSnapsToTheSubdividedUnit(float drag, float unit, float subdivisions, float expected)
        {
            Assert.Equal(expected, WorldStretchSnap.SnapFaceDistance(drag, unit, subdivisions, 0.01f, 64f), 4);
        }

        [Fact]
        public void FaceSnapStaysInsideTheLimits()
        {
            // 0.2 m would snap down to 0 but the minimum is 0.1: the result clamps at the minimum.
            Assert.Equal(0.1f, WorldStretchSnap.SnapFaceDistance(0.2f, 0.5f, 1f, 0.1f, 64f), 4);
        }

        [Fact]
        public void CornerDistanceSnapsAndClamps()
        {
            Assert.Equal(1.5f, WorldStretchSnap.SnapCornerDistance(1.4f, 0.5f, 1f, 0.01f, 64f), 4);
            Assert.Equal(0.01f, WorldStretchSnap.SnapCornerDistance(0.1f, 0.5f, 1f, 0.01f, 64f), 4);
        }

        [Fact]
        public void ProjectedDragPositionMatchesTheCursorAcrossTheGuide()
        {
            // Scale line along (1,1)/sqrt2, guide along Y: a cursor at (2, 5) has X 2, so the line point is (2, 2).
            var direction = Vector3.Normalize(new Vector3(1f, 1f, 0f));
            var point = WorldStretchSnap.ProjectedDragPosition(direction, new Vector3(2f, 5f, 0f), Vector3.UnitY);
            Assert.Equal(2f, point.X, 4);
            Assert.Equal(2f, point.Y, 4);
        }

        [Fact]
        public void CompleteDividesUnitsByTheSnapDirection()
        {
            var direction = Vector3.Normalize(new Vector3(1f, 1f, 0f));
            var guides = WorldStretchSnap.Complete(
                Vector3.Zero,
                direction,
                Vector3.UnitX,
                Vector3.UnitY,
                -Vector3.UnitY * -1f,
                Vector3.UnitX,
                0.5f,
                0.5f,
                (0.01f, 64f));
            Assert.Equal(0.5f / MathF.Sqrt(0.5f), guides.Unit1, 4);
            Assert.Equal(Vector3.UnitZ, guides.PlaneNormal1);
            Assert.Equal(4, guides.TickPixelSpacing1);
        }

        [Theory]
        [InlineData(64f, 1f, true, 0.5f, 32f)]
        [InlineData(64f, 32f, true, 0.5f, 1f)]
        [InlineData(64f, 1f, false, 0.5f, 32f)]
        public void TickValuesUseMetresInWorldModeAndMultiplesOtherwise(float multiple, float maxSubdivisions, bool world, float resolution, float expected)
        {
            Assert.Equal(expected, WorldStretchSnap.TickValue(multiple, maxSubdivisions, world, resolution), 4);
        }
    }
}
