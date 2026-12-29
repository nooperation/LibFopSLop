using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A camera path the resident kept, with the region it was made in.</summary>
    public sealed record SavedCameraPath(string Name, string Region, bool IsLoop, List<CameraPathPoint> Points)
    {
        public const int MostPoints = 200;

        // What a screen reader says for it in the list of paths
        public override string ToString() => Name;

        public bool IsUsable()
        {
            return string.IsNullOrWhiteSpace(Name) == false && Points is { Count: > 0 and <= MostPoints } && Points.All(static point => point?.IsUsable() == true);
        }
    }
}
