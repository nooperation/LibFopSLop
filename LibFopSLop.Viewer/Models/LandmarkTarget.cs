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

        /// <summary>The landmark's region id when its asset names one (the region-local form); sent with RemoteParcelRequest.</summary>
        public Guid RegionId { get; init; }

        /// <summary>Whether the map knows the region. Otherwise <see cref="RegionName"/> only tells its place on the grid.</summary>
        public bool IsRegionKnown { get; init; }

        /// <summary>Optional dot label; resident map focus uses a friend label instead of "Landmark".</summary>
        public string? MarkerLabel { get; init; }

        /// <summary>Draws the target with the friend colour instead of the landmark colour.</summary>
        public bool IsFriend { get; init; }

        /// <summary>The friend a resident focus is for (the map tracks them); empty for landmarks and for yourself.</summary>
        public Guid AvatarId { get; init; }

        public string MapMarkerLabel => MarkerLabel ?? $"Landmark: {Name}";
    }
}
