using System.Numerics;
using System.Text.Json.Serialization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// A camera view the resident made (LLFloaterCameraPresets): CameraOffsetRearView and FocusOffsetRearView in the
    /// avatar's frame, x forward, y left, z up. Plain numbers, so the settings file can hold them.
    /// </summary>
    [method: JsonConstructor]
    public sealed record SavedCameraView(string Name, float EyeX, float EyeY, float EyeZ, float FocusX, float FocusY, float FocusZ)
    {
        public SavedCameraView(string name, Vector3 eye, Vector3 focus)
            : this(name, eye.X, eye.Y, eye.Z, focus.X, focus.Y, focus.Z)
        {
        }

        public Vector3 EyeOffset() => new(EyeX, EyeY, EyeZ);

        public Vector3 FocusOffset() => new(FocusX, FocusY, FocusZ);

        public bool IsUsable()
        {
            return string.IsNullOrWhiteSpace(Name) == false && IsNear(EyeOffset()) && IsNear(FocusOffset());
        }

        // NaN fails too
        private static bool IsNear(Vector3 offset) => offset.Length() <= World.WorldCamera.OwnViewReach;
    }
}
