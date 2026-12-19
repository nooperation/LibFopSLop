using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Screen-space rectangle selection math for the build select tool
    /// (LLToolSelectRect::handleRectangleSelection in indra/newview/llglsandbox.cpp and
    /// LLToolSelectRect::outsideSlop in indra/newview/lltoolselectrect.cpp). The official viewer builds a
    /// narrow view frustum from the drag rectangle and includes a drawable when its bounding sphere
    /// intersects and any renderable vertex is inside (<c>sRectSelectInclusive</c> default true); this
    /// port projects the prim's oriented bounding box and tests the projected hull against the
    /// rectangle, which needs no GPU readback.
    /// </summary>
    public static class WorldRectangleSelection
    {
        /// <summary>SLOP_RADIUS: a drag leaves the click state only after 5 pixels on either axis.</summary>
        public const float SlopRadius = 5f;

        /// <summary>MaxSelectDistance default from settings.xml: selection is capped 128 m from the avatar.</summary>
        public const float MaximumSelectDistanceMeters = 128f;

        /// <summary>
        /// True when <paramref name="point"/> is at least five pixels away from the press on either axis
        /// (LLToolSelectRect::outsideSlop treats the rectangle as clipped, not circular).
        /// </summary>
        public static bool OutsideSlop(Vector2 start, Vector2 point)
        {
            return MathF.Abs(point.X - start.X) >= SlopRadius || MathF.Abs(point.Y - start.Y) >= SlopRadius;
        }

        /// <summary>
        /// True when the screen-space projection of an object's unit bounding box transformed by
        /// <paramref name="renderTransform"/> overlaps the drag rectangle. Rectangle corners are in
        /// viewport pixels with Y growing downward, the same space as pointer positions.
        /// With <paramref name="requireAllCorners"/> (Select By Surrounding on: RectangleSelectInclusive, the official
        /// default, is passed as all_verts) every box corner must be in front of the eye and inside the rectangle, the
        /// box-corner form of LLViewerCamera::areVertsVisible(all_verts) (llviewercamera.cpp:723-780,
        /// llglsandbox.cpp:163,221). Box corners enclose the vertices, so this is slightly stricter than the official
        /// per-vertex test for rounded prims.
        /// </summary>
        public static bool IntersectsBox(
            Matrix4x4 renderTransform,
            Matrix4x4 viewProjection,
            float width,
            float height,
            Vector2 dragStart,
            Vector2 dragEnd,
            bool requireAllCorners = false)
        {
            if (width <= 0f || height <= 0f)
            {
                return false;
            }

            Span<Vector2> corners = stackalloc Vector2[8];
            var cornerCount = 0;
            for (var index = 0; index < 8; index++)
            {
                var local = new Vector3(
                    (index & 1) == 0 ? -0.5f : 0.5f,
                    (index & 2) == 0 ? -0.5f : 0.5f,
                    (index & 4) == 0 ? -0.5f : 0.5f);
                var world = Vector3.Transform(local, renderTransform);
                var clip = Vector4.Transform(new Vector4(world, 1f), viewProjection);
                if (float.IsFinite(clip.W) == false || clip.W <= 0.0001f)
                {
                    // Corners behind the eye have no screen position. Like the official frustum test,
                    // an object entirely behind the camera is not selected; a straddling object keeps
                    // the corners that are in front.
                    continue;
                }

                var inverseW = 1f / clip.W;
                var ndcX = clip.X * inverseW;
                var ndcY = clip.Y * inverseW;
                if (float.IsFinite(ndcX) == false || float.IsFinite(ndcY) == false)
                {
                    continue;
                }

                corners[cornerCount++] = new Vector2(
                    (ndcX * 0.5f + 0.5f) * width,
                    (0.5f - ndcY * 0.5f) * height);
            }

            if (cornerCount == 0)
            {
                return false;
            }

            var left = MathF.Min(dragStart.X, dragEnd.X);
            var right = MathF.Max(dragStart.X, dragEnd.X);
            var top = MathF.Min(dragStart.Y, dragEnd.Y);
            var bottom = MathF.Max(dragStart.Y, dragEnd.Y);
            if (requireAllCorners)
            {
                if (cornerCount != 8)
                {
                    return false;
                }

                for (var index = 0; index < 8; index++)
                {
                    var corner = corners[index];
                    if (corner.X < left || corner.X > right || corner.Y < top || corner.Y > bottom)
                    {
                        return false;
                    }
                }

                return true;
            }

            // Cheap reject before the exact separating-axis test.
            var minimumX = float.PositiveInfinity;
            var maximumX = float.NegativeInfinity;
            var minimumY = float.PositiveInfinity;
            var maximumY = float.NegativeInfinity;
            for (var index = 0; index < cornerCount; index++)
            {
                minimumX = MathF.Min(minimumX, corners[index].X);
                maximumX = MathF.Max(maximumX, corners[index].X);
                minimumY = MathF.Min(minimumY, corners[index].Y);
                maximumY = MathF.Max(maximumY, corners[index].Y);
            }

            if (maximumX < left || minimumX > right || maximumY < top || minimumY > bottom)
            {
                return false;
            }

            if (cornerCount == 1)
            {
                return true;
            }

            // Separating-axis test between the convex hull of the projected corners and the rectangle.
            // The rectangle's own axes cover its edges; every pair of projected corners contributes a
            // candidate axis, which includes every hull edge normal. Extra axes cannot produce a false
            // separation, so the test stays exact without ordering the hull.
            if (Separates(corners, cornerCount, Vector2.UnitX, left, right, top, bottom)
                || Separates(corners, cornerCount, Vector2.UnitY, left, right, top, bottom))
            {
                return false;
            }

            for (var first = 0; first < cornerCount; first++)
            {
                for (var second = first + 1; second < cornerCount; second++)
                {
                    var edge = corners[second] - corners[first];
                    if (edge.LengthSquared() <= 0.000001f)
                    {
                        continue;
                    }

                    var axis = new Vector2(-edge.Y, edge.X);
                    if (Separates(corners, cornerCount, axis, left, right, top, bottom))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool Separates(
            ReadOnlySpan<Vector2> corners,
            int cornerCount,
            Vector2 axis,
            float left,
            float right,
            float top,
            float bottom)
        {
            var minimum = float.PositiveInfinity;
            var maximum = float.NegativeInfinity;
            for (var index = 0; index < cornerCount; index++)
            {
                var projection = Vector2.Dot(corners[index], axis);
                minimum = MathF.Min(minimum, projection);
                maximum = MathF.Max(maximum, projection);
            }

            var rectangleMinimum = MathF.Min(
                MathF.Min(Vector2.Dot(new Vector2(left, top), axis), Vector2.Dot(new Vector2(right, top), axis)),
                MathF.Min(Vector2.Dot(new Vector2(left, bottom), axis), Vector2.Dot(new Vector2(right, bottom), axis)));
            var rectangleMaximum = MathF.Max(
                MathF.Max(Vector2.Dot(new Vector2(left, top), axis), Vector2.Dot(new Vector2(right, top), axis)),
                MathF.Max(Vector2.Dot(new Vector2(left, bottom), axis), Vector2.Dot(new Vector2(right, bottom), axis)));
            return maximum < rectangleMinimum || rectangleMaximum < minimum;
        }
    }
}
