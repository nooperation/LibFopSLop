using System.Globalization;
using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>What an object's stored position is relative to, which decides its limits.</summary>
    public enum ObjectPositionSpace
    {
        /// <summary>A linkset root in the world: metres inside the region.</summary>
        Region,

        /// <summary>A linked part: metres from its root, any sign (the simulator applies the link distance).</summary>
        Linkset,

        /// <summary>A worn root: metres from its attachment point, at most 3.5 (llpanelobject.cpp:96, 1690-1701).</summary>
        AttachmentPoint,
    }

    /// <summary>
    /// Parses the Edit window's position/rotation/scale fields with the same limits as the library's
    /// ObjectTransform validation (indra/llmath ranges: region-local position, 0.01-64 m per scale axis).
    /// Rotation fields are roll/pitch/yaw degrees for <see cref="SecondLifeRotation"/>.
    /// </summary>
    public static class ObjectTransformFields
    {
        /// <summary>
        /// Reads "&lt;x, y, z&gt;" (what Copy writes and scripts use), "x, y, z" or "x y z". Anything else is refused.
        /// </summary>
        public static bool TryParseVector(string? text, out Vector3 value)
        {
            value = default;
            var trimmed = text?.Trim() ?? string.Empty;
            if (trimmed.StartsWith('<') != trimmed.EndsWith('>'))
            {
                return false;
            }

            var parts = trimmed.Trim('<', '>').Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 3
                && TryParseFinite(parts[0], parts[1], parts[2], "value", out value, out _) == true;
        }

        /// <summary>The official copy format (LLPanelObject::onCopyPos, "&lt;%g, %g, %g&gt;"), from the three fields.</summary>
        public static string FormatVector(string? x, string? y, string? z)
        {
            return $"<{x?.Trim()}, {y?.Trim()}, {z?.Trim()}>";
        }

        /// <summary>Position, rotation and size together, a line each; the words are for people and other programs.</summary>
        public static string FormatTransform(string position, string rotation, string size)
        {
            return $"Position: {position}\nRotation: {rotation}\nSize: {size}";
        }

        /// <summary>Reads what <see cref="FormatTransform"/> writes: three vectors in this order, whatever stands around them.</summary>
        public static bool TryParseTransform(string? text, out Vector3 position, out Vector3 rotation, out Vector3 size)
        {
            position = rotation = size = default;
            var parts = System.Text.RegularExpressions.Regex.Matches(text ?? string.Empty, "<[^<>]*>");
            return parts.Count == 3
                && TryParseVector(parts[0].Value, out position)
                && TryParseVector(parts[1].Value, out rotation)
                && TryParseVector(parts[2].Value, out size);
        }

        public static bool TryParsePosition(
            string? x,
            string? y,
            string? z,
            out Vector3 position,
            out string? error,
            ObjectPositionSpace space = ObjectPositionSpace.Region)
        {
            if (TryParseFinite(x, y, z, "position", out position, out error) == false)
            {
                return false;
            }

            if (space == ObjectPositionSpace.AttachmentPoint)
            {
                position = WorldAttachmentTransforms.ClampOffset(position);
                return true;
            }

            if (space == ObjectPositionSpace.Linkset)
            {
                return true;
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
