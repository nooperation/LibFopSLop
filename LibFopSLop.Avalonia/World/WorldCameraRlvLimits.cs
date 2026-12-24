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
        public bool IsEmpty => DistanceMin is null && DistanceMax is null && FieldOfViewMin is null && FieldOfViewMax is null && FocusLocked == false;
    }
}
