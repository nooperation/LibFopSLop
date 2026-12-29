using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>One simulator motion sample, with ages measured when the caller read it.</summary>
    public readonly record struct WorldMotionSample(
        ulong RegionHandle,
        Vector3 Position,
        Vector3 Velocity,
        Vector3 Acceleration,
        float TimeDilation,
        double SinceUpdateSeconds,
        double SincePacketSeconds,
        long Version);

    /// <summary>
    /// Presents the local avatar between sparse simulator updates the way the viewer does: the object is dead-reckoned
    /// every frame from the last velocity and acceleration (LLViewerObject::interpolateLinearMotion), then its drawable
    /// eases toward that target with the 0.06 s object damping constant (LLDrawable::updateXform). The simulator stops
    /// sending terse updates while the avatar keeps to the predicted path, so without this the body and camera only
    /// advance when a packet happens to arrive.
    /// </summary>
    public sealed class WorldSelfAvatarMotion
    {
        // llviewerobject.cpp: PHYSICS_TIMESTEP and the interpolation limits behind sPhaseOutUpdateInterpolationTime,
        // sMaxUpdateInterpolationTime and sMaxRegionCrossingInterpolationTime.
        private const float PhysicsTimestep = 1f / 45f;
        private const double PhaseOutSeconds = 2.0;
        private const double MaximumInterpolationSeconds = 3.0;
        private const double MaximumRegionCrossingSeconds = 1.0;
        private const float RegionWidth = 256f;

        // lldrawable.cpp: OBJECT_DAMPING_TIME_CONSTANT and the MIN/MAX_INTERPOLATE_DISTANCE_SQUARED window.
        private const float DampingHalfLifeSeconds = 0.06f;
        private const float MinimumInterpolateDistanceSquared = 0.001f * 0.001f;
        private const float MaximumInterpolateDistanceSquared = 10f * 10f;

        private long _version = -1;
        private ulong _region;
        private Vector3 _samplePosition;
        private Vector3 _position;
        private Vector3 _velocity;
        private Vector3 _acceleration;
        private float _timeDilation = 1f;
        private double _lastInterpolationSinceUpdate;
        private double _regionCrossingSeconds;
        private Vector3 _presented;
        private bool _hasPresented;

        /// <summary>The dead-reckoned object position before drawable damping.</summary>
        public Vector3 PredictedPosition => _position;

        /// <summary>The damped position the avatar and camera are drawn at.</summary>
        public Vector3 PresentedPosition => _presented;

        public bool HasPosition => _hasPresented;

        public void Reset()
        {
            _version = -1;
            _hasPresented = false;
            _regionCrossingSeconds = 0;
        }

        /// <summary>
        /// Advances one rendered frame. <paramref name="frameSeconds"/> is the wall time since the previous call;
        /// <paramref name="minimumHeight"/> returns the lowest allowed avatar root z at a region x/y, or null when unknown.
        /// </summary>
        public Vector3 Advance(WorldMotionSample sample, double frameSeconds, float cameraDistance, Func<float, float, float?>? minimumHeight = null)
        {
            frameSeconds = Math.Max(0, frameSeconds);
            var interpolationSeconds = frameSeconds;
            var regionChanged = sample.RegionHandle != _region;
            // A sample whose base moved without a new update is a re-based frame: a region crossing shifts the whole
            // scene by 256 m (WorldScene.TranslateAll) while a resting avatar's last update timestamp stays the same.
            // Keying only on the version kept extrapolating from the old frame, so neighbours that had not moved since
            // the crossing were drawn a region away (AV1).
            if (sample.Version != _version || regionChanged == true || sample.Position != _samplePosition)
            {
                _version = sample.Version;
                _region = sample.RegionHandle;
                _samplePosition = sample.Position;
                _position = sample.Position;
                _velocity = sample.Velocity;
                _acceleration = sample.Acceleration;
                _timeDilation = Math.Clamp(sample.TimeDilation, 0f, 1f);
                _regionCrossingSeconds = 0;
                _lastInterpolationSinceUpdate = 0;

                // The viewer integrates from when the update was applied, so catch up the time it waited for this frame.
                interpolationSeconds = Math.Max(0, sample.SinceUpdateSeconds);
            }

            Interpolate(sample, interpolationSeconds, minimumHeight);
            _lastInterpolationSinceUpdate = Math.Max(0, sample.SinceUpdateSeconds);
            Damp(frameSeconds, cameraDistance, regionChanged);
            return _presented;
        }

        private void Interpolate(WorldMotionSample sample, double frameSeconds, Func<float, float, float?>? minimumHeight)
        {
            var dt = (float)(frameSeconds * _timeDilation);
            if (sample.SinceUpdateSeconds <= 0 || dt <= 0 || (_velocity == Vector3.Zero && _acceleration == Vector3.Zero))
            {
                return;
            }

            var step = (_velocity + 0.5f * (dt - PhysicsTimestep) * _acceleration) * dt;
            var velocityStep = _acceleration * dt;
            if (sample.SinceUpdateSeconds > PhaseOutSeconds && sample.SincePacketSeconds > PhaseOutSeconds)
            {
                // The simulator only goes quiet on a predicted path while the circuit is alive; a silent circuit means lag,
                // so fade the prediction out between two and three seconds instead of flying off.
                double phaseOut;
                if (sample.SinceUpdateSeconds > MaximumInterpolationSeconds)
                {
                    phaseOut = 0;
                }
                else if (_lastInterpolationSinceUpdate > PhaseOutSeconds)
                {
                    phaseOut = (MaximumInterpolationSeconds - sample.SinceUpdateSeconds) / (MaximumInterpolationSeconds - _lastInterpolationSinceUpdate);
                }
                else
                {
                    phaseOut = (MaximumInterpolationSeconds - sample.SinceUpdateSeconds) / (MaximumInterpolationSeconds - PhaseOutSeconds);
                }

                var scale = (float)Math.Clamp(phaseOut, 0, 1);
                step *= scale;
                velocityStep *= scale;
            }

            var position = _position + step;
            var velocity = _velocity + velocityStep;
            if (minimumHeight?.Invoke(position.X, position.Y) is { } floor && position.Z < floor)
            {
                position.Z = floor;
            }

            if (position.X < 0 || position.Y < 0 || position.X > RegionWidth || position.Y > RegionWidth)
            {
                // Only the agent region is known here, so a predicted crossing keeps going for the viewer's one second
                // and then waits for the simulator to report the hand-off.
                _regionCrossingSeconds += frameSeconds;
                if (_regionCrossingSeconds > MaximumRegionCrossingSeconds)
                {
                    velocity = Vector3.Zero;
                    _acceleration = Vector3.Zero;
                    _regionCrossingSeconds = 0;
                }
            }
            else
            {
                _regionCrossingSeconds = 0;
            }

            _position = position;
            _velocity = velocity;
        }

        private void Damp(double frameSeconds, float cameraDistance, bool snap)
        {
            if (_hasPresented == false || snap == true)
            {
                _presented = _position;
                _hasPresented = true;
                return;
            }

            var interpolant = Math.Clamp(1f - MathF.Pow(2f, -(float)frameSeconds / DampingHalfLifeSeconds), 0f, 1f);
            var next = Vector3.Lerp(_presented, _position, interpolant);
            var remaining = Vector3.DistanceSquared(next, _position);
            var distance = MathF.Max(cameraDistance, 0f);
            _presented = remaining >= MinimumInterpolateDistanceSquared * distance * distance && remaining <= MaximumInterpolateDistanceSquared
                ? next
                : _position;
        }
    }
}
