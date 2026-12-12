using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// LLToolPie's mouse camera steering math (lltoolpie.cpp:2058-2185). While the camera is focused on the
    /// avatar, a left drag past DRAG_N_DROP_DISTANCE_THRESHOLD steers the agent's body yaw: the press point
    /// selects a steering pick, the pick and the avatar's vertical axis define a rotation sphere, and the
    /// angular difference between the sphere intersections of the old and new mouse rays becomes a yaw
    /// delta applied through gAgent.yaw. There is no pitch component; the frame's up axis is gravity up.
    /// </summary>
    public static class WorldCameraSteering
    {
        /// <summary>
        /// MIN_ROTATION_RADIUS_FRACTION (lltoolpie.cpp:2110): the rotation sphere never shrinks below this
        /// fraction of the camera's distance from the rotation centre.
        /// </summary>
        public const float MinimumRotationRadiusFraction = 0.2f;

        /// <summary>
        /// mClockwise (lltoolpie.cpp:2094-2095): the drag applies the yaw delta negated when the pick lies on
        /// the opposite side of the avatar from the camera.
        /// </summary>
        public static bool IsClockwise(Vector3 cameraEye, Vector3 frameOrigin, Vector3 steerPick)
        {
            var cameraToRotationCenter = frameOrigin - cameraEye;
            var rotationCenterToPick = steerPick - frameOrigin;
            return Vector3.Dot(cameraToRotationCenter, rotationCenterToPick) < 0f;
        }

        /// <summary>
        /// One steerCameraWithMouse sample: returns the yaw delta to apply to the agent body (already signed
        /// by <paramref name="clockwise"/>). Returns false when a mouse direction is vertical, where the
        /// official horizontal normalize() would produce a degenerate vector.
        /// </summary>
        public static bool TryComputeYawDelta(
            Vector3 cameraEye,
            Vector3 frameOrigin,
            Vector3 frameHeading,
            Vector3 steerPick,
            Vector3 currentMouseDirection,
            Vector3 previousMouseDirection,
            bool clockwise,
            out float appliedYawDelta)
        {
            appliedYawDelta = 0f;
            var frameYaw = MathF.Atan2(frameHeading.Y, frameHeading.X);
            var atAxis = new Vector3(MathF.Cos(frameYaw), MathF.Sin(frameYaw), 0f);
            // The left axis of a counter-clockwise forward frame is up x at.
            var leftAxis = new Vector3(-MathF.Sin(frameYaw), MathF.Cos(frameYaw), 0f);

            // pick_rotation_center: the frame origin raised to the steering pick's height, i.e. the vertical
            // line through the avatar (lltoolpie.cpp:2108-2110).
            var rotationCenter = new Vector3(frameOrigin.X, frameOrigin.Y, steerPick.Z);
            var minRotationRadius = MinimumRotationRadiusFraction * Vector3.Distance(rotationCenter, cameraEye);
            var pickDistance = MathF.Max(Vector3.Distance(steerPick, rotationCenter), minRotationRadius);

            // adjusted_camera_pos: the camera origin moved vertically onto the rotation centre's height, so
            // the mouse ray and the sphere share one horizontal plane (lltoolpie.cpp:2113-2114).
            var adjustedCamera = new Vector3(cameraEye.X, cameraEye.Y, rotationCenter.Z);
            var cameraDistance = Vector3.Distance(adjustedCamera, rotationCenter);
            if (cameraDistance < 0.0001f)
            {
                return false;
            }

            if (TryProjectToHorizontal(currentMouseDirection, out var currentRay) == false
                || TryProjectToHorizontal(previousMouseDirection, out var previousRay) == false)
            {
                return false;
            }

            var yawAngle = YawAngle(adjustedCamera, rotationCenter, pickDistance, cameraDistance, atAxis, leftAxis, currentRay, currentRay);

            // The official old-angle fallback's sign test reads mouse_ray (the current ray) instead of
            // old_mouse_ray (lltoolpie.cpp:2138-2146); reproduced for exact parity.
            var oldYawAngle = YawAngle(adjustedCamera, rotationCenter, pickDistance, cameraDistance, atAxis, leftAxis, previousRay, currentRay);

            var deltaAngle = yawAngle - oldYawAngle;
            appliedYawDelta = clockwise ? deltaAngle : -deltaAngle;
            return float.IsFinite(appliedYawDelta);
        }

        private static bool TryProjectToHorizontal(Vector3 direction, out Vector3 horizontal)
        {
            horizontal = new Vector3(direction.X, direction.Y, 0f);
            var lengthSquared = horizontal.LengthSquared();
            if (float.IsFinite(lengthSquared) == false || lengthSquared < 0.0000001f)
            {
                horizontal = default;
                return false;
            }

            horizontal /= MathF.Sqrt(lengthSquared);
            return true;
        }

        private static float YawAngle(
            Vector3 camera,
            Vector3 center,
            float radius,
            float cameraDistance,
            Vector3 atAxis,
            Vector3 leftAxis,
            Vector3 mouseRay,
            Vector3 fallbackRay)
        {
            if (IntersectRayWithSphereFar(camera, mouseRay, center, radius, out var intersection))
            {
                var offset = intersection - center;
                return MathF.Atan2(Vector3.Dot(offset, leftAxis), Vector3.Dot(offset, atAxis));
            }

            // The ray misses the sphere (the camera is outside it), so the official uses the tangent angle
            // (lltoolpie.cpp:2131-2137). The clamp only guards float rounding; a miss implies radius <
            // cameraDistance in exact arithmetic.
            var angle = MathF.PI / 2f + MathF.Asin(Math.Clamp(radius / cameraDistance, -1f, 1f));
            return Vector3.Dot(fallbackRay, leftAxis) < 0f ? -angle : angle;
        }

        /// <summary>intersect_ray_with_sphere with FAR_INTERSECTION (lltoolpie.cpp:2031-2055).</summary>
        private static bool IntersectRayWithSphereFar(Vector3 rayPoint, Vector3 rayDirection, Vector3 center, float radius, out Vector3 intersection)
        {
            var sphereToRayStart = rayPoint - center;
            var b = 2f * Vector3.Dot(rayDirection, sphereToRayStart);
            var c = sphereToRayStart.LengthSquared() - radius * radius;
            var discriminant = b * b - 4f * c;
            if (discriminant < 0f)
            {
                intersection = default;
                return false;
            }

            var root = MathF.Sqrt(discriminant);
            var t0 = (-b - root) / 2f;
            var t = t0 > 0f ? t0 : (-b + root) / 2f;
            intersection = rayPoint + rayDirection * t;
            return true;
        }
    }
}
