namespace LibFopSLop.Avalonia.Models
{
    /// <summary>A point in grid-region coordinates; 1000.5 is the middle of region column 1000.</summary>
    /// <param name="Rgb">The user's own colour for this person, 0xRRGGBB, instead of that of the kind of dot.</param>
    public sealed record MapDot(
        double RegionX,
        double RegionY,
        string Name,
        bool IsSelf = false,
        bool IsFriend = false,
        bool IsLandmark = false,
        Guid Id = default,
        uint? Rgb = null);

    /// <summary>A region label drawn on the map.</summary>
    public sealed record MapLabel(double RegionX, double RegionY, string Name);

    public enum MapMarkerKind
    {
        Infohub,
        LandForSale,
        GeneralEvent,
        ModerateEvent,
        AdultEvent,

        /// <summary>A place of the teleport history.</summary>
        Visited,

        /// <summary>A place the user wrote a note about.</summary>
        Note,
    }

    /// <summary>A map layer marker such as an infohub, land sale, or event.</summary>
    /// <param name="Area">For land-for-sale rows, the parcel area in square metres; otherwise zero.</param>
    public sealed record MapMarker(double RegionX, double RegionY, string Name, MapMarkerKind Kind, double Area = 0);

    public sealed class MapRegionClickedEventArgs : EventArgs
    {
        public MapRegionClickedEventArgs(double regionX, double regionY)
        {
            RegionX = regionX;
            RegionY = regionY;
        }

        public double RegionX { get; }
        public double RegionY { get; }
    }
}
