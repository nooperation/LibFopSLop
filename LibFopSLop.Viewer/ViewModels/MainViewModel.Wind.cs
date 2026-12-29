using System.Numerics;
using LibFopSLop.Avalonia.Audio;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// <c>audio_update_wind</c> (llvieweraudio.cpp:557-626): the region wind at the agent scaled by AudioLevelWind,
    /// minus the agent's velocity, rotated into the agent frame, drives the wind noise. It fades in over 2 s while
    /// flying (to master x ambient) and out otherwise; targets refresh every LL_WIND_UPDATE_INTERVAL (0.1 s).
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const float WindSoundTransitionSeconds = 2f;
        private const double WindUpdateIntervalSeconds = 0.1;

        private float _maxWindGain;
        private double _lastWindTick = double.NaN;
        private double _nextWindTargets;

        public float MaxWindGain => _maxWindGain;

        private void UpdateWindNoise(AudioLevels levels)
        {
            var now = AudioNow;
            var delta = double.IsNaN(_lastWindTick) ? 0f : (float)(now - _lastWindTick);
            _lastWindTick = now;
            var maxWindVolume = levels.Muted ? 0f : levels.Master * levels.Ambient;
            var volumeDelta = delta / WindSoundTransitionSeconds * maxWindVolume;
            _maxWindGain = IsFlying
                ? MathF.Min(_maxWindGain + volumeDelta, maxWindVolume)
                : MathF.Max(_maxWindGain - volumeDelta, 0f);

            var wind = _audio.Mixer.Wind;
            if (_maxWindGain <= 0f)
            {
                if (wind.TargetGain != 0f)
                {
                    wind.SetTargets(0f, wind.TargetFrequency, wind.TargetPanRight);
                }

                return;
            }

            if (now < _nextWindTargets)
            {
                return;
            }

            _nextWindTargets = now + WindUpdateIntervalSeconds;
            _audio.EnsureOutputOpen();
            var relative = AgentRelativeWind();
            var (gain, frequency, pan) = WindNoise.TargetsFor(relative, _maxWindGain);
            wind.SetTargets(gain, frequency, pan);
        }

        /// <summary>gRelativeWindVec: (wind x AudioLevelWind - agent velocity) in the agent's frame.</summary>
        private Vector3 AgentRelativeWind()
        {
            var client = _session.Client;
            if (client is null)
            {
                return Vector3.Zero;
            }

            Vector3 regionWind = Vector3.Zero;
            Vector3 velocity = Vector3.Zero;
            try
            {
                if (client.Avatar.Location is { } location)
                {
                    regionWind = RenderScene.GetWind().VelocityAt(location.Position);
                }

                velocity = client.Avatar.Motion?.Velocity ?? Vector3.Zero;
            }
            catch (InvalidOperationException)
            {
            }

            var finalWind = regionWind * (float)Math.Clamp(_settings.AudioLevelWind, 0d, 1d) - velocity;
            var rotation = RenderScene.TryGetObject(SelfId, out var self) == true && self is not null && self.Rotation.LengthSquared() > 1e-6f
                ? Quaternion.Normalize(self.Rotation)
                : Quaternion.Identity;
            return Vector3.Transform(finalWind, Quaternion.Conjugate(rotation));
        }
    }
}
