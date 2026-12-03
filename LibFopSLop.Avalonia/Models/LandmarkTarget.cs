using System.Globalization;

namespace LibFopSLop.Avalonia.Models
{
    /// <summary>A decoded landmark converted to grid and region-local coordinates for the map and teleport.</summary>
    public sealed record LandmarkTarget(
        string Name,
        string RegionName,
        ulong RegionHandle,
        int GridX,
        int GridY,
        float LocalX,
        float LocalY,
        float LocalZ)
    {
        public double MapRegionX => GridX + LocalX / 256.0;
        public double MapRegionY => GridY + LocalY / 256.0;

        public string CoordinatesText =>
            string.Create(
                CultureInfo.InvariantCulture,
                $"{RegionName}, region {GridX}, {GridY}, position {LocalX:0}, {LocalY:0}, {LocalZ:0}");

        public string MapMarkerLabel => $"Landmark: {Name}";
    }
}
