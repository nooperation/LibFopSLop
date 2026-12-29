using System.Diagnostics;
using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// A floating text that was <paramref name="Beyond"/> metres too far away to show when the camera was at
    /// <paramref name="Camera"/>. It is passed over until the camera has come half that way, as the object may come the
    /// other half, and for half a second at most.
    /// </summary>
    internal readonly record struct HoverTextRest(Vector3 Camera, float TextDistance, float Beyond, long Since)
    {
        internal const double MaximumSeconds = 0.5;

        public bool Holds(Vector3 camera, float textDistance, long now)
        {
            var reach = Beyond * 0.5f;
            return Beyond > 0f
                && textDistance == TextDistance
                && Vector3.DistanceSquared(camera, Camera) < reach * reach
                && Stopwatch.GetElapsedTime(Since, now).TotalSeconds < MaximumSeconds;
        }
    }
}
