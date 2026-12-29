using System.Numerics;

namespace LibFopSLop.Avalonia.Audio
{
    /// <summary>
    /// The OpenAL source maths the official viewer relies on (llaudioengine_openal.cpp sets only gain, rolloff,
    /// position, velocity and relative mode, so OpenAL's defaults apply): the inverse-distance-clamped model with
    /// reference distance 1 and no maximum, Doppler with speed of sound 343.3 m/s, and a constant-power stereo pan.
    /// Multi-channel buffers are not spatialised or attenuated (OpenAL plays them as direct channels).
    /// </summary>
    public static class AudioSpatial
    {
        public const float SpeedOfSound = 343.3f;

        /// <summary>AL_INVERSE_DISTANCE_CLAMPED with AL_REFERENCE_DISTANCE 1: 1 / (1 + rolloff (d - 1)), d ≥ 1.</summary>
        public static float DistanceGain(float distance, float rolloff)
        {
            var clamped = MathF.Max(distance, 1f);
            return 1f / (1f + rolloff * (clamped - 1f));
        }

        /// <summary>
        /// OpenAL 1.1 Doppler (spec 3.5.2): with SL the source-to-listener unit vector, vls = SL·VL and vss = SL·VS
        /// (each capped at SS/DF); pitch = (SS - DF·vls) / (SS - DF·vss). A source moving toward the listener rises.
        /// </summary>
        public static float DopplerPitch(Vector3 toSource, Vector3 listenerVelocity, Vector3 sourceVelocity, float dopplerFactor)
        {
            var length = toSource.Length();
            if (dopplerFactor <= 0f || length < 1e-4f)
            {
                return 1f;
            }

            var direction = -toSource / length;
            var limit = SpeedOfSound / dopplerFactor;
            var vls = MathF.Min(Vector3.Dot(direction, listenerVelocity), limit);
            var vss = MathF.Min(Vector3.Dot(direction, sourceVelocity), limit);
            var denominator = SpeedOfSound - dopplerFactor * vss;
            if (denominator <= 1e-3f)
            {
                return 4f;
            }

            return Math.Clamp((SpeedOfSound - dopplerFactor * vls) / denominator, 0.25f, 4f);
        }

        /// <summary>Constant-power pan from the source direction projected on the listener's right axis.</summary>
        public static (float Left, float Right) Pan(Vector3 toSource, Vector3 listenerAt, Vector3 listenerUp)
        {
            var length = toSource.Length();
            if (length < 1e-4f)
            {
                return (MathF.Sqrt(0.5f), MathF.Sqrt(0.5f));
            }

            var right = Vector3.Cross(listenerAt, listenerUp);
            var rightLength = right.Length();
            if (rightLength < 1e-6f)
            {
                return (MathF.Sqrt(0.5f), MathF.Sqrt(0.5f));
            }

            var pan = Math.Clamp(Vector3.Dot(toSource / length, right / rightLength), -1f, 1f);
            return (MathF.Sqrt(0.5f * (1f - pan)), MathF.Sqrt(0.5f * (1f + pan)));
        }

        /// <summary><c>LLAudioSource::updatePriority</c> (llaudioengine.cpp:1428-1453).</summary>
        public static float Priority(float gain, float distanceSquared, bool forced, bool muted)
        {
            return forced ? 1f : muted ? 0f : gain / MathF.Max(1f, distanceSquared);
        }
    }
}
