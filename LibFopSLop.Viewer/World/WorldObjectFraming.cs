using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// LLToolPie's CLICK_ACTION_ZOOM framing (lltoolpie.cpp:364-386): PADDING_FACTOR 2, angle_of_view =
    /// max(0.1, aspect &gt; 1 ? fov * aspect : fov), and the camera distance from the object's bounding-box
    /// centre is <c>extent.magnitude * 2 / atan(angle_of_view)</c>. Our orbit camera keeps its current view
    /// direction and moves to that distance instead of placing the eye explicitly, which frames the object
    /// the same way.
    /// </summary>
    public static class WorldObjectFraming
    {
        public const float PaddingFactor = 2f;

        public static float Distance(Vector3 extent, float aspect, float fieldOfViewRadians)
        {
            var angleOfView = MathF.Max(0.1f, aspect > 1f ? fieldOfViewRadians * aspect : fieldOfViewRadians);
            var magnitude = extent.Length();
            if (float.IsFinite(magnitude) == false || float.IsFinite(angleOfView) == false || angleOfView <= 0f)
            {
                return 0f;
            }

            return magnitude * PaddingFactor / MathF.Atan(angleOfView);
        }

        /// <summary>World-axis size of an oriented box: the rotation is applied to the local scale.</summary>
        public static Vector3 WorldAxisExtent(Vector3 scale, Quaternion rotation)
        {
            var matrix = Matrix4x4.CreateFromQuaternion(rotation);
            return new Vector3(
                MathF.Abs(matrix.M11) * scale.X + MathF.Abs(matrix.M21) * scale.Y + MathF.Abs(matrix.M31) * scale.Z,
                MathF.Abs(matrix.M12) * scale.X + MathF.Abs(matrix.M22) * scale.Y + MathF.Abs(matrix.M32) * scale.Z,
                MathF.Abs(matrix.M13) * scale.X + MathF.Abs(matrix.M23) * scale.Y + MathF.Abs(matrix.M33) * scale.Z);
        }
    }
}
