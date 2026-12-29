using System.Globalization;
using System.Numerics;

namespace LibFopSLop.Avalonia.Services
{
    public sealed record SlDestination(string RegionName, Vector3 Position);

    /// <summary>Parses the viewer's Region and Region/X/Y[/Z] destination forms.</summary>
    public static class SlLocationParser
    {
        public static bool TryParse(string? text, out SlDestination destination)
        {
            destination = new SlDestination(string.Empty, new Vector3(128, 128, 25));
            var value = (text ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                return false;
            }

            var parts = value.Split('/');
            if (parts.Length >= 4
                && float.TryParse(parts[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var z)
                && float.TryParse(parts[^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                && float.TryParse(parts[^3], NumberStyles.Float, CultureInfo.InvariantCulture, out var x))
            {
                var region = string.Join('/', parts[..^3]).Trim();
                if (region.Length == 0 || !IsInsideRegion(x, y, z))
                {
                    return false;
                }

                destination = new SlDestination(region, new Vector3(x, y, z));
                return true;
            }

            if (parts.Length >= 3
                && float.TryParse(parts[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y2)
                && float.TryParse(parts[^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var x2))
            {
                var region = string.Join('/', parts[..^2]).Trim();
                if (region.Length == 0 || !IsInsideRegion(x2, y2, 25))
                {
                    return false;
                }

                destination = new SlDestination(region, new Vector3(x2, y2, 25));
                return true;
            }

            if (parts.Length > 1)
            {
                // A slash always introduces coordinates; reject a malformed coordinate suffix.
                return false;
            }

            destination = new SlDestination(value, new Vector3(128, 128, 25));
            return true;
        }

        public static bool TryParseVector(string? x, string? y, string? z, out Vector3 position)
        {
            position = default;
            if (!float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var px)
                || !float.TryParse(y, NumberStyles.Float, CultureInfo.InvariantCulture, out var py)
                || !float.TryParse(z, NumberStyles.Float, CultureInfo.InvariantCulture, out var pz)
                || !IsInsideRegion(px, py, pz))
            {
                return false;
            }

            position = new Vector3(px, py, pz);
            return true;
        }

        private static bool IsInsideRegion(float x, float y, float z)
        {
            return float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z)
                && x is >= 0 and < 256 && y is >= 0 and < 256 && z >= 0;
        }
    }
}
