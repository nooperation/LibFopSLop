using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Port of LLAgentCamera::calcFocusOffset (llagentcamera.cpp:412-579): the offset LLPickInfo stores as
    /// mObjectOffset (llviewerwindow.cpp:6560) and handle_object_sit sends in AgentRequestSit
    /// (llviewermenu.cpp:4633-4667). The result is a region-axis vector from the prim's position: neither rotated
    /// nor scaled into the prim's frame.
    /// </summary>
    public static class WorldFocusOffset
    {
        /// <param name="objectPosition">The prim's region position (render position in the official code).</param>
        /// <param name="objectRotation">The prim's region rotation.</param>
        /// <param name="objectScale">The prim's scale.</param>
        /// <param name="cameraOrigin">The camera position at the click.</param>
        /// <param name="cameraAt">The camera's forward axis.</param>
        /// <param name="hit">The picked surface point (original_focus_point); the mouse ray runs from the camera through it.</param>
        public static Vector3 Calculate(
            Vector3 objectPosition,
            Quaternion objectRotation,
            Vector3 objectScale,
            Vector3 cameraOrigin,
            Vector3 cameraAt,
            Vector3 hit)
        {
            var rotation = objectRotation.LengthSquared() < 1e-6f ? Quaternion.Identity : Quaternion.Normalize(objectRotation);
            var inverse = Quaternion.Conjugate(rotation);
            var extents = Vector3.Clamp(objectScale, new Vector3(0.001f), new Vector3(float.MaxValue));

            // The local axial plane most facing the camera, scaled by the prim's dimensions.
            var toCamera = SafeNormalize(Vector3.Transform(objectPosition - cameraOrigin, inverse));
            var proportions = Vector3.Abs(toCamera / extents);
            Vector3 normal;
            if (proportions.X > proportions.Y && proportions.X > proportions.Z)
            {
                normal = Vector3.Transform(Vector3.UnitX, rotation);
            }
            else if (proportions.Y > proportions.Z)
            {
                normal = Vector3.Transform(Vector3.UnitY, rotation);
            }
            else
            {
                normal = Vector3.Transform(Vector3.UnitZ, rotation);
            }

            // The mouse ray onto that plane through the prim's centre (mousePointOnPlaneGlobal).
            var rayDirection = hit - cameraOrigin;
            var denominator = Vector3.Dot(rayDirection, normal);
            var focusPoint = MathF.Abs(denominator) > 1e-6f
                ? cameraOrigin + rayDirection * (Vector3.Dot(objectPosition - cameraOrigin, normal) / denominator)
                : hit;

            var cameraToFocus = Vector3.Transform(focusPoint - cameraOrigin, inverse);
            var offset = Vector3.Transform(focusPoint - objectPosition, inverse);

            // Pull the point back inside the prim's box along the camera-to-focus line, using the axis most out of bounds.
            var clip = Vector3.Zero;
            for (var axis = 0; axis < 3; axis++)
            {
                var value = offset[axis];
                var half = extents[axis] * 0.5f;
                var outOfBounds = value > 0f ? MathF.Max(0f, value - half) : MathF.Min(0f, value + half);
                clip[axis] = MathF.Abs(cameraToFocus[axis]) < 0.0001f ? 0f : outOfBounds / cameraToFocus[axis];
            }

            var absClip = Vector3.Abs(clip);
            var scale = absClip.X > absClip.Y && absClip.X > absClip.Z ? clip.X
                : absClip.Y > absClip.Z ? clip.Y
                : clip.Z;
            offset -= scale * cameraToFocus;
            offset = Vector3.Transform(offset, rotation);

            // Bias toward the clicked surface when (relatively) close, toward the centre plane when far, unless the
            // camera is inside the prim (the official uses the FOV-zoom virtual camera; zoom is 1 here).
            var objectRelative = hit - objectPosition;
            var local = Vector3.Transform(cameraOrigin - objectPosition, inverse);
            var cameraInside = MathF.Abs(local.X) <= extents.X * 0.5f
                && MathF.Abs(local.Y) <= extents.Y * 0.5f
                && MathF.Abs(local.Z) <= extents.Z * 0.5f;
            if (cameraInside == false)
            {
                var relativeDistance = MathF.Abs(Vector3.Dot(objectRelative, cameraAt));
                var viewDistance = Vector3.Distance(objectPosition + objectRelative, cameraOrigin);
                var bias = viewDistance <= 1e-6f ? 1f : ClampRescale(relativeDistance / viewDistance, 0.1f, 0.7f, 0f, 1f);
                objectRelative = Vector3.Lerp(offset, objectRelative, bias);
            }

            return objectRelative;
        }

        private static Vector3 SafeNormalize(Vector3 value)
        {
            var length = value.Length();
            return length > 1e-6f ? value / length : Vector3.UnitZ;
        }

        /// <summary>llmath clamp_rescale.</summary>
        private static float ClampRescale(float value, float fromMin, float fromMax, float toMin, float toMax)
        {
            if (value <= fromMin)
            {
                return toMin;
            }

            if (value >= fromMax)
            {
                return toMax;
            }

            return toMin + (value - fromMin) / (fromMax - fromMin) * (toMax - toMin);
        }
    }
}
