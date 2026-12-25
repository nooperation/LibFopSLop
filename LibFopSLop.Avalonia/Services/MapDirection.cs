using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>How far away and in which direction a place on the map is.</summary>
    public static class MapDirection
    {
        private const double Near = 1;
        private const double Kilometre = 1000;
        private static readonly string[] s_directions = ["east", "north-east", "north", "north-west", "west", "south-west", "south", "south-east"];

        /// <param name="east">Metres to the east.</param>
        /// <param name="north">Metres to the north.</param>
        public static string Describe(double east, double north)
        {
            var distance = Math.Sqrt((east * east) + (north * north));
            if (distance < Near)
            {
                return "where you are";
            }

            var eighth = (int)Math.Round(Math.Atan2(north, east) / (Math.PI / 4));
            var length = distance < Kilometre
                ? string.Create(CultureInfo.CurrentCulture, $"{distance:0} m")
                : string.Create(CultureInfo.CurrentCulture, $"{distance / Kilometre:0.0} km");
            return $"{length} {s_directions[(eighth + s_directions.Length) % s_directions.Length]} of you";
        }
    }
}
