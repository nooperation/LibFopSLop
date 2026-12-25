using System.Globalization;
using System.Numerics;

namespace LibFopSLop.Client
{
    public enum SlUrlType
    {
        Invalid,
        Location,
        HomeLocation,
        LastLocation,
        App,
        Empty,
    }

    /// <summary>
    /// A Second Life URL resolved the way the official viewer resolves one before acting on it (<c>LLSLURL</c>,
    /// newview/llslurl.cpp:56-318): a location (<c>secondlife://Region/x/y/z</c>, <c>https://maps.secondlife.com/secondlife/...</c>,
    /// <c>x-grid-location-info://grid/region/...</c>) or an app command (<c>secondlife:///app/cmd/...</c>). Any other web address
    /// is <see cref="SlUrlType.Invalid"/>, which the viewer opens as a web page instead.
    /// </summary>
    public sealed class SlUrl
    {
        /// <summary>The main grid's id in the official grid manager (<c>MAINGRID</c>).</summary>
        public const string MainGrid = "util.agni.lindenlab.com";

        /// <summary>Region size and maximum height a location may name (<c>REGION_WIDTH_METERS</c>, <c>REGION_HEIGHT_METERS</c>).</summary>
        public const float RegionWidth = 256f;

        public const float RegionHeight = 4096f;

        private const string MainGridSlurlBase = "https://maps.secondlife.com/secondlife/";

        private SlUrl(SlUrlType type)
        {
            Type = type;
        }

        public SlUrlType Type { get; private set; }

        /// <summary>The grid the URL names; <see cref="MainGrid"/> for maps/slurl.com and grid-less secondlife: URLs.</summary>
        public string Grid { get; private set; } = string.Empty;

        /// <summary>The unescaped region name of a location URL.</summary>
        public string Region { get; private set; } = string.Empty;

        /// <summary>The region-local position of a location URL; (128, 128, 0) when it gives fewer than two coordinates.</summary>
        public Vector3 Position { get; private set; }

        /// <summary>The command of an app URL, for example "agent" in <c>secondlife:///app/agent/id/about</c>.</summary>
        public string AppCommand { get; private set; } = string.Empty;

        /// <summary>The path parts after the command, still escaped (the handlers unescape the parts they use).</summary>
        public IReadOnlyList<string> AppPath { get; private set; } = [];

        /// <summary>The unescaped query of an app URL.</summary>
        public string AppQuery { get; private set; } = string.Empty;

        public IReadOnlyDictionary<string, string> AppQueryMap { get; private set; } = new Dictionary<string, string>();

        /// <summary>"Region/x/y/z" with whole-number coordinates (<c>LLSLURL::getLocationString</c>).</summary>
        public string LocationString => FormatLocation(Region, Position);

        /// <summary>"Region/x/y/z", as the start location of a sign-in is written.</summary>
        public static string FormatLocation(string region, Vector3 position) => string.Create(
            CultureInfo.InvariantCulture,
            $"{region}/{(int)MathF.Round(position.X)}/{(int)MathF.Round(position.Y)}/{(int)MathF.Round(position.Z)}");

        /// <summary>
        /// Parses <paramref name="text"/>. <paramref name="currentGridHost"/> is the logged-in grid's host: an http(s)
        /// URL on that host is a location or app URL too, as it is in the official parser; any other web host is invalid.
        /// </summary>
        public static SlUrl Parse(string? text, string? currentGridHost = null)
        {
            if (string.IsNullOrEmpty(text) == true || text == "last")
            {
                return new SlUrl(SlUrlType.LastLocation);
            }

            if (text == "home")
            {
                return new SlUrl(SlUrlType.HomeLocation);
            }

            SlUri uri;
            if (text.Contains("://", StringComparison.Ordinal) == false)
            {
                // A bare "Region/x/y/z", as typed in the login location box (llslurl.cpp:72-96).
                uri = SlUri.Parse(MainGridSlurlBase + (text[0] == '/' ? text[1..] : text));
            }
            else
            {
                uri = SlUri.Parse(text);
            }

            var path = uri.PathArray.ToList();
            var result = new SlUrl(SlUrlType.Invalid);
            var scheme = uri.Scheme.ToLowerInvariant();
            if (scheme == "secondlife")
            {
                if (path.Count == 0 && uri.EscapedAuthority.Length == 0 && uri.EscapedQuery.Length == 0)
                {
                    result.Type = SlUrlType.Empty;
                    return result;
                }

                result.Grid = MainGrid;
                if (path.Count > 0 && (path[0] == "secondlife" || path[0] == "app"))
                {
                    var host = uri.HostName;
                    if (host.Length > 0)
                    {
                        result.Grid = host;
                    }
                    else if (path[0] == "app" && string.IsNullOrEmpty(currentGridHost) == false)
                    {
                        // An app URL without a grid acts on the grid the viewer is logged in to.
                        result.Grid = currentGridHost;
                    }

                    result.Type = path[0] == "secondlife" ? SlUrlType.Location : SlUrlType.App;
                    path.RemoveAt(0);
                }
                else if (uri.HostName == "app")
                {
                    result.Type = SlUrlType.App;
                }
                else
                {
                    // secondlife://Region/x/y/z: the host is the region name.
                    result.Type = SlUrlType.Location;
                    path.Insert(0, uri.EscapedAuthority);
                }
            }
            else if (scheme is "http" or "https" or "x-grid-location-info")
            {
                var host = uri.HostName.ToLowerInvariant();
                if (host is "slurl.com" or "www.slurl.com" or "maps.secondlife.com")
                {
                    result.Grid = MainGrid;
                }
                else
                {
                    if (scheme != "x-grid-location-info"
                        && string.Equals(host, currentGridHost, StringComparison.OrdinalIgnoreCase) == false)
                    {
                        return result;
                    }

                    result.Grid = host;
                }

                if (path.Count == 0)
                {
                    return result;
                }

                if (path[0] == "region" || path[0] == "secondlife")
                {
                    result.Type = SlUrlType.Location;
                    path.RemoveAt(0);
                }
                else if (path[0] == "app")
                {
                    result.Type = SlUrlType.App;
                    path.RemoveAt(0);
                }
                else
                {
                    return result;
                }
            }
            else
            {
                return result;
            }

            if (path.Count == 0)
            {
                result.Type = SlUrlType.Invalid;
                return result;
            }

            if (result.Type == SlUrlType.App)
            {
                result.AppCommand = path[0];
                path.RemoveAt(0);
                result.AppPath = path;
                result.AppQuery = uri.Query;
                result.AppQueryMap = uri.QueryMap;
                return result;
            }

            result.Region = new string(SlUri.Unescape(path[0]).Where(character => char.IsControl(character) == false).ToArray());
            path.RemoveAt(0);
            if (path.Count >= 2)
            {
                var position = new Vector3(
                    ParseComponent(path, 0),
                    ParseComponent(path, 1),
                    ParseComponent(path, 2));
                if (position.X < 0f || position.X > RegionWidth
                    || position.Y < 0f || position.Y > RegionWidth
                    || position.Z < 0f || position.Z > RegionHeight)
                {
                    result.Type = SlUrlType.Invalid;
                    return result;
                }

                result.Position = position;
            }
            else
            {
                result.Position = new Vector3(RegionWidth / 2f, RegionWidth / 2f, 0f);
            }

            return result;
        }

        /// <summary>The <c>secondlife:///app/teleport/...</c> form of a location (<c>LLSLURL::getSLURLString</c>).</summary>
        public static string TeleportUrl(string region, Vector3 position)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"secondlife:///app/teleport/{Uri.EscapeDataString(region)}/{(int)MathF.Round(position.X)}/{(int)MathF.Round(position.Y)}/{(int)MathF.Round(position.Z)}");
        }

        /// <summary>The public map address of a location, the form the viewer copies as a SLurl.</summary>
        public static string MapUrl(string region, Vector3 position)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{MainGridSlurlBase}{Uri.EscapeDataString(region)}/{(int)MathF.Round(position.X)}/{(int)MathF.Round(position.Y)}/{(int)MathF.Round(position.Z)}");
        }

        // LLVector3(const LLSD&) reads each part with asReal: a string that is not a number reads as 0.
        private static float ParseComponent(IReadOnlyList<string> parts, int index)
        {
            if (index >= parts.Count)
            {
                return 0f;
            }

            return double.TryParse(SlUri.Unescape(parts[index]), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) == true
                ? (float)value
                : 0f;
        }
    }
}
