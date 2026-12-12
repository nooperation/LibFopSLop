using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>One tractor-beam dot: position in Second Life region space, scale (metres) and alpha.</summary>
    public readonly record struct WorldSelectionBeamDot(Vector3 Position, float Scale, float Alpha);

    /// <summary>
    /// The viewer's selection/grab tractor beam (LLHUDEffectBeam, indra/newview/llhudeffectbeam.cpp):
    /// five glowing dots fly from the source to the target on staggered cycles (BEAM_SPACING 0.075 s per
    /// dot, 0.375 s per flight). Each dot starts at the source and fades out over the last half of its
    /// flight; the scale pulses with |sin| as in LLHUDEffectBeam::render.
    /// </summary>
    public static class WorldSelectionBeam
    {
        public const int DotCount = 5;

        /// <summary>BEAM_SPACING in llhudeffectbeam.cpp:45.</summary>
        public const double SpacingSeconds = 0.075;

        /// <summary>The time one dot takes to fly from source to target (BEAM_SPACING × NUM_POINTS).</summary>
        public const double CycleSeconds = SpacingSeconds * DotCount;

        /// <summary>
        /// Fills <paramref name="dots"/> with one frame of the beam. <paramref name="timeSeconds"/> is the
        /// viewer's shader clock; the dot positions interpolate from <paramref name="source"/> to
        /// <paramref name="target"/> in region space and wrap continuously.
        /// </summary>
        public static void Sample(Vector3 source, Vector3 target, double timeSeconds, Span<WorldSelectionBeamDot> dots)
        {
            if (double.IsFinite(timeSeconds) == false)
            {
                timeSeconds = 0;
            }

            var count = Math.Min(dots.Length, DotCount);
            for (var index = 0; index < count; index++)
            {
                var phase = (timeSeconds / CycleSeconds) - ((double)index / DotCount);
                phase -= Math.Floor(phase);
                var fraction = (float)phase;
                // The official fade interpolator ramps 1 -> 0 across the second half of the flight.
                var fade = fraction < 0.5f ? 1f : Math.Max(0f, (1f - fraction) * 2f);
                // LLHUDEffectBeam::render: scale = 0.025 + |0.05 sin(2π(frac - time))|, times the fade.
                var pulse = 0.025f + MathF.Abs(0.05f * MathF.Sin(2f * MathF.PI * (fraction - (float)timeSeconds)));
                dots[index] = new WorldSelectionBeamDot(
                    Vector3.Lerp(source, target, fraction),
                    pulse * fade,
                    fade);
            }
        }
    }
}
