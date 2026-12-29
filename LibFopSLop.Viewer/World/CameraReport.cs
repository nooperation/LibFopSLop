using Avalonia;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>What the simulator is told about the camera: the vertical view angle in radians and the size of the world view in pixels.</summary>
    public sealed record CameraReport(float FieldOfView, int Height, int Width)
    {
        /// <summary>Null while the view has no size.</summary>
        public static CameraReport? Create(float fieldOfView, Size pixels)
        {
            if (pixels.Width < 1 || pixels.Height < 1)
            {
                return null;
            }

            var width = (int)Math.Min(ushort.MaxValue, Math.Round(pixels.Width));
            var height = (int)Math.Min(ushort.MaxValue, Math.Round(pixels.Height));
            return new CameraReport(WorldCamera.FieldOfViewForAspect(fieldOfView, width / (float)height), height, width);
        }
    }
}
