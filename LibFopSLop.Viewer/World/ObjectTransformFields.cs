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
            if (TryParseFinite(x, y, z, "Position", out position, out error) == false)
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

            error = Outside("Position X", position.X, 0, 256) ?? Outside("Position Y", position.Y, 0, 256) ?? Outside("Position Z", position.Z, 0, 4096);
            return error is null;
        }

        public static bool TryParseRotation(string? x, string? y, string? z, out Vector3 degrees, out string? error)
        {
            return TryParseFinite(x, y, z, "Rotation", out degrees, out error);
        }

        public static bool TryParseScale(string? x, string? y, string? z, out Vector3 scale, out string? error)
        {
            if (TryParseFinite(x, y, z, "Size", out scale, out error) == false)
            {
                return false;
            }

            error = Outside("Size X", scale.X, 0.01f, 64) ?? Outside("Size Y", scale.Y, 0.01f, 64) ?? Outside("Size Z", scale.Z, 0.01f, 64);
            return error is null;
        }

        private static string? Outside(string name, float value, float least, float most)
        {
            return value < least || value > most
                ? string.Create(CultureInfo.InvariantCulture, $"{name} has to be from {least} to {most} metres.")
                : null;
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
            ReadOnlySpan<string?> texts = [x, y, z];
            for (var axis = 0; axis < 3; axis++)
            {
                if (float.TryParse(texts[axis], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) == false
                    || float.IsFinite(number) == false)
                {
                    error = string.IsNullOrWhiteSpace(texts[axis])
                        ? $"{label} {"XYZ"[axis]} is empty."
                        : $"{label} {"XYZ"[axis]} has to be a number.";
                    return false;
                }

                value[axis] = number;
            }

            error = null;
            return true;
        }
    }
}
