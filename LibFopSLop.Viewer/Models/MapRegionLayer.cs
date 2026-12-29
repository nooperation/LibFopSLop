using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace LibFopSLop.Avalonia.Models
{
    /// <summary>
    /// Drawn over one region of a map. <paramref name="Borders"/> are in 4 m cells from the south-west corner, y to the south.
    /// </summary>
    public sealed record MapRegionLayer(int GridX, int GridY, Bitmap? Objects, Geometry? Borders);

    /// <summary>Circles around one place, their radii in regions.</summary>
    public sealed record MapRings(double RegionX, double RegionY, double[] Radii);

    /// <summary>What the camera sees: where it is, its direction (radians, from east over north), its angle and how far.</summary>
    public readonly record struct MapViewCone(double RegionX, double RegionY, double Heading, double Angle, double Regions);
}
