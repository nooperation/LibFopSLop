using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The stretch tool's snap guides and snapping from LLManipScale (llmanipscale.cpp): guide directions and snap
    /// units (updateSnapGuides, 1306-1545), the face and corner snap regimes (dragFace 1053-1126, dragCorner 849-906),
    /// the scale limits (partToMaxScale/partToMinScale, 1986-2030) and the tick values (renderSnapGuides, 1739-1834).
    /// Everything is in Second Life coordinates; the box frame is the selection bounding box. Only the non-uniform
    /// stretch (scaling about the opposite face or corner) is modelled, which is the only stretch the viewer offers.
    /// </summary>
    public static class WorldStretchSnap
    {
        /// <summary>SNAP_GUIDE_SCREEN_OFFSET: the guides sit this fraction of the view width off the scale line.</summary>
        public const float ScreenOffset = 0.05f;

        /// <summary>SNAP_GUIDE_SCREEN_LENGTH.</summary>
        public const float ScreenLength = 0.7f;

        /// <summary>DEFAULT_MAX_PRIM_SCALE (mesh-enabled grids).</summary>
        public const float MaxPrimScale = 64f;

        /// <summary>MIN_PRIM_SCALE.</summary>
        public const float MinPrimScale = 0.01f;

        /// <summary>Snap guides drawn as part of a drag: guide directions, snap units and tick spacing.</summary>
        public readonly record struct Guides(
            Vector3 ScaleCenter,
            Vector3 ScaleDirection,
            Vector3 GuideDirection1,
            Vector3 GuideDirection2,
            Vector3 PlaneNormal1,
            Vector3 PlaneNormal2,
            float Unit1,
            float Unit2,
            int TickPixelSpacing1,
            int TickPixelSpacing2,
            float MinScale,
            float MaxScale);

        /// <summary>A guide distance of <paramref name="fraction"/> view widths at <paramref name="distance"/> metres.</summary>
        public static float ScreenMeters(float fraction, float viewWidthPixels, float distance, float pixelMeterRatio) =>
            pixelMeterRatio > 0f ? fraction * viewWidthPixels * distance / pixelMeterRatio : 0f;

        /// <summary>
        /// The guide length: the screen length divided by how far the guides lean away from the camera, never by
        /// less than 0.1 (a face's two guides point opposite ways, so the face guides are always ten times longer).
        /// </summary>
        public static float GuideLength(float screenLengthMeters, Vector3 guide1, Vector3 guide2, Vector3 cameraAt) =>
            screenLengthMeters / MathF.Max(0.1f, MathF.Min(Vector3.Dot(guide1, cameraAt), Vector3.Dot(guide2, cameraAt)));

        /// <summary>
        /// The face guide direction: the box axis nearest the screen direction perpendicular to the stretch line,
        /// turned to point up on screen.
        /// </summary>
        public static Vector3 FaceGuideDirection(Vector3 scaleDirection, Vector3 cameraAt, Vector3 cameraUp, Quaternion boxRotation)
        {
            var offAxis = Vector3.Cross(scaleDirection, cameraAt);
            offAxis = offAxis.LengthSquared() > 1e-12f ? Vector3.Normalize(offAxis) : Vector3.UnitZ;
            var relative = Vector3.Abs(Vector3.Transform(offAxis, Quaternion.Conjugate(boxRotation)));
            var local = relative.X > relative.Y && relative.X > relative.Z
                ? Vector3.UnitX
                : relative.Y > relative.Z ? Vector3.UnitY : Vector3.UnitZ;
            var guide = Vector3.Transform(local, boxRotation);
            return Vector3.Dot(guide, cameraUp) > 0f ? guide : -guide;
        }

        /// <summary>The per-axis sign flip of a corner: corner bit set (positive side) flips that axis.</summary>
        public static Vector3 CornerAxisFlip(int corner) => new(
            (corner & 1) != 0 ? -1f : 1f,
            (corner & 2) != 0 ? -1f : 1f,
            (corner & 4) != 0 ? -1f : 1f);

        /// <summary>
        /// The corner guides in box-local axes: the face most turned toward or away from the camera is scaled and
        /// its two in-plane axes carry the guides, each labelled with the other axis' grid scale.
        /// </summary>
        public static (Vector3 Guide1, float Unit1, Vector3 Guide2, float Unit2) CornerGuidesLocal(
            int corner,
            Vector3 localCameraDirection,
            Vector3 boxExtents,
            Vector3 gridScale)
        {
            var flip = CornerAxisFlip(corner);
            var direction = localCameraDirection * flip;
            direction = new Vector3(
                boxExtents.X > 0f ? direction.X / boxExtents.X : direction.X,
                boxExtents.Y > 0f ? direction.Y / boxExtents.Y : direction.Y,
                boxExtents.Z > 0f ? direction.Z / boxExtents.Z : direction.Z);
            int scaleFace;
            if (direction.X > 0f == direction.Y > 0f)
            {
                if (direction.Z > 0f == direction.Y > 0f)
                {
                    var magnitude = Vector3.Abs(direction);
                    scaleFace = magnitude.X > magnitude.Y
                        ? (magnitude.X > magnitude.Z ? 0 : 2)
                        : (magnitude.Y > magnitude.Z ? 1 : 2);
                }
                else
                {
                    scaleFace = 2;
                }
            }
            else
            {
                scaleFace = direction.Z > 0f == direction.Y > 0f ? 0 : 1;
            }

            return scaleFace switch
            {
                0 => (Vector3.UnitY * flip, gridScale.Z, Vector3.UnitZ * flip, gridScale.Y),
                1 => (Vector3.UnitX * flip, gridScale.Z, Vector3.UnitZ * flip, gridScale.X),
                _ => (Vector3.UnitX * flip, gridScale.Y, Vector3.UnitY * flip, gridScale.X),
            };
        }

        /// <summary>
        /// partToMaxScale/partToMinScale for a part's unit vector in a box centred on its origin: the largest and
        /// smallest distance from the scale centre along the stretch line that keeps every axis within prim limits.
        /// </summary>
        public static (float Min, float Max) PartLimits(Vector3 partUnit, Vector3 halfExtents)
        {
            var extents = new Vector3(
                partUnit.X != 0f ? MathF.Abs(halfExtents.X) : 0f,
                partUnit.Y != 0f ? MathF.Abs(halfExtents.Y) : 0f,
                partUnit.Z != 0f ? MathF.Abs(halfExtents.Z) : 0f);
            var length = extents.Length();
            var maxExtent = MathF.Max(extents.X, MathF.Max(extents.Y, extents.Z));
            var minExtent = MaxPrimScale;
            if (extents.X > 0f && extents.X < minExtent) minExtent = extents.X;
            if (extents.Y > 0f && extents.Y < minExtent) minExtent = extents.Y;
            if (extents.Z > 0f && extents.Z < minExtent) minExtent = extents.Z;
            var max = maxExtent > 0f ? length * MaxPrimScale / maxExtent : MaxPrimScale;
            return (length * MinPrimScale / minExtent, max);
        }

        /// <summary>Completes the guides from the two guide directions and their raw grid units (updateSnapGuides tail).</summary>
        public static Guides Complete(
            Vector3 scaleCenter,
            Vector3 scaleDirection,
            Vector3 guide1,
            Vector3 guide2,
            Vector3 snapDirection1,
            Vector3 snapDirection2,
            float unit1,
            float unit2,
            (float Min, float Max) limits)
        {
            static Vector3 NormalOrZero(Vector3 value) =>
                value.LengthSquared() > 1e-12f ? Vector3.Normalize(value) : Vector3.Zero;

            static int Spacing(Vector3 scale, Vector3 guide)
            {
                var length = Vector3.Cross(scale, guide).Length();
                return length > 1e-6f ? (int)MathF.Round(WorldBuildGrid.MinDivisionPixelWidth / length) : WorldBuildGrid.MinDivisionPixelWidth;
            }

            var dot1 = Vector3.Dot(snapDirection1, scaleDirection);
            var dot2 = Vector3.Dot(snapDirection2, scaleDirection);
            return new Guides(
                scaleCenter,
                scaleDirection,
                guide1,
                guide2,
                NormalOrZero(Vector3.Cross(guide1, scaleDirection)),
                NormalOrZero(Vector3.Cross(guide2, scaleDirection)),
                MathF.Abs(dot1) > 1e-6f ? unit1 / dot1 : unit1,
                MathF.Abs(dot2) > 1e-6f ? unit2 / dot2 : unit2,
                Spacing(scaleDirection, guide1),
                Spacing(scaleDirection, guide2),
                limits.Min,
                limits.Max);
        }

        /// <summary>
        /// dragFace's snap of the distance from the scale centre: inside the limits the distance moves to the nearest
        /// multiple of <c>unit / subdivisions</c> (C fmod semantics, clamped so the snapped value stays in the limits);
        /// beyond them it pins to the limit.
        /// </summary>
        public static float SnapFaceDistance(float dragDistance, float unit, float subdivisions, float min, float max)
        {
            if (dragDistance > max)
            {
                return max;
            }

            if (dragDistance < min)
            {
                return min;
            }

            var step = unit / subdivisions;
            if (step <= 0f || float.IsFinite(step) == false)
            {
                return dragDistance;
            }

            var snap = step * 0.5f;
            var relative = ((dragDistance + snap) % step) - snap;
            relative = Math.Clamp(relative, dragDistance - max, dragDistance - min);
            return MathF.Abs(relative) < snap ? dragDistance - relative : dragDistance;
        }

        /// <summary>dragCorner's snap of the distance along the diagonal, clamped to the limits.</summary>
        public static float SnapCornerDistance(float dragDistance, float unit, float subdivisions, float min, float max)
        {
            var step = unit / subdivisions;
            if (step <= 0f || float.IsFinite(step) == false)
            {
                return Math.Clamp(dragDistance, min, max);
            }

            var snap = step * 0.5f;
            var relative = (dragDistance + snap) % step;
            return Math.Clamp(dragDistance - (relative - snap), min, max);
        }

        /// <summary>
        /// The point on the stretch line whose component perpendicular to <paramref name="guide"/> matches the cursor's
        /// (inverse_projected_vec of orthogonal_component in dragCorner).
        /// </summary>
        public static Vector3 ProjectedDragPosition(Vector3 scaleDirection, Vector3 cursorFromCenter, Vector3 guide)
        {
            var orthogonal = cursorFromCenter - Vector3.Dot(cursorFromCenter, guide) * guide;
            var length = orthogonal.Length();
            if (length < 1e-9f)
            {
                return Vector3.Zero;
            }

            var dot = Vector3.Dot(scaleDirection, orthogonal / length);
            return MathF.Abs(dot) > 1e-6f ? scaleDirection * (length / dot) : Vector3.Zero;
        }

        /// <summary>The label of tick <paramref name="multiple"/> (world metres, otherwise multiples of the box).</summary>
        public static float TickValue(float multiple, float maxSubdivisions, bool worldMode, float resolution) =>
            worldMode ? multiple / (maxSubdivisions / resolution) : multiple / (2f * maxSubdivisions);
    }
}
