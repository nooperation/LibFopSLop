using System.Globalization;
using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Parses the Edit window's position/rotation/scale fields with the same limits as the library's
    /// ObjectTransform validation (indra/llmath ranges: region-local position, 0.01-64 m per scale axis).
    /// Rotation fields are roll/pitch/yaw degrees for <see cref="SecondLifeRotation"/>.
    /// </summary>
    public static class ObjectTransformFields
    {
        public static bool TryParsePosition(string? x, string? y, string? z, out Vector3 position, out string? error)
        {
            if (TryParseFinite(x, y, z, "position", out position, out error) == false)
            {
                return false;
            }

            if (position.X is < 0 or > 256 || position.Y is < 0 or > 256 || position.Z is < 0 or > 4096)
            {
                error = "Position X/Y must be 0-256 and Z must be 0-4096.";
                return false;
            }

            error = null;
            return true;
        }

        public static bool TryParseRotation(string? x, string? y, string? z, out Vector3 degrees, out string? error)
        {
            return TryParseFinite(x, y, z, "rotation", out degrees, out error);
        }

        public static bool TryParseScale(string? x, string? y, string? z, out Vector3 scale, out string? error)
        {
            if (TryParseFinite(x, y, z, "scale", out scale, out error) == false)
            {
                return false;
            }

            if (scale.X is < 0.01f or > 64
                || scale.Y is < 0.01f or > 64
                || scale.Z is < 0.01f or > 64)
            {
                error = "Each scale axis must be between 0.01 and 64 meters.";
                return false;
            }

            error = null;
            return true;
        }

        private static bool TryParseFinite(
            string? x,
            string? y,
            string? z,
            string label,
            out Vector3 value,
            out string? error)
        {
            value = Vector3.Zero;
            if (float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var px) == false
                || float.TryParse(y, NumberStyles.Float, CultureInfo.InvariantCulture, out var py) == false
                || float.TryParse(z, NumberStyles.Float, CultureInfo.InvariantCulture, out var pz) == false
                || float.IsFinite(px) == false
                || float.IsFinite(py) == false
                || float.IsFinite(pz) == false)
            {
                error = $"Enter a finite {label} X, Y and Z.";
                return false;
            }

            value = new Vector3(px, py, pz);
            error = null;
            return true;
        }
    }
}
