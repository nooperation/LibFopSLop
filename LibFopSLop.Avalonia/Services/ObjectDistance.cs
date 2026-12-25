using System.Globalization;
using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>How far two selected objects are from each other, between their centres.</summary>
    public static class ObjectDistance
    {
        /// <summary>The way from the first object to the second, or null when one is worn or has no known place.</summary>
        public static Vector3? Between(WorldObjectSnapshot first, WorldObjectSnapshot second)
        {
            if (first.ParentLocalId != 0 || second.ParentLocalId != 0 || first.Position is not { } start || second.Position is not { } end)
            {
                return null;
            }

            // A region handle holds the metres east and north of the corner of the map
            return Between(first.RegionHandle, start, second.RegionHandle, end);
        }

        internal static Vector3 Between(ulong firstRegion, Vector3 first, ulong secondRegion, Vector3 second)
        {
            var east = (long)(secondRegion >> 32) - (long)(firstRegion >> 32);
            var north = (long)(secondRegion & uint.MaxValue) - (long)(firstRegion & uint.MaxValue);
            return second - first + new Vector3(east, north, 0);
        }

        public static string Describe(Vector3 way)
        {
            static string Meters(float value) => value.ToString("0.###", CultureInfo.CurrentCulture);
            return $"{Meters(way.Length())} m apart, centre to centre: X {Meters(MathF.Abs(way.X))}, Y {Meters(MathF.Abs(way.Y))}, Z {Meters(MathF.Abs(way.Z))}";
        }
    }
}
