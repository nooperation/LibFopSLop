namespace LibFopSLop.Rlv
{
    public class CameraSettings
    {
        public CameraSettings(float avDistMin, float avDistMax, float fovMin, float fovMax, float zoomMin, float currentFov)
        {
            AvDistMin = avDistMin;
            AvDistMax = avDistMax;
            FovMin = fovMin;
            FovMax = fovMax;
            ZoomMin = zoomMin;
            CurrentFov = currentFov;
        }

        public float AvDistMin { get; }
        public float AvDistMax { get; }
        public float FovMin { get; }
        public float FovMax { get; }
        public float ZoomMin { get; }
        public float CurrentFov { get; }

        /// <summary>The camera's distance from the avatar in metres, for <c>@getcam_avdist</c>; null when unknown.</summary>
        public float? AvatarDistance { get; init; }
    }
}
