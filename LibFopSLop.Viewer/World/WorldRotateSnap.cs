using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// LLManipRotate's snap guide and snap regime (llmaniprotate.cpp:66-80, 782-1151, 1368-1695), in Second Life
    /// coordinates. The guide ring sits at twice the rotation ring radius; outside it the drag snaps the object axis
    /// nearest the press to absolute 5.625 degree steps measured from the closest world (or reference) axis.
    /// </summary>
    public static class WorldRotateSnap
    {
        public const float AngleIncrementDegrees = 5.625f;
        public const float InnerRadiusFactor = 2f;
        public const int TickCount = 64;

        /// <summary>SNAP_GUIDE_RADIUS_1..5: tick ends by tier (every 16th, 8th, 4th, 2nd, other tick).</summary>
        private static readonly float[] s_tickRadiusFactors = [2.8f, 2.4f, 2.2f, 2.1f, 2.05f];

        /// <summary>AXIS_ONTO_CAM_TOLERANCE: the ring counts as edge-on when its axis is within 10 degrees of the view plane.</summary>
        public static readonly float EdgeOnTolerance = MathF.Cos(80f * MathF.PI / 180f);

        public static int TickTier(int index) =>
            index % 16 == 0 ? 0 : index % 8 == 0 ? 1 : index % 4 == 0 ? 2 : index % 2 == 0 ? 3 : 4;

        /// <summary>Tick length as a multiple of the rotation ring radius.</summary>
        public static float TickLengthFactor(int index) => s_tickRadiusFactors[TickTier(index)] - InnerRadiusFactor;

        public static bool IsEdgeOn(Vector3 constraintAxis, Vector3 centerToCamera) =>
            MathF.Abs(Vector3.Dot(constraintAxis, centerToCamera)) < EdgeOnTolerance;

        /// <summary>
        /// The snap reference ("axis1") for a constraint axis: the world axis after the one the constraint mostly points
        /// along (X to Y, Y to Z, Z to X), taken in the grid frame when <paramref name="gridRelative"/> (reference grid or
        /// attachment), projected into the ring plane. <paramref name="worldAxisIndex"/> names that axis for the labels.
        /// </summary>
        public static Vector3 SnapAxis(Vector3 constraintAxis, Quaternion gridRotation, bool gridRelative, out int worldAxisIndex)
        {
            var test = gridRelative ? Vector3.Transform(constraintAxis, Quaternion.Conjugate(gridRotation)) : constraintAxis;
            test = Vector3.Abs(test);
            worldAxisIndex = test.X > test.Y && test.X > test.Z ? 1 : test.Y > test.Z ? 2 : 0;
            var axis = worldAxisIndex switch { 0 => Vector3.UnitX, 1 => Vector3.UnitY, _ => Vector3.UnitZ };
            if (gridRelative)
            {
                axis = Vector3.Transform(axis, gridRotation);
            }

            axis -= Vector3.Dot(axis, constraintAxis) * constraintAxis;
            return axis.LengthSquared() > 1e-10f ? Vector3.Normalize(axis) : Perpendicular(constraintAxis);
        }

        /// <summary>
        /// getObjectAxisClosestToMouse: the object's local axis (signed) that the press direction most points along,
        /// returned in world space through the rotation saved at drag start.
        /// </summary>
        public static Vector3 ObjectAxisClosestTo(Vector3 pressDirection, Quaternion savedRotation)
        {
            var local = Vector3.Transform(pressDirection, Quaternion.Conjugate(savedRotation));
            var abs = Vector3.Abs(local);
            var axis = abs.X > abs.Y && abs.X > abs.Z
                ? new Vector3(MathF.Sign(local.X) >= 0 ? 1f : -1f, 0f, 0f)
                : abs.Y > abs.Z
                    ? new Vector3(0f, local.Y > 0f ? 1f : -1f, 0f)
                    : new Vector3(0f, 0f, local.Z > 0f ? 1f : -1f);
            return Vector3.Transform(axis, savedRotation);
        }

        /// <summary>True when the cursor, projected on the ring plane, lies outside the guide ring.</summary>
        public static bool InSnapRegime(Vector3 cursorOnPlaneFromCenter, float ringRadiusMeters) =>
            cursorOnPlaneFromCenter.LengthSquared() > InnerRadiusFactor * InnerRadiusFactor * ringRadiusMeters * ringRadiusMeters;

        /// <summary>
        /// The press on an edge-on ring (handleMouseDownOnPart, llmaniprotate.cpp:411-428): the press point on the
        /// camera-facing plane through the centre, kept along the "up from axis" direction and pushed toward the
        /// camera onto the guide sphere. <paramref name="pressUp"/> is the press distance along that direction.
        /// </summary>
        public static Vector3 EdgeOnPressVector(
            Vector3 pressFromCenter,
            Vector3 centerToCamera,
            Vector3 constraintAxis,
            float ringRadiusMeters,
            out float pressUp)
        {
            var up = Vector3.Cross(centerToCamera, constraintAxis);
            up = up.LengthSquared() > 1e-12f ? Vector3.Normalize(up) : Perpendicular(constraintAxis);
            pressUp = Vector3.Dot(pressFromCenter, up);
            var inner = InnerRadiusFactor * ringRadiusMeters;
            var depth = pressUp * pressUp > 0.0001f ? MathF.Sqrt(MathF.Max(0f, inner * inner - pressUp * pressUp)) : inner;
            var projectedToCamera = centerToCamera - Vector3.Dot(centerToCamera, constraintAxis) * constraintAxis;
            return up * pressUp + projectedToCamera * depth;
        }

        /// <summary>
        /// The free edge-on drag (dragConstrained, llmaniprotate.cpp:1606-1626): moving the cursor one guide radius
        /// along "up from axis" turns a quarter turn, in the right-handed sense about the constraint axis.
        /// </summary>
        public static float EdgeOnFreeAngle(Vector3 cursorFromCenter, Vector3 centerToCamera, Vector3 constraintAxis, float pressUp, float ringRadiusMeters)
        {
            var up = Vector3.Cross(centerToCamera, constraintAxis);
            up = up.LengthSquared() > 1e-12f ? Vector3.Normalize(up) : Perpendicular(constraintAxis);
            var distance = Vector3.Dot(cursorFromCenter, up) - pressUp;
            var inner = InnerRadiusFactor * ringRadiusMeters;
            return inner > 0f ? distance / inner * -(MathF.PI * 0.5f) : 0f;
        }

        /// <summary>
        /// The edge-on snap test (dragConstrained, llmaniprotate.cpp:1430-1556): two snap planes sit half a ring
        /// radius either side of the ring. The cursor snaps against the first plane it is outside and in front of the
        /// guide circle (or inside / behind the far one); the returned cursor is projected onto the rotation plane and
        /// pushed back onto the guide sphere, ready for <see cref="SnappedRotation"/>. All inputs are region
        /// coordinates; <paramref name="plane"/> is 1 for the +axis plane and 2 for the -axis plane.
        /// </summary>
        public static bool TryEdgeOnSnapCursor(
            Vector3 rayOrigin,
            Vector3 rayDirection,
            Vector3 eye,
            Vector3 center,
            Vector3 constraintAxis,
            float ringRadiusMeters,
            out Vector3 cursorOnPlane,
            out int plane)
        {
            cursorOnPlane = default;
            plane = 0;
            var inner = InnerRadiusFactor * ringRadiusMeters;
            for (var sign = 1; sign >= -1; sign -= 2)
            {
                var planeCenter = center + constraintAxis * (ringRadiusMeters * 0.5f * sign);
                var toPlane = planeCenter - eye;
                if (toPlane.LengthSquared() < 1e-12f)
                {
                    continue;
                }

                toPlane = Vector3.Normalize(toPlane);
                var hit = IntersectPlane(rayOrigin, rayDirection, planeCenter, constraintAxis, out var point);
                var projected = point - planeCenter;
                var dot = Vector3.Dot(toPlane, constraintAxis);
                bool snap;
                if (MathF.Abs(dot) < 0.01f)
                {
                    IntersectPlane(rayOrigin, rayDirection, planeCenter, toPlane, out point);
                    var along = Vector3.Dot(point - planeCenter, constraintAxis);
                    snap = sign > 0 ? along > 0f : along < 0f;
                }
                else if (sign > 0 ? dot > 0f : dot < 0f)
                {
                    snap = hit && projected.Length() > inner && Vector3.Dot(projected, toPlane) < 0f;
                }
                else
                {
                    snap = projected.Length() < inner || Vector3.Dot(projected, toPlane) > 0f || hit == false;
                }

                if (snap == false)
                {
                    continue;
                }

                IntersectPlane(rayOrigin, rayDirection, planeCenter, toPlane, out point);
                projected = point - planeCenter;
                projected -= Vector3.Dot(projected, constraintAxis) * constraintAxis;
                var lateral = MathF.Min(inner, projected.Length());
                var depth = MathF.Abs(lateral) > 0.01f ? MathF.Sqrt(MathF.Max(0f, inner * inner - lateral * lateral)) : inner;
                var projectedAt = toPlane - Vector3.Dot(toPlane, constraintAxis) * constraintAxis;
                cursorOnPlane = projected - projectedAt * depth;
                plane = sign > 0 ? 1 : 2;
                return true;
            }

            return false;
        }

        /// <summary>The official free rotation step: the angle truncated toward zero to a multiple of the step.</summary>
        public static float TruncateToStep(float angle, float step) =>
            step > 0f && float.IsFinite(step) ? angle - (angle % step) : angle;

        private static bool IntersectPlane(Vector3 origin, Vector3 direction, Vector3 planePoint, Vector3 normal, out Vector3 point)
        {
            var denominator = Vector3.Dot(direction, normal);
            if (MathF.Abs(denominator) < 1e-8f)
            {
                point = planePoint;
                return false;
            }

            var t = Vector3.Dot(planePoint - origin, normal) / denominator;
            point = origin + direction * t;
            return t > 0f;
        }

        /// <summary>
        /// The right-handed rotation (radians, about <paramref name="constraintAxis"/>) that puts the object axis at the
        /// cursor's angle snapped to the nearest 5.625 degree step (dragConstrained's snap branch; LLQuaternion(-angle)).
        /// </summary>
        public static float SnappedRotation(Vector3 cursorOnPlaneFromCenter, Vector3 constraintAxis, Vector3 snapAxis, Vector3 objectAxisWorld)
        {
            var axis2 = Vector3.Cross(constraintAxis, snapAxis);
            var mouseDegrees = (MathF.Atan2(Vector3.Dot(cursorOnPlaneFromCenter, snapAxis), Vector3.Dot(cursorOnPlaneFromCenter, axis2)) * (180f / MathF.PI) + 360f) % 360f;
            var relative = (mouseDegrees + AngleIncrementDegrees * 0.5f) % AngleIncrementDegrees;
            var quantized = mouseDegrees - (relative - AngleIncrementDegrees * 0.5f);
            var objectAxis = objectAxisWorld - Vector3.Dot(objectAxisWorld, constraintAxis) * constraintAxis;
            objectAxis = objectAxis.LengthSquared() > 1e-10f ? Vector3.Normalize(objectAxis) : snapAxis;
            var angle = quantized * (MathF.PI / 180f) - MathF.Atan2(Vector3.Dot(objectAxis, snapAxis), Vector3.Dot(objectAxis, axis2));
            return WrapAngle(-angle);
        }

        /// <summary>
        /// The compass label at a major tick (index 0, 16, 32, 48), from renderSnapGuides' table: East/North/West/South
        /// (Forward/Left/Back/Right on attachments) and Up/Down, flipping with the constraint axis sign.
        /// </summary>
        public static string? TickLabel(int index, int worldAxisIndex, Vector3 constraintAxis, bool attachment)
        {
            if (index % 16 != 0)
            {
                return null;
            }

            var east = attachment ? "Forward" : "East";
            var north = attachment ? "Left" : "North";
            var west = attachment ? "Back" : "West";
            var south = attachment ? "Right" : "South";
            var quarter = index / 16;
            return worldAxisIndex switch
            {
                0 => quarter switch
                {
                    0 => east,
                    1 => constraintAxis.Z > 0f ? north : south,
                    2 => west,
                    _ => constraintAxis.Z > 0f ? south : north,
                },
                1 => quarter switch
                {
                    0 => north,
                    1 => constraintAxis.X > 0f ? "Up" : "Down",
                    2 => south,
                    _ => constraintAxis.X > 0f ? "Down" : "Up",
                },
                _ => quarter switch
                {
                    0 => "Up",
                    1 => constraintAxis.Y > 0f ? east : west,
                    2 => "Down",
                    _ => constraintAxis.Y > 0f ? west : east,
                },
            };
        }

        private static float WrapAngle(float angle)
        {
            angle %= MathF.PI * 2f;
            if (angle > MathF.PI)
            {
                angle -= MathF.PI * 2f;
            }
            else if (angle < -MathF.PI)
            {
                angle += MathF.PI * 2f;
            }

            return angle;
        }

        private static Vector3 Perpendicular(Vector3 axis)
        {
            var candidate = MathF.Abs(axis.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX;
            return Vector3.Normalize(Vector3.Cross(axis, candidate));
        }
    }
}
