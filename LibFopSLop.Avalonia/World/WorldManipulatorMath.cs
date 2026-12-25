using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Screen-constant move-gizmo math ported from the official translate manipulator
    /// (llmaniptranslate.cpp): 50-pixel axes, a 10-pixel hotspot around each projected shaft, and a
    /// drag plane that contains the axis and is as edge-on to the camera as possible.
    /// Positions and axes are render-space; SecondLifeCoordinates maps SL Z-up to render Y-up.
    /// </summary>
    public static class WorldManipulatorMath
    {
        public const float ArrowLengthPixels = 50f;
        public const float RotationRadiusPixels = 100f;
        public const float RotationRingWidthPixels = 8f;
        public const int RotationCircleSteps = 64;
        public const float RotationHotspotPixels = 8f;
        public const float StretchHotspotPixels = 11f;
        public const float StretchCornerPixels = 5f;
        public const float RotationStepDegrees = 1f;
        public const float ArrowConeFraction = 0.25f;
        public const float PlaneHandleOffsetFactor = 1.5f;
        public const float PlaneHandleSizeFactor = 0.4f;
        public const float PlaneHotspotPixels = 20f;
        public const float MinPlaneHandleDotProduct = 0.25f;
        public const float SnapGridMeters = 0.5f;
        public const float SnapRotationDegrees = 5.625f;
        public const float MinScale = 0.01f;
        public const float MaxScale = 64f;
        public const float HotspotStart = 0.2f;
        public const float HotspotEnd = 1.2f;
        public const float HotspotRadiusPixels = 10f;
        public const float MaximumSelectionDistanceMeters = 128f;
        public const float VerticalFieldOfView = MathF.PI / 3f;
        // LLToolGrabBase auto-rotation at the viewport edges (lltoolgrab.cpp:670-699).
        public const float GrabAutoRotateDegreesPerSecond = 30f;
        public const float GrabEdgeMarginDivisor = 20f;
        public const float GrabTopMarginPixels = 24f;
        public const float GrabBottomMarginPixels = 6f;

        /// <summary>
        /// Grab auto-rotation yaw for one hover sample: ±30°/s inside width/20 of either edge,
        /// zero in the middle. Positive is the agent's left turn (cameraOrbitAround/gAgent.yaw).
        /// </summary>
        public static float GrabEdgeYawDelta(
            float grabPointScreenX,
            float viewportWidth,
            float elapsedSeconds)
        {
            if (float.IsFinite(grabPointScreenX) == false
                || float.IsFinite(viewportWidth) == false
                || viewportWidth <= 0
                || float.IsFinite(elapsedSeconds) == false
                || elapsedSeconds <= 0)
            {
                return 0;
            }

            var margin = viewportWidth / GrabEdgeMarginDivisor;
            var radiansPerSecond = GrabAutoRotateDegreesPerSecond * (MathF.PI / 180f);
            if (grabPointScreenX < margin)
            {
                return radiansPerSecond * elapsedSeconds;
            }

            return grabPointScreenX > viewportWidth - margin
                ? -radiansPerSecond * elapsedSeconds
                : 0;
        }

        /// <summary>
        /// LLToolGrabBase only transmits ObjectGrabUpdate while the projected grab point is inside
        /// the official vertical band (24 px from the top, 6 px from the bottom).
        /// </summary>
        public static bool GrabUpdateAllowed(float grabPointScreenY, float viewportHeight)
        {
            return float.IsFinite(grabPointScreenY)
                && float.IsFinite(viewportHeight)
                && viewportHeight > GrabTopMarginPixels + GrabBottomMarginPixels
                && grabPointScreenY > GrabTopMarginPixels
                && grabPointScreenY < viewportHeight - GrabBottomMarginPixels;
        }

        /// <summary>Render-space directions of the three Second Life build axes.</summary>
        public static readonly Vector3 AxisX = Vector3.UnitX;
        public static readonly Vector3 AxisY = -Vector3.UnitZ;
        public static readonly Vector3 AxisZ = Vector3.UnitY;

        /// <summary>Meters per pixel on a plane at <paramref name="range"/> from the eye.</summary>
        public static float ScreenConstantMeters(
            float range,
            float viewportHeightPixels,
            float pixels,
            float verticalFieldOfView = VerticalFieldOfView)
        {
            if (viewportHeightPixels <= 0 || range <= 0 || pixels <= 0 || float.IsFinite(range) == false)
            {
                return 0;
            }

            return range * MathF.Tan(pixels / viewportHeightPixels * verticalFieldOfView);
        }

        /// <summary>Projects a render-space point to viewport pixels and returns its NDC depth.</summary>
        public static bool TryProjectToScreen(
            Vector3 renderPosition,
            Matrix4x4 viewProjection,
            float width,
            float height,
            out Vector2 screen,
            out float depth)
        {
            screen = default;
            depth = 0;
            var clip = Vector4.Transform(new Vector4(renderPosition, 1), viewProjection);
            if (float.IsFinite(clip.W) == false || clip.W <= 0.0001f)
            {
                return false;
            }

            var inverseW = 1f / clip.W;
            var ndcX = clip.X * inverseW;
            var ndcY = clip.Y * inverseW;
            if (float.IsFinite(ndcX) == false || float.IsFinite(ndcY) == false)
            {
                return false;
            }

            screen = new Vector2(
                (ndcX * 0.5f + 0.5f) * width,
                (0.5f - ndcY * 0.5f) * height);
            depth = clip.Z * inverseW;
            return true;
        }

        /// <summary>Pixel distance from a point to a projected segment, plus the closest parameter 0-1.</summary>
        public static float DistanceToSegment(Vector2 point, Vector2 start, Vector2 end, out float parameter)
        {
            var segment = end - start;
            var lengthSquared = segment.LengthSquared();
            parameter = lengthSquared <= 0.000001f
                ? 0
                : Math.Clamp(Vector2.Dot(point - start, segment) / lengthSquared, 0f, 1f);
            return Vector2.Distance(point, start + segment * parameter);
        }

        /// <summary>
        /// Normal of the drag plane for one axis: perpendicular to the axis and pointing toward the
        /// camera, so dragging along the projected axis stays stable even when the axis is near edge-on.
        /// </summary>
        public static Vector3 AxisDragPlaneNormal(Vector3 axis, Vector3 pivotToCamera)
        {
            var normal = pivotToCamera - axis * Vector3.Dot(pivotToCamera, axis);
            if (normal.LengthSquared() < 0.000001f || float.IsFinite(normal.LengthSquared()) == false)
            {
                return Vector3.UnitY;
            }

            return Vector3.Normalize(normal);
        }

        /// <summary>Intersects a ray with a plane; returns false for a parallel plane or a hit behind the ray.</summary>
        public static bool TryIntersectPlane(
            Vector3 rayOrigin,
            Vector3 rayDirection,
            Vector3 planePoint,
            Vector3 planeNormal,
            out Vector3 intersection)
        {
            intersection = default;
            var denominator = Vector3.Dot(rayDirection, planeNormal);
            if (MathF.Abs(denominator) < 0.000001f)
            {
                return false;
            }

            var distance = Vector3.Dot(planePoint - rayOrigin, planeNormal) / denominator;
            if (float.IsFinite(distance) == false || distance < 0)
            {
                return false;
            }

            intersection = rayOrigin + rayDirection * distance;
            return true;
        }

        /// <summary>Selection pivot in render space: one root's position, otherwise the combined AABB centre.</summary>
        public static Vector3 SelectionPivot(IReadOnlyList<(Vector3 Position, Vector3 Scale)> roots)
        {
            if (roots.Count == 0)
            {
                return Vector3.Zero;
            }

            if (roots.Count == 1)
            {
                return roots[0].Position;
            }

            var minimum = roots[0].Position - roots[0].Scale * 0.5f;
            var maximum = roots[0].Position + roots[0].Scale * 0.5f;
            for (var index = 1; index < roots.Count; index++)
            {
                var (position, scale) = roots[index];
                minimum = Vector3.Min(minimum, position - scale * 0.5f);
                maximum = Vector3.Max(maximum, position + scale * 0.5f);
            }

            return (minimum + maximum) * 0.5f;
        }

        /// <summary>Axis-aligned bounds of the selection roots (a rotated root's scale axes are treated as world extents).</summary>
        public static void SelectionBounds(
            IReadOnlyList<(Vector3 Position, Vector3 Scale)> roots,
            out Vector3 minimum,
            out Vector3 maximum)
        {
            if (roots.Count == 0)
            {
                minimum = Vector3.Zero;
                maximum = Vector3.Zero;
                return;
            }

            minimum = roots[0].Position - roots[0].Scale * 0.5f;
            maximum = roots[0].Position + roots[0].Scale * 0.5f;
            for (var index = 1; index < roots.Count; index++)
            {
                var (position, scale) = roots[index];
                minimum = Vector3.Min(minimum, position - scale * 0.5f);
                maximum = Vector3.Max(maximum, position + scale * 0.5f);
            }
        }

        /// <summary>
        /// Oriented selection bounds in the official style: every member's oriented prim box is
        /// transformed into the box frame (the anchor root's rotation) and unioned. A single prim
        /// therefore yields its own rotated box rather than a larger world-aligned AABB, and a
        /// linkset's children contribute their real extents.
        /// </summary>
        public static bool TryComputeOrientedBounds(
            IReadOnlyList<(Vector3 Position, Quaternion Rotation, Vector3 Scale)> members,
            Quaternion boxRotation,
            Vector3 boxOrigin,
            out Vector3 center,
            out Vector3 halfExtents)
        {
            center = Vector3.Zero;
            halfExtents = Vector3.Zero;
            if (members.Count == 0)
            {
                return false;
            }

            var rotation = NormalizeRotation(boxRotation);
            var inverseRotation = Quaternion.Conjugate(rotation);
            var minimum = new Vector3(float.MaxValue);
            var maximum = new Vector3(float.MinValue);
            foreach (var member in members)
            {
                if (IsFinite(member.Position) == false || IsFinite(member.Scale) == false)
                {
                    continue;
                }

                var memberRotation = NormalizeRotation(member.Rotation);
                var relativeRotation = NormalizeRotation(Quaternion.Multiply(inverseRotation, memberRotation));
                var half = Vector3.Abs(member.Scale) * 0.5f;
                // AABB extent of an oriented box under the relative rotation: sum the absolute
                // components of each rotated local half-axis.
                var extent =
                    Vector3.Abs(Vector3.Transform(new Vector3(half.X, 0, 0), relativeRotation))
                    + Vector3.Abs(Vector3.Transform(new Vector3(0, half.Y, 0), relativeRotation))
                    + Vector3.Abs(Vector3.Transform(new Vector3(0, 0, half.Z), relativeRotation));
                var localCenter = Vector3.Transform(member.Position - boxOrigin, inverseRotation);
                minimum = Vector3.Min(minimum, localCenter - extent);
                maximum = Vector3.Max(maximum, localCenter + extent);
            }

            if (minimum.X > maximum.X || IsFinite(minimum) == false || IsFinite(maximum) == false)
            {
                return false;
            }

            center = boxOrigin + Vector3.Transform((minimum + maximum) * 0.5f, rotation);
            halfExtents = (maximum - minimum) * 0.5f;
            return true;
        }

        /// <summary>
        /// Oriented bounds from already-composed world-space box corners. Use this for linksets:
        /// child prims store linkset-local transforms, so their corners must be composed through the
        /// parent chain (or the render matrix) before unioning. Passing local child positions would
        /// produce a giant, misplaced box.
        /// </summary>
        public static bool TryComputeOrientedBoundsFromPoints(
            IReadOnlyList<Vector3> worldCorners,
            Quaternion boxRotation,
            Vector3 boxOrigin,
            out Vector3 center,
            out Vector3 halfExtents)
        {
            center = Vector3.Zero;
            halfExtents = Vector3.Zero;
            if (worldCorners.Count == 0)
            {
                return false;
            }

            var rotation = NormalizeRotation(boxRotation);
            var inverseRotation = Quaternion.Conjugate(rotation);
            var minimum = new Vector3(float.MaxValue);
            var maximum = new Vector3(float.MinValue);
            foreach (var corner in worldCorners)
            {
                if (IsFinite(corner) == false)
                {
                    continue;
                }

                var local = Vector3.Transform(corner - boxOrigin, inverseRotation);
                minimum = Vector3.Min(minimum, local);
                maximum = Vector3.Max(maximum, local);
            }

            if (minimum.X > maximum.X || IsFinite(minimum) == false || IsFinite(maximum) == false)
            {
                return false;
            }

            center = boxOrigin + Vector3.Transform((minimum + maximum) * 0.5f, rotation);
            halfExtents = (maximum - minimum) * 0.5f;
            return true;
        }

        /// <summary>
        /// Composes a child's local rotation with its parent's world rotation. The child's rotation
        /// applies first, then the parent's: with System.Numerics' row-vector convention that is
        /// Multiply(parent, child). Used to find a linkset child's world axes for face scaling.
        /// </summary>
        public static Quaternion ComposeWorldRotation(Quaternion parentWorldRotation, Quaternion childLocalRotation)
        {
            return NormalizeRotation(
                Quaternion.Multiply(
                    NormalizeRotation(parentWorldRotation),
                    NormalizeRotation(childLocalRotation)));
        }

        /// <summary>
        /// Which local axis of a rotated prim is nearest a world-space scale direction. Face scaling
        /// always adjusts a prim's own scale component, matching LLManipScale::stretchFace's
        /// nearestAxis.
        /// </summary>
        public static int NearestLocalAxis(Quaternion rotation, Vector3 worldAxis)
        {
            var local = Vector3.Transform(worldAxis, Quaternion.Conjugate(NormalizeRotation(rotation)));
            var absolute = Vector3.Abs(local);
            return absolute.X >= absolute.Y && absolute.X >= absolute.Z
                ? 0
                : (absolute.Y >= absolute.Z ? 1 : 2);
        }

        /// <summary>Maps a stretch face index to its local axis and outward sign: +X,-X,+Y,-Y,+Z,-Z.</summary>
        public static (int Axis, float Sign) FaceAxisAndSign(int faceIndex)
        {
            return faceIndex switch
            {
                0 => (0, 1f),
                1 => (0, -1f),
                2 => (1, 1f),
                3 => (1, -1f),
                4 => (2, 1f),
                5 => (2, -1f),
                _ => throw new ArgumentOutOfRangeException(nameof(faceIndex)),
            };
        }

        /// <summary>Human-readable face name (+X, -X, ...) used by diagnostics and the readout.</summary>
        public static string FaceName(int faceIndex)
        {
            return faceIndex switch
            {
                0 => "+X",
                1 => "-X",
                2 => "+Y",
                3 => "-Y",
                4 => "+Z",
                5 => "-Z",
                _ => "?",
            };
        }

        /// <summary>World-space outward direction of one stretch face.</summary>
        public static Vector3 FaceDirection(Quaternion boxRotation, int faceIndex)
        {
            var (axis, sign) = FaceAxisAndSign(faceIndex);
            var local = axis switch
            {
                0 => new Vector3(sign, 0, 0),
                1 => new Vector3(0, sign, 0),
                _ => new Vector3(0, 0, sign),
            };
            return Vector3.Transform(local, NormalizeRotation(boxRotation));
        }

        /// <summary>
        /// Clamps a face-scale delta so every member's adjusted local axis stays in the official
        /// 0.01-64 m prim-scale range. Returns false for an unusable baseline.
        /// </summary>
        public static bool TryClampFaceScaleDelta(
            IReadOnlyList<(Vector3 Scale, Quaternion Rotation)> members,
            Vector3 worldAxis,
            float deltaMeters,
            out float clamped)
        {
            clamped = deltaMeters;
            if (members.Count == 0 || float.IsFinite(deltaMeters) == false
                || IsFinite(worldAxis) == false || worldAxis.LengthSquared() < 0.000001f)
            {
                return false;
            }

            var axisDirection = Vector3.Normalize(worldAxis);
            var minimum = float.MinValue;
            var maximum = float.MaxValue;
            foreach (var member in members)
            {
                if (IsFinite(member.Scale) == false)
                {
                    return false;
                }

                var axis = NearestLocalAxis(member.Rotation, axisDirection);
                var size = Component(member.Scale, axis);
                if (float.IsFinite(size) == false || size <= 0)
                {
                    return false;
                }

                minimum = MathF.Max(minimum, MinScale - size);
                maximum = MathF.Min(maximum, MaxScale - size);
            }

            if (minimum > maximum || float.IsFinite(minimum) == false || float.IsFinite(maximum) == false)
            {
                return false;
            }

            clamped = Math.Clamp(deltaMeters, minimum, maximum);
            return true;
        }

        /// <summary>
        /// One-sided face stretch: adjust the prim's local scale axis nearest the face direction and
        /// shift it by half the size delta so the opposite face stays fixed, unless both sides are to move
        /// (LLManipScale "Stretch Both Sides"). Rotation is unchanged.
        /// </summary>
        public static void ScaleAboutFace(
            Vector3 worldAxis,
            Vector3 position,
            Quaternion rotation,
            Vector3 scale,
            float deltaMeters,
            bool bothSides,
            out Vector3 scaledPosition,
            out Vector3 scaledScale)
        {
            var axis = NearestLocalAxis(rotation, worldAxis);
            var axisDirection = worldAxis.LengthSquared() > 0.000001f
                ? Vector3.Normalize(worldAxis)
                : AxisZ;
            scaledPosition = bothSides ? position : position + axisDirection * (deltaMeters * 0.5f);
            scaledScale = axis switch
            {
                0 => scale with { X = scale.X + deltaMeters },
                1 => scale with { Y = scale.Y + deltaMeters },
                _ => scale with { Z = scale.Z + deltaMeters },
            };
        }

        private static float Component(Vector3 vector, int axis)
        {
            return axis switch
            {
                0 => vector.X,
                1 => vector.Y,
                _ => vector.Z,
            };
        }

        private static Quaternion NormalizeRotation(Quaternion rotation)
        {
            var lengthSquared = rotation.LengthSquared();
            return float.IsFinite(lengthSquared) && lengthSquared > 0.000001f
                ? Quaternion.Normalize(rotation)
                : Quaternion.Identity;
        }

        private static bool IsFinite(Vector3 value)
        {
            return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
        }

        /// <summary>
        /// Clamps a shared stretch factor so every root's scale stays in the official 0.01-64 m
        /// range. Returns false when the baselines are already invalid.
        /// </summary>
        public static bool TryClampScaleFactor(
            float factor,
            IReadOnlyList<Vector3> scales,
            out float clamped)
        {
            clamped = factor;
            if (float.IsFinite(factor) == false || scales.Count == 0)
            {
                return false;
            }

            var minimum = float.MinValue;
            var maximum = float.MaxValue;
            foreach (var scale in scales)
            {
                minimum = MathF.Max(minimum, MinScale / MathF.Max(0.0001f, scale.X));
                minimum = MathF.Max(minimum, MinScale / MathF.Max(0.0001f, scale.Y));
                minimum = MathF.Max(minimum, MinScale / MathF.Max(0.0001f, scale.Z));
                maximum = MathF.Min(maximum, MaxScale / MathF.Max(0.0001f, scale.X));
                maximum = MathF.Min(maximum, MaxScale / MathF.Max(0.0001f, scale.Y));
                maximum = MathF.Min(maximum, MaxScale / MathF.Max(0.0001f, scale.Z));
            }

            if (minimum > maximum || float.IsFinite(minimum) == false || float.IsFinite(maximum) == false)
            {
                return false;
            }

            clamped = Math.Clamp(factor, minimum, maximum);
            return true;
        }

        /// <summary>
        /// Uniformly scales one root about a fixed opposite corner: the position orbit and the size
        /// both multiply by the same factor, while rotation is unchanged.
        /// </summary>
        public static void ScaleAboutCorner(
            Vector3 oppositeCorner,
            Vector3 position,
            Vector3 scale,
            float factor,
            out Vector3 scaledPosition,
            out Vector3 scaledScale)
        {
            scaledPosition = oppositeCorner + (position - oppositeCorner) * factor;
            scaledScale = scale * factor;
        }

        /// <summary>The shared world-space translation for a drag along <paramref name="axis"/>.</summary>
        public static Vector3 DragTranslation(
            Vector3 axis,
            Vector3 dragStart,
            Vector3 dragCurrent)
        {
            return axis * Vector3.Dot(dragCurrent - dragStart, axis);
        }

        public readonly record struct AxisHit(int Index, float Parameter, float DistancePixels, float Depth);

        /// <summary>One of the three build axes by index: 0 = X, 1 = Y, 2 = Z.</summary>
        public static Vector3 AxisDirection(int index)
        {
            return index switch
            {
                0 => AxisX,
                1 => AxisY,
                2 => AxisZ,
                _ => throw new ArgumentOutOfRangeException(nameof(index)),
            };
        }

        /// <summary>
        /// Orthonormal basis (u, v) of the plane perpendicular to one build axis, with u x v = axis
        /// so a positive atan2(u, v) angle follows the right-hand rule about that axis.
        /// </summary>
        public static (Vector3 U, Vector3 V) AxisRingBasis(int axisIndex)
        {
            return axisIndex switch
            {
                0 => (AxisY, AxisZ),
                1 => (AxisZ, AxisX),
                2 => (AxisX, AxisY),
                _ => throw new ArgumentOutOfRangeException(nameof(axisIndex)),
            };
        }

        /// <summary>
        /// Basis and normal for one translate plane handle: 0 = YZ (normal X), 1 = XZ (normal Y),
        /// 2 = XY (normal Z). <c>u x v</c> equals the normal.
        /// </summary>
        public static (Vector3 U, Vector3 V, Vector3 Normal) PlaneHandleAxes(int planeIndex)
        {
            return planeIndex switch
            {
                0 => (AxisY, AxisZ, AxisX),
                1 => (AxisZ, AxisX, AxisY),
                2 => (AxisX, AxisY, AxisZ),
                _ => throw new ArgumentOutOfRangeException(nameof(planeIndex)),
            };
        }

        /// <summary>
        /// Unclamped parameter of the closest point on a 2D segment: 0 at start, 1 at end, and values
        /// outside that range when the point is beyond an endpoint (stretch uses this to scale past 1).
        /// </summary>
        public static float SegmentParameter(Vector2 point, Vector2 start, Vector2 end)
        {
            var segment = end - start;
            var lengthSquared = segment.LengthSquared();
            return lengthSquared <= 0.000001f
                ? 0
                : Vector2.Dot(point - start, segment) / lengthSquared;
        }

        /// <summary>Pixel distance from a point to a convex quad; zero when inside.</summary>
        public static float DistanceToQuad(Vector2 point, Vector2 a, Vector2 b, Vector2 c, Vector2 d, out bool inside)
        {
            var ab = b - a;
            var bc = c - b;
            var cd = d - c;
            var da = a - d;
            var cross1 = ab.X * (point.Y - a.Y) - ab.Y * (point.X - a.X);
            var cross2 = bc.X * (point.Y - b.Y) - bc.Y * (point.X - b.X);
            var cross3 = cd.X * (point.Y - c.Y) - cd.Y * (point.X - c.X);
            var cross4 = da.X * (point.Y - d.Y) - da.Y * (point.X - d.X);
            inside = (cross1 >= 0 && cross2 >= 0 && cross3 >= 0 && cross4 >= 0)
                || (cross1 <= 0 && cross2 <= 0 && cross3 <= 0 && cross4 <= 0);
            if (inside)
            {
                return 0;
            }

            return MathF.Min(
                MathF.Min(DistanceToSegment(point, a, b, out _), DistanceToSegment(point, b, c, out _)),
                MathF.Min(DistanceToSegment(point, c, d, out _), DistanceToSegment(point, d, a, out _)));
        }

        /// <summary>Rounds each delta component to a world-space grid when snapping is on.</summary>
        public static Vector3 SnapDelta(Vector3 delta, float gridMeters)
        {
            if (gridMeters <= 0 || float.IsFinite(gridMeters) == false)
            {
                return delta;
            }

            return new Vector3(
                MathF.Round(delta.X / gridMeters) * gridMeters,
                MathF.Round(delta.Y / gridMeters) * gridMeters,
                MathF.Round(delta.Z / gridMeters) * gridMeters);
        }

        public readonly record struct RingHit(int AxisIndex, float DistancePixels, float Depth);

        /// <summary>
        /// Hit-tests a rotation ring by projecting its 64-segment outline and measuring the pixel
        /// distance to the closest segment. Works for edge-on rings too, where a plane/radius test
        /// would fail.
        /// </summary>
        public static bool TryHitRing(
            Matrix4x4 viewProjection,
            Vector2 pointer,
            float viewportWidth,
            float viewportHeight,
            Vector3 pivot,
            float radius,
            int axisIndex,
            float tolerancePixels,
            out RingHit hit)
        {
            var (u, v) = AxisRingBasis(axisIndex);
            var found = TryHitRing(viewProjection, pointer, viewportWidth, viewportHeight, pivot, radius, u, v, tolerancePixels, out hit);
            hit = hit with { AxisIndex = axisIndex };
            return found;
        }

        /// <summary>Ring hit test for a ring in an arbitrary plane spanned by <paramref name="u"/> and <paramref name="v"/>.</summary>
        public static bool TryHitRing(
            Matrix4x4 viewProjection,
            Vector2 pointer,
            float viewportWidth,
            float viewportHeight,
            Vector3 pivot,
            float radius,
            Vector3 u,
            Vector3 v,
            float tolerancePixels,
            out RingHit hit)
        {
            hit = default;
            var found = false;
            var bestDistance = float.MaxValue;
            var bestDepth = float.MaxValue;
            Vector2 previous = default;
            var previousProjected = false;
            for (var step = 0; step <= RotationCircleSteps; step++)
            {
                var angle = step / (float)RotationCircleSteps * MathF.PI * 2f;
                var point = pivot + (u * MathF.Cos(angle) + v * MathF.Sin(angle)) * radius;
                if (TryProjectToScreen(
                        point,
                        viewProjection,
                        viewportWidth,
                        viewportHeight,
                        out var projected,
                        out var depth) == false)
                {
                    previousProjected = false;
                    continue;
                }

                if (previousProjected)
                {
                    var distance = DistanceToSegment(pointer, previous, projected, out _);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        bestDepth = depth;
                        found = distance <= tolerancePixels;
                    }
                }

                previous = projected;
                previousProjected = true;
            }

            if (found == false)
            {
                return false;
            }

            hit = new RingHit(-1, bestDistance, bestDepth);
            return true;
        }

        /// <summary>Signed angle of a point in a ring plane, measured from u toward v.</summary>
        public static float AngleOnPlane(Vector3 point, Vector3 center, Vector3 u, Vector3 v)
        {
            var relative = point - center;
            return MathF.Atan2(Vector3.Dot(relative, v), Vector3.Dot(relative, u));
        }

        /// <summary>Wraps an angle into (-pi, pi] so accumulated drag deltas stay continuous.</summary>
        public static float WrapAngle(float angle)
        {
            var wrapped = angle % (MathF.PI * 2f);
            if (wrapped > MathF.PI)
            {
                wrapped -= MathF.PI * 2f;
            }
            else if (wrapped <= -MathF.PI)
            {
                wrapped += MathF.PI * 2f;
            }

            return wrapped;
        }

        public static float QuantizeAngle(float angle, float stepRadians)
        {
            if (stepRadians <= 0 || float.IsFinite(stepRadians) == false)
            {
                return angle;
            }

            return MathF.Round(angle / stepRadians) * stepRadians;
        }

        /// <summary>
        /// Rotates a root about a shared pivot: its position orbits the pivot and the world-space
        /// delta is applied after the root's own rotation (the official row-vector composition).
        /// </summary>
        public static void RotateAboutPivot(
            Vector3 position,
            Quaternion rotation,
            Vector3 pivot,
            Quaternion delta,
            out Vector3 rotatedPosition,
            out Quaternion rotatedRotation)
        {
            rotatedPosition = pivot + Vector3.Transform(position - pivot, delta);
            rotatedRotation = Quaternion.Normalize(Quaternion.Multiply(delta, rotation));
        }

        /// <summary>
        /// Hit-tests the three projected axis hotspots (the official 10-pixel radius around the shaft
        /// from 0.2 to 1.2 arrow lengths). Ties prefer the nearer axis to the camera.
        /// </summary>
        public static bool TryHitAxis(
            Matrix4x4 viewProjection,
            Vector2 pointer,
            float viewportWidth,
            float viewportHeight,
            Vector3 pivot,
            float arrowLengthMeters,
            out AxisHit hit)
        {
            return TryHitAxis(
                viewProjection,
                pointer,
                viewportWidth,
                viewportHeight,
                pivot,
                arrowLengthMeters,
                AxisDirection(0),
                AxisDirection(1),
                AxisDirection(2),
                out hit);
        }

        /// <summary>
        /// Hit-tests the axis hotspots along the given render-space axes: the grid frame's axes, which differ from
        /// the world axes for local, reference, attachment and HUD grids.
        /// </summary>
        public static bool TryHitAxis(
            Matrix4x4 viewProjection,
            Vector2 pointer,
            float viewportWidth,
            float viewportHeight,
            Vector3 pivot,
            float arrowLengthMeters,
            Vector3 axisX,
            Vector3 axisY,
            Vector3 axisZ,
            out AxisHit hit)
        {
            hit = default;
            var found = false;
            var bestDistance = float.MaxValue;
            var bestDepth = float.MaxValue;
            for (var index = 0; index < 3; index++)
            {
                var axis = index switch { 0 => axisX, 1 => axisY, _ => axisZ };
                if (TryProjectToScreen(
                        pivot + axis * (arrowLengthMeters * HotspotStart),
                        viewProjection,
                        viewportWidth,
                        viewportHeight,
                        out var start,
                        out var startDepth) == false
                    || TryProjectToScreen(
                        pivot + axis * (arrowLengthMeters * HotspotEnd),
                        viewProjection,
                        viewportWidth,
                        viewportHeight,
                        out var end,
                        out var endDepth) == false)
                {
                    continue;
                }

                var distance = DistanceToSegment(pointer, start, end, out var parameter);
                if (distance > HotspotRadiusPixels)
                {
                    continue;
                }

                var depth = (startDepth + endDepth) * 0.5f;
                if (distance < bestDistance - 0.01f
                    || (MathF.Abs(distance - bestDistance) <= 0.01f && depth < bestDepth))
                {
                    found = true;
                    bestDistance = distance;
                    bestDepth = depth;
                    hit = new AxisHit(index, parameter, distance, depth);
                }
            }

            return found;
        }
    }
}
