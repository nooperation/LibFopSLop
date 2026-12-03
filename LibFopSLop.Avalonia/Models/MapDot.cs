namespace LibFopSLop.Avalonia.Models
{
    /// <summary>A point in grid-region coordinates; 1000.5 is the middle of region column 1000.</summary>
    public sealed record MapDot(
        double RegionX,
        double RegionY,
        string Name,
        bool IsSelf = false,
        bool IsFriend = false,
        bool IsLandmark = false);

    /// <summary>A region label drawn on the map.</summary>
    public sealed record MapLabel(double RegionX, double RegionY, string Name);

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
