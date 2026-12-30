using System.Globalization;
using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A place in Second Life that a link leads to.</summary>
    public sealed record LinkedPlace(string Region, Vector3 Position)
    {
        /// <summary>"Sandbox Island (172, 154, 26)", from the address itself: what the link is called may be anything.</summary>
        public string Text => string.Create(CultureInfo.InvariantCulture, $"{Region} ({Position.X:0}, {Position.Y:0}, {Position.Z:0})");

        /// <summary>The address to give to others: it opens the map in a browser, and the place in any viewer.</summary>
        public string Url => string.Create(CultureInfo.InvariantCulture, $"https://maps.secondlife.com/secondlife/{Uri.EscapeDataString(Region)}/{MathF.Round(Position.X):0}/{MathF.Round(Position.Y):0}/{MathF.Round(Position.Z):0}");

        /// <summary>The place of an address, or of an app link that names one (teleport, region, worldmap); null for any other link.</summary>
        public static LinkedPlace? Of(string url)
        {
            var link = SlUrl.Parse(url);
            if (link.Type == SlUrlType.App && link.AppCommand.ToLowerInvariant() is "teleport" or "region" or "worldmap" && link.AppPath.Count > 0)
            {
                link = SlUrl.Parse("secondlife://" + string.Join('/', link.AppPath));
            }

            var region = link.Region.Trim();
            // Another grid cannot be reached from here; a line break would let an address write lines of its own
            if (link.Type != SlUrlType.Location || link.Grid != SlUrl.MainGrid || region.Length == 0 || region.Any(char.IsControl))
            {
                return null;
            }

            return new LinkedPlace(region, link.Position);
        }

        /// <summary>
        /// What stands in a message for a link: the name of the place, person or group. A web address stays as it was
        /// written, and so does a name that somebody gave a place.
        /// </summary>
        public static string ShownFor(SlUrlMatch link, string written, ISlUrlNameSource? names)
        {
            ArgumentNullException.ThrowIfNull(link);
            var isNamed = link.Kind is SlUrlKind.HttpLabel or SlUrlKind.SlAppLabel;
            if (isNamed == false && Of(link.Url) is { } place)
            {
                return place.Text;
            }

            var isApp = SlUrl.Parse(link.Url).Type is SlUrlType.App or SlUrlType.Location;
            return isApp && SlUrlMatcher.ResolveLabel(link, names) is { Length: > 0 } label ? label : written;
        }
    }
}
