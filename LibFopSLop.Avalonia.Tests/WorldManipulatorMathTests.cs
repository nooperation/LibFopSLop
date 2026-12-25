using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>
    /// Pins the move-gizmo math: screen-constant sizing, projection, pixel hotspot distance, the
    /// camera-facing axis drag plane and the shared drag translation.
    /// </summary>
    public sealed class WorldManipulatorMathTests
    {
        [Fact]
        public void ScreenConstantSizeMatchesTheOfficialFiftyPixelArrow()
        {
            var expected = 10f * MathF.Tan(50f / 1080f * (MathF.PI / 3f));
            var actual = WorldManipulatorMath.ScreenConstantMeters(10, 1080, 50);
            Assert.Equal(expected, actual, 5);
        }

        [Fact]
        public void ProjectionMapsTheViewCentreAndAxesToScreen()
        {
            var view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 10), Vector3.Zero, Vector3.UnitY);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(
                MathF.PI / 3f,
                16f / 9f,
                0.1f,
                100f);
            var viewProjection = view * projection;

            Assert.True(WorldManipulatorMath.TryProjectToScreen(
                Vector3.Zero, viewProjection, 1600, 900, out var centre, out var depth));
            Assert.Equal(800f, centre.X, 2);
            Assert.Equal(450f, centre.Y, 2);
            Assert.True(depth >= 0 && depth <= 1);

            Assert.True(WorldManipulatorMath.TryProjectToScreen(
                Vector3.UnitX, viewProjection, 1600, 900, out var right, out _));
            Assert.True(right.X > centre.X);
            Assert.Equal(centre.Y, right.Y, 2);

            Assert.True(WorldManipulatorMath.TryProjectToScreen(
                Vector3.UnitY, viewProjection, 1600, 900, out var up, out _));
            Assert.True(up.Y < centre.Y);

            // A point behind the eye cannot be projected.
            Assert.False(WorldManipulatorMath.TryProjectToScreen(
                new Vector3(0, 0, 20), viewProjection, 1600, 900, out _, out _));
        }

        [Fact]
        public void HotspotDistanceClampsToTheSegmentEnds()
        {
            var distance = WorldManipulatorMath.DistanceToSegment(
                new Vector2(5, 5),
                new Vector2(0, 0),
                new Vector2(10, 0),
                out var parameter);
            Assert.Equal(5f, distance, 4);
            Assert.Equal(0.5f, parameter, 4);

            var beyondEnd = WorldManipulatorMath.DistanceToSegment(
                new Vector2(15, 0),
                new Vector2(0, 0),
                new Vector2(10, 0),
                out var endParameter);
            Assert.Equal(5f, beyondEnd, 4);
            Assert.Equal(1f, endParameter, 4);

            // Stretch needs the unclamped parameter so dragging past a corner scales above 1.
            Assert.Equal(1.5f, WorldManipulatorMath.SegmentParameter(
                new Vector2(15, 0),
                new Vector2(0, 0),
                new Vector2(10, 0)), 4);
            Assert.Equal(0.75f, WorldManipulatorMath.SegmentParameter(
                new Vector2(32.5f, -2.5f),
                new Vector2(25, 5),
                new Vector2(35, -5)), 4);
        }

        [Fact]
        public void AxisDragPlaneNormalIsPerpendicularAndFacesTheCamera()
        {
            var axis = Vector3.UnitX;
            var cameraDirection = Vector3.Normalize(new Vector3(0.4f, 1f, 0.2f));
            var normal = WorldManipulatorMath.AxisDragPlaneNormal(axis, cameraDirection);
            Assert.Equal(0f, Vector3.Dot(normal, axis), 4);
            Assert.True(Vector3.Dot(normal, cameraDirection) > 0.5f);
            Assert.Equal(1f, normal.Length(), 4);
        }

        [Fact]
        public void AxisDragPlaneNormalHandlesACameraOnTheAxis()
        {
            var normal = WorldManipulatorMath.AxisDragPlaneNormal(Vector3.UnitX, Vector3.UnitX);
            Assert.True(float.IsFinite(normal.X));
            Assert.Equal(1f, normal.Length(), 4);
        }

        [Fact]
        public void RayPlaneIntersectionRejectsParallelAndBackwardRays()
        {
            Assert.True(WorldManipulatorMath.TryIntersectPlane(
                new Vector3(0, 0, 10),
                -Vector3.UnitZ,
                Vector3.Zero,
                Vector3.UnitZ,
                out var hit));
            Assert.Equal(Vector3.Zero, hit);

            Assert.False(WorldManipulatorMath.TryIntersectPlane(
                new Vector3(1, 0, 0),
                -Vector3.UnitY,
                Vector3.Zero,
                Vector3.UnitZ,
                out _));
            Assert.False(WorldManipulatorMath.TryIntersectPlane(
                new Vector3(0, 0, 10),
                Vector3.UnitZ,
                Vector3.Zero,
                Vector3.UnitZ,
                out _));
        }

        [Fact]
        public void PivotUsesTheSingleRootOrTheCombinedBoundsCentre()
        {
            Assert.Equal(
                new Vector3(3, 4, 5),
                WorldManipulatorMath.SelectionPivot([(new Vector3(3, 4, 5), Vector3.One)]));

            var pivot = WorldManipulatorMath.SelectionPivot(
            [
                (new Vector3(-1, 0, 0), Vector3.One),
                (new Vector3(3, 2, 0), new Vector3(2)),
            ]);
            Assert.Equal(new Vector3(1.25f, 1.25f, 0), pivot);
        }

        [Fact]
        public void ProjectedAxisIsFiftyPixelsAndItsHotspotFindsTheAxis()
        {
            // X is perpendicular to this view direction, so its projected length matches the
            // screen-constant formula; axes with a depth component are foreshortened by perspective.
            var eye = new Vector3(0, 5, 9);
            var view = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(
                MathF.PI / 3f,
                16f / 9f,
                0.1f,
                100f);
            var viewProjection = view * projection;
            var length = WorldManipulatorMath.ScreenConstantMeters(eye.Length(), 900, 50);

            var axis = WorldManipulatorMath.AxisX;
            Assert.True(WorldManipulatorMath.TryProjectToScreen(
                axis * (length * WorldManipulatorMath.HotspotStart),
                viewProjection,
                1600,
                900,
                out var start,
                out _));
            Assert.True(WorldManipulatorMath.TryProjectToScreen(
                axis * (length * WorldManipulatorMath.HotspotEnd),
                viewProjection,
                1600,
                900,
                out var end,
                out _));
            Assert.InRange(Vector2.Distance(start, end), 45f, 55f);

            var midpoint = (start + end) * 0.5f;
            Assert.True(WorldManipulatorMath.TryHitAxis(
                viewProjection,
                midpoint,
                1600,
                900,
                Vector3.Zero,
                length,
                out var hit));
            Assert.Equal(0, hit.Index);

            Assert.False(WorldManipulatorMath.TryHitAxis(
                viewProjection,
                midpoint + new Vector2(0, 25),
                1600,
                900,
                Vector3.Zero,
                length,
                out _));
        }

        [Fact]
        public void AxisHotspotsFollowTheGridAxesTheArrowsAreDrawnOn()
        {
            // A rotated grid (local, attachment or HUD) draws its arrows off the world axes; the hit test must use the
            // same axes or presses on a drawn arrow miss it.
            var viewProjection = Matrix4x4.CreateOrthographic(16f / 9f, 1f, -10f, 10f);
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);
            var axisX = Vector3.Transform(Vector3.UnitX, rotation);
            var axisY = Vector3.Transform(Vector3.UnitY, rotation);
            var axisZ = Vector3.Transform(Vector3.UnitZ, rotation);
            const float length = 0.1f;
            Assert.True(WorldManipulatorMath.TryProjectToScreen(axisX * (length * 0.7f), viewProjection, 1600, 900, out var onRotatedX, out _));

            Assert.True(WorldManipulatorMath.TryHitAxis(viewProjection, onRotatedX, 1600, 900, Vector3.Zero, length, axisX, axisY, axisZ, out var hit));
            Assert.Equal(0, hit.Index);
            // The world-axis overload sees world Y there instead.
            Assert.True(WorldManipulatorMath.TryHitAxis(viewProjection, onRotatedX, 1600, 900, Vector3.Zero, length, out var worldHit));
            Assert.NotEqual(0, worldHit.Index);
        }

        [Fact]
        public void RotationRingHotspotFindsTheRingAndMissesTheCentre()
        {
            var view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 10), Vector3.Zero, Vector3.UnitY);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(
                MathF.PI / 3f,
                16f / 9f,
                0.1f,
                100f);
            var viewProjection = view * projection;
            const float radius = 1f;
            Assert.True(WorldManipulatorMath.TryProjectToScreen(
                new Vector3(radius, 0, 0),
                viewProjection,
                1600,
                900,
                out var circumference,
                out _));

            // Axis 1 (render -Z) has a face-on X/Y ring from this camera; axis 2's ring is edge-on
            // and would legitimately report a hit along its projected line through the centre.
            Assert.True(WorldManipulatorMath.TryHitRing(
                viewProjection,
                circumference,
                1600,
                900,
                Vector3.Zero,
                radius,
                1,
                8f,
                out var hit));
            Assert.Equal(1, hit.AxisIndex);

            Assert.False(WorldManipulatorMath.TryHitRing(
                viewProjection,
                new Vector2(800, 450),
                1600,
                900,
                Vector3.Zero,
                radius,
                1,
                8f,
                out _));
        }

        [Fact]
        public void RingAnglesWrapAndQuantizeToOneDegree()
        {
            var (u, v) = WorldManipulatorMath.AxisRingBasis(2);
            var angle = WorldManipulatorMath.AngleOnPlane(v, Vector3.Zero, u, v);
            Assert.Equal(MathF.PI / 2f, angle, 4);
            Assert.Equal(-MathF.PI / 2f, WorldManipulatorMath.WrapAngle(MathF.PI * 1.5f), 4);

            var step = MathF.PI / 180f;
            Assert.Equal(45f * step, WorldManipulatorMath.QuantizeAngle(44.6f * step, step), 4);
            Assert.Equal(-45f * step, WorldManipulatorMath.QuantizeAngle(-44.6f * step, step), 4);
        }

        [Fact]
        public void RotateAboutPivotOrbitsThePositionAndComposesTheWorldDelta()
        {
            var delta = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
            WorldManipulatorMath.RotateAboutPivot(
                new Vector3(2, 0, 0),
                Quaternion.Identity,
                new Vector3(1, 0, 0),
                delta,
                out var position,
                out var rotation);

            Assert.Equal(1f, position.X, 4);
            Assert.Equal(1f, position.Y, 4);
            Assert.Equal(0f, position.Z, 4);
            Assert.True(MathF.Abs(Quaternion.Dot(delta, rotation)) > 0.9999f);

            var baseline = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
            WorldManipulatorMath.RotateAboutPivot(
                Vector3.Zero,
                baseline,
                Vector3.Zero,
                delta,
                out _,
                out var composed);
            var sample = Vector3.Normalize(new Vector3(0.3f, 0.5f, 0.2f));
            var expected = Vector3.Transform(Vector3.Transform(sample, baseline), delta);
            Assert.True(Vector3.Distance(expected, Vector3.Transform(sample, composed)) < 0.0001f);
        }

        [Fact]
        public void PlaneHandleQuadDistanceAndSnapWork()
        {
            var a = new Vector2(0, 0);
            var b = new Vector2(10, 0);
            var c = new Vector2(10, 10);
            var d = new Vector2(0, 10);

            var insideDistance = WorldManipulatorMath.DistanceToQuad(new Vector2(5, 5), a, b, c, d, out var inside);
            Assert.True(inside);
            Assert.Equal(0f, insideDistance);

            var outsideDistance = WorldManipulatorMath.DistanceToQuad(new Vector2(15, 5), a, b, c, d, out inside);
            Assert.False(inside);
            Assert.Equal(5f, outsideDistance, 4);

            var cornerDistance = WorldManipulatorMath.DistanceToQuad(new Vector2(12, 12), a, b, c, d, out inside);
            Assert.False(inside);
            Assert.Equal(MathF.Sqrt(8f), cornerDistance, 4);

            Assert.Equal(
                new Vector3(0, 0.5f, -0.5f),
                WorldManipulatorMath.SnapDelta(new Vector3(0.24f, 0.26f, -0.74f), 0.5f));

            var (u, v, normal) = WorldManipulatorMath.PlaneHandleAxes(2);
            Assert.Equal(Vector3.UnitY, normal);
            Assert.True(Vector3.Dot(Vector3.Cross(u, v), normal) > 0.999f);
        }

        [Fact]
        public void StretchBoundsFactorClampAndCornerScalingWork()
        {
            WorldManipulatorMath.SelectionBounds(
            [
                (new Vector3(0, 0, 0), new Vector3(2)),
                (new Vector3(4, 0, 0), new Vector3(2)),
            ], out var minimum, out var maximum);
            Assert.Equal(new Vector3(-1, -1, -1), minimum);
            Assert.Equal(new Vector3(5, 1, 1), maximum);

            Assert.True(WorldManipulatorMath.TryClampScaleFactor(
                100,
                [new Vector3(1), new Vector3(40)],
                out var clamped));
            Assert.Equal(1.6f, clamped, 4);

            Assert.True(WorldManipulatorMath.TryClampScaleFactor(
                0.0001f,
                [new Vector3(1), new Vector3(2)],
                out var minimumClamped));
            Assert.Equal(0.01f, minimumClamped, 5);

            WorldManipulatorMath.ScaleAboutCorner(
                Vector3.Zero,
                new Vector3(1, 2, 3),
                new Vector3(1, 1, 1),
                2,
                out var position,
                out var scale);
            Assert.Equal(new Vector3(2, 4, 6), position);
            Assert.Equal(new Vector3(2), scale);
        }

        [Fact]
        public void OrientedBoundsUnionEveryPrimBoxInTheAnchorFrame()
        {
            Assert.True(WorldManipulatorMath.TryComputeOrientedBounds(
            [
                (Vector3.Zero, Quaternion.Identity, new Vector3(2, 4, 6)),
                (new Vector3(10, 0, 0),
                    Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI * 0.5f),
                    new Vector3(2, 4, 6)),
            ],
                Quaternion.Identity,
                Vector3.Zero,
                out var center,
                out var halfExtents));
            // The second box is rotated 90 degrees about Z, so its local X/Y extents swap.
            Assert.Equal(5.5f, center.X, 4);
            Assert.Equal(0f, center.Y, 4);
            Assert.Equal(0f, center.Z, 4);
            Assert.Equal(6.5f, halfExtents.X, 4);
            Assert.Equal(2f, halfExtents.Y, 4);
            Assert.Equal(3f, halfExtents.Z, 4);

            // Composed world corners produce the same box; this is the linkset path, where child
            // corners must be composed through their local parent transforms first.
            var corners = new List<Vector3>();
            for (var index = 0; index < 8; index++)
            {
                corners.Add(new Vector3(
                    (index & 1) != 0 ? 1 : -1,
                    (index & 2) != 0 ? 2 : -2,
                    (index & 4) != 0 ? 3 : -3));
                corners.Add(new Vector3(
                    10 + ((index & 1) != 0 ? 2 : -2),
                    (index & 2) != 0 ? 1 : -1,
                    (index & 4) != 0 ? 3 : -3));
            }

            Assert.True(WorldManipulatorMath.TryComputeOrientedBoundsFromPoints(
                corners,
                Quaternion.Identity,
                Vector3.Zero,
                out var cornerCenter,
                out var cornerHalfExtents));
            Assert.Equal(5.5f, cornerCenter.X, 4);
            Assert.Equal(6.5f, cornerHalfExtents.X, 4);
            Assert.Equal(2f, cornerHalfExtents.Y, 4);
            Assert.Equal(3f, cornerHalfExtents.Z, 4);
        }

        [Fact]
        public void FaceScaleClampsOneAxisAndKeepsTheOppositeFaceFixed()
        {
            Assert.True(WorldManipulatorMath.TryClampFaceScaleDelta(
                [(new Vector3(9, 4, 0.3f), Quaternion.Identity)],
                Vector3.UnitX,
                100,
                out var maximum));
            Assert.Equal(55f, maximum, 4);
            Assert.True(WorldManipulatorMath.TryClampFaceScaleDelta(
                [(new Vector3(9, 4, 0.3f), Quaternion.Identity)],
                Vector3.UnitX,
                -100,
                out var minimum));
            Assert.Equal(-8.99f, minimum, 4);
            Assert.True(WorldManipulatorMath.TryClampFaceScaleDelta(
                [(new Vector3(9, 4, 0.3f), Quaternion.Identity)],
                Vector3.UnitZ,
                -100,
                out var minimumZ));
            Assert.Equal(-0.29f, minimumZ, 4);

            WorldManipulatorMath.ScaleAboutFace(
                Vector3.UnitX,
                new Vector3(10, 0, 0),
                Quaternion.Identity,
                new Vector3(2, 3, 4),
                1,
                bothSides: false,
                out var position,
                out var scale);
            Assert.Equal(new Vector3(10.5f, 0, 0), position);
            Assert.Equal(new Vector3(3, 3, 4), scale);

            WorldManipulatorMath.ScaleAboutFace(
                Vector3.UnitX,
                new Vector3(10, 0, 0),
                Quaternion.Identity,
                new Vector3(2, 3, 4),
                1,
                bothSides: true,
                out position,
                out scale);
            Assert.Equal(new Vector3(10, 0, 0), position);
            Assert.Equal(new Vector3(3, 3, 4), scale);
        }

        [Fact]
        public void FaceDirectionsFollowTheBoxRotation()
        {
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI * 0.5f);
            Assert.Equal(0, WorldManipulatorMath.NearestLocalAxis(rotation, Vector3.UnitY));
            var direction = WorldManipulatorMath.FaceDirection(rotation, 0);
            Assert.Equal(1f, direction.Y, 4);
            Assert.Equal(0f, direction.X, 4);
            Assert.Equal((1, -1f), WorldManipulatorMath.FaceAxisAndSign(3));
            Assert.Equal("-Y", WorldManipulatorMath.FaceName(3));
        }

        [Fact]
        public void GrabEdgeAutoRotateUsesTheOfficialMarginsAndYBand()
        {
            var expected = 30f * (MathF.PI / 180f) * 0.1f;
            Assert.Equal(expected, WorldManipulatorMath.GrabEdgeYawDelta(10, 1000, 0.1f), 5);
            Assert.Equal(-expected, WorldManipulatorMath.GrabEdgeYawDelta(990, 1000, 0.1f), 5);
            Assert.Equal(0f, WorldManipulatorMath.GrabEdgeYawDelta(500, 1000, 0.1f));
            Assert.Equal(0f, WorldManipulatorMath.GrabEdgeYawDelta(10, 1000, 0));

            Assert.False(WorldManipulatorMath.GrabUpdateAllowed(24, 600));
            Assert.True(WorldManipulatorMath.GrabUpdateAllowed(24.1f, 600));
            Assert.True(WorldManipulatorMath.GrabUpdateAllowed(593.9f, 600));
            Assert.False(WorldManipulatorMath.GrabUpdateAllowed(594, 600));
            Assert.False(WorldManipulatorMath.GrabUpdateAllowed(0, 600));
        }

        [Fact]
        public void ChildWorldRotationAppliesLocalThenParent()
        {
            var parent = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI * 0.5f);
            var child = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI * 0.5f);
            var composed = WorldManipulatorMath.ComposeWorldRotation(parent, child);
            var source = new Vector3(0.25f, -0.5f, 0.75f);
            var expected = Vector3.Transform(Vector3.Transform(source, child), parent);
            var actual = Vector3.Transform(source, composed);
            Assert.Equal(expected.X, actual.X, 4);
            Assert.Equal(expected.Y, actual.Y, 4);
            Assert.Equal(expected.Z, actual.Z, 4);
        }

        [Fact]
        public void DragTranslationProjectsTheMouseDeltaOntoTheAxis()
        {
            var translation = WorldManipulatorMath.DragTranslation(
                Vector3.UnitX,
                new Vector3(1, 2, 3),
                new Vector3(3.5f, 9, 9));
            Assert.Equal(new Vector3(2.5f, 0, 0), translation);
        }
    }
}
