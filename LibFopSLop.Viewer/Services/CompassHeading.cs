using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Compass directions in degrees: 0 is north, 90 is east.</summary>
    public static class CompassHeading
    {
        private static readonly string[] s_names = ["north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest"];
        private static readonly string[] s_short = ["n", "ne", "e", "se", "s", "sw", "w", "nw"];

        /// <summary>Reads "n", "north-east" or a number of degrees; null for anything else.</summary>
        public static float? Parse(string text)
        {
            var word = text.Trim().TrimEnd('°').Replace("-", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
            var index = Math.Max(Array.IndexOf(s_names, word), Array.IndexOf(s_short, word));
            if (index >= 0)
            {
                return index * 45f;
            }

            return float.TryParse(text.Trim().TrimEnd('°'), NumberStyles.Float, CultureInfo.InvariantCulture, out var degrees) && float.IsFinite(degrees)
                ? ((degrees % 360f) + 360f) % 360f
                : null;
        }

        /// <summary>The direction in words: "north" for one of the eight, else "123°".</summary>
        public static string Describe(float degrees)
        {
            var eighth = degrees / 45f;
            return MathF.Abs(eighth - MathF.Round(eighth)) < 0.001f
                ? s_names[(int)MathF.Round(eighth) % 8]
                : string.Create(CultureInfo.InvariantCulture, $"{degrees:0.#}°");
        }
    }
}
