using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One row of a search for places: a region, or a parcel that is asked about when it is chosen.</summary>
    /// <param name="Place">Where it is; null for a parcel, which the directory lists without its region.</param>
    public sealed record FoundPlace(string Name, string Detail, LinkedPlace? Place, Guid ParcelId)
    {
        /// <summary>The directory refuses shorter texts.</summary>
        public const int ShortestText = 3;

        private const int MostRegions = 5;
        private const float RegionSize = 256;

        /// <summary>Regions first, the one of that very name before all, then the places in the order the grid gave them.</summary>
        public static IReadOnlyList<FoundPlace> Join(string wanted, IEnumerable<MapRegion> regions, IEnumerable<DirectoryPlace> places)
        {
            var found = regions
                .OrderByDescending(region => string.Equals(region.Name, wanted, StringComparison.OrdinalIgnoreCase))
                .Take(MostRegions)
                .Select(static region => new FoundPlace(region.Name, "Region", new LinkedPlace(region.Name, SlUrlMiddle), Guid.Empty));
            return [.. found, .. places.Where(static place => string.IsNullOrWhiteSpace(place.Name) == false)
                .DistinctBy(static place => place.ParcelId)
                .Select(static place => new FoundPlace(place.Name.Trim(), $"Traffic {place.Dwell:N0}", null, place.ParcelId))];
        }

        /// <summary>The place of a parcel: the grid tells it in metres from the corner of the whole map.</summary>
        public static LinkedPlace PlaceOf(string region, Vector3 global) => new(region, new Vector3(global.X % RegionSize, global.Y % RegionSize, global.Z));

        private static Vector3 SlUrlMiddle => new(RegionSize / 2, RegionSize / 2, 0);
    }
}
