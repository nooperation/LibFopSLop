namespace LibFopSLop.Avalonia.Services
{
    /// <summary>The Second Life map tile grid: level 1 is one region per 256 px tile, and each
    /// level doubles the number of regions covered by a tile.</summary>
    public static class MapTileMath
    {
        public const int TilePixels = 256;
        public const int MinimumZoom = 1;
        public const int MaximumZoom = 8;

        public static int ClampZoom(int zoom)
        {
            return Math.Clamp(zoom, MinimumZoom, MaximumZoom);
        }

        public static int TileRegions(int zoom)
        {
            return 1 << (ClampZoom(zoom) - 1);
        }

        public static int AlignToTile(int regionCoordinate, int zoom)
        {
            if (regionCoordinate < 0)
            {
                regionCoordinate = 0;
            }

            var size = TileRegions(zoom);
            return regionCoordinate - regionCoordinate % size;
        }

        public static int AlignToTileSize(int regionCoordinate, int tileRegions)
        {
            if (regionCoordinate < 0)
            {
                regionCoordinate = 0;
            }

            if (tileRegions <= 0)
            {
                tileRegions = 1;
            }

            return regionCoordinate - regionCoordinate % tileRegions;
        }

        public static double PixelsPerRegion(int zoom)
        {
            return TilePixels / (double)TileRegions(zoom);
        }

        public static double ClampRegionCoordinate(double coordinate)
        {
            if (double.IsFinite(coordinate) == false)
            {
                return 0;
            }

            return Math.Clamp(coordinate, 0, 1_048_000);
        }

        /// <summary>Formats extra map magnification, including the mini map's zoomed-out fractions.</summary>
        public static string FormatMagnification(double magnification)
        {
            if (magnification >= 1)
            {
                return FormattableString.Invariant($"{magnification:0}×");
            }

            var denominator = (int)Math.Round(1 / magnification);
            return FormattableString.Invariant($"1/{denominator}×");
        }
    }
}
