using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// LLHUDEffectBlob's walk destination parameters (created by LLToolPie::walkToClickedLocation,
    /// lltoolpie.cpp:626-631; rendered by llhudeffectblob.cpp:54-100): a soft dot 5 pixels in radius,
    /// colour (170,210,190), fading linearly to zero over 3 seconds.
    /// </summary>
    public static class WorldNavigateMarker
    {
        public const float DurationSeconds = 3f;
        // startCameraSteering shows the same blob at the steering pick for 2 s (lltoolpie.cpp:2098-2102).
        public const float SteeringDurationSeconds = 2f;
        public const float PixelSize = 5f;
        public static readonly Vector3 Color = new(170f / 255f, 210f / 255f, 190f / 255f);

        /// <summary>clamp_rescale(age, 0, duration, 255, 0): opaque at spawn, transparent at the end.</summary>
        public static float AlphaAt(float ageSeconds, float durationSeconds = DurationSeconds)
        {
            if (float.IsFinite(ageSeconds) == false || float.IsFinite(durationSeconds) == false || durationSeconds <= 0)
            {
                return 0f;
            }

            return Math.Clamp(1f - ageSeconds / durationSeconds, 0f, 1f);
        }

        /// <summary>
        /// Half the quad's world-space extent: LLViewerCamera::getPixelVectors derives metres per pixel
        /// from the half view height at the dot's depth, and the blob is PixelSize pixels in radius.
        /// </summary>
        public static float HalfExtentMeters(float depthMeters, int viewportHeightPixels, float fieldOfViewRadians)
        {
            if (float.IsFinite(depthMeters) == false || depthMeters <= 0 || viewportHeightPixels <= 0)
            {
                return 0f;
            }

            return PixelSize * 2f * MathF.Tan(fieldOfViewRadians / 2f) * depthMeters / viewportHeightPixels;
        }
    }
}
