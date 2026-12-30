using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Addresses of places as people read them: "Sandbox Island (172, 154, 26)" for secondlife://Sandbox%20Island/172/154/26.</summary>
    public static partial class PlaceText
    {
        // Somebody who walks about on a spot is still at the same place
        private const float SamePlace = 10;

        public static string Readable(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            return Address().Replace(text, static match =>
            {
                var region = Uri.UnescapeDataString(match.Groups[1].Value).Trim();
                // A line break or the like would let an address write lines of its own
                return region.Length == 0 || region.Any(char.IsControl) ? match.Value : $"{region} ({match.Groups[2].Value.Replace("/", ", ")})";
            });
        }

        /// <summary>
        /// The place that viewers write into the description of a landmark, "Parcel, Region (x, y, z) - General"; null when
        /// its owner wrote something else there.
        /// </summary>
        public static LinkedPlace? OfLandmark(string description)
        {
            ArgumentNullException.ThrowIfNull(description);
            var match = Landmark().Match(description);
            return match.Success ? new LinkedPlace(match.Groups[1].Value, new Vector3(Number(2), Number(3), Number(4))) : null;

            float Number(int group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
        }

        /// <summary>Whether two places are one and the same to a person.</summary>
        public static bool IsSame(LinkedPlace? one, LinkedPlace? other) =>
            one is not null && other is not null && string.Equals(one.Region, other.Region, StringComparison.OrdinalIgnoreCase) && Vector3.Distance(one.Position, other.Position) <= SamePlace;

        [GeneratedRegex(@"^(?:.*, )?([^,]+) \((\d{1,5}), (\d{1,5}), (\d{1,5})\)(?: - \w+)?$")]
        private static partial Regex Landmark();

        [GeneratedRegex(@"secondlife://([^/\s?#]+)/(\d{1,5}/\d{1,5}(?:/\d{1,5})?)/?", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
        private static partial Regex Address();
    }
}
