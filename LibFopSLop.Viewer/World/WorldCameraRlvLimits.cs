using LibFopSLop.Rlv;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// RLV camera limits for <see cref="WorldCamera.SetRlvLimits"/>: distances in metres from the avatar's head, field
    /// of view in radians; null means no limit. <paramref name="FocusLocked"/> is <c>@setcam_unlock</c>.
    /// </summary>
    public readonly record struct WorldCameraRlvLimits(
        float? DistanceMin,
        float? DistanceMax,
        float? FieldOfViewMin,
        float? FieldOfViewMax,
        bool FocusLocked)
    {
        /// <summary>Distances from the default camera position (<c>@setcam_origindistmin/max</c>).</summary>
        public float? OriginDistanceMin { get; init; }

        public float? OriginDistanceMax { get; init; }

        /// <summary>The view preset's offsets as scripts set them.</summary>
        public RlvCameraOffsets Offsets { get; init; }

        public bool IsEmpty => OriginDistanceMin is null && OriginDistanceMax is null && Offsets.IsEmpty && DistanceMin is null && DistanceMax is null && FieldOfViewMin is null && FieldOfViewMax is null && FocusLocked == false;
    }
}
