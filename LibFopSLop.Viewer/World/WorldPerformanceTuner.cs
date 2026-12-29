namespace LibFopSLop.Avalonia.World
{
    /// <summary>TuningFPSStrategy (llperfstats.h:58-60).</summary>
    public enum WorldTuningStrategy
    {
        AvatarsOnly = 0,
        SceneAndAvatars = 1,
        SceneOnly = 2,
    }

    /// <summary>One frame's input to <see cref="WorldPerformanceTuner.Update"/>.</summary>
    /// <param name="FrameMilliseconds">Interval since the previous presented frame.</param>
    /// <param name="Slept">The viewer was throttled (window in the background) this frame.</param>
    /// <param name="AvatarTotalMilliseconds">Summed render time of the avatars drawn at full detail.</param>
    /// <param name="AvatarMaxMilliseconds">Largest render time among them.</param>
    /// <param name="DrawDistance">The draw distance in effect, metres.</param>
    /// <param name="TunedAvatars">Avatars currently demoted by the render-time cap.</param>
    /// <param name="NearbyAvatars">Avatars within <see cref="WorldPerformanceTuner.ImpostorDistance"/> of the camera.</param>
    /// <param name="DisplayRateFps">Highest reachable rate (frame cap or display rate), like vsync_max_fps.</param>
    public readonly record struct WorldTunerFrame(
        double FrameMilliseconds,
        bool Slept,
        double AvatarTotalMilliseconds,
        double AvatarMaxMilliseconds,
        float DrawDistance,
        int TunedAvatars,
        int NearbyAvatars,
        int DisplayRateFps);

    /// <summary>What one <see cref="WorldPerformanceTuner.Update"/> changed.</summary>
    public readonly record struct WorldTunerChanges(float? DrawDistance, bool ArtCapChanged, bool Disabled, int? NonImpostors)
    {
        public bool Any => DrawDistance is not null || ArtCapChanged || Disabled || NonImpostors is not null;
    }

    /// <summary>
    /// FPS auto-tune, a port of <c>LLPerfStats::StatsRecorder::updateAvatarParams</c> (llperfstats.cpp:329-530) with
    /// the constants of llperfstats.h:50-57. Below the target frame rate it first steps the draw distance down 10 m
    /// at a time (scene strategies) and then lowers the per-avatar render-time cap so the slowest avatars become
    /// impostors; above the target it raises the cap and draw distance again and switches itself off once stable
    /// unless locked. Allocation-free; run it on the render thread once per presented frame while enabled.
    /// </summary>
    public sealed class WorldPerformanceTuner
    {
        public const long ArtUnlimitedNanoseconds = 50_000_000;
        public const long ArtMinimumNanoseconds = 100_000;
        public const long ArtMinimumAdjustUpNanoseconds = 5_000;
        public const long ArtMinimumAdjustDownNanoseconds = 10_000;
        public const int SmoothingPeriods = 50;
        public const float DrawDistanceStep = 10f;

        /// <summary>NON_IMPOSTORS_MAX_SLIDER (llvoavatar.h): counts at or above it mean "no limit".</summary>
        public const int NonImpostorsMaximum = 66;

        private readonly double[] _frameHistory = new double[SmoothingPeriods];
        private readonly double[] _sortScratch = new double[SmoothingPeriods];
        private int _frameHistoryCount;
        private int _frameHistoryNext;
        private double _smoothedFrameMilliseconds;
        private long _frame;
        private long _lastGlobalPrefChange;
        private long _lastSleptFrame;
        private bool _belowTarget;
        private bool _enabled;

        /// <summary>AutoTuneFPS.</summary>
        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (value && _enabled == false && ArtCapNanoseconds == 0)
                {
                    // handleAutoTuneFPSChanged (llviewercontrol.cpp:750) means to start an unlimited cap from
                    // "max" so the first step lands just under the slowest avatar. Its setting write mixes ns
                    // and us and leaves the cap unlimited, which makes the first step jump to the 0.1 ms
                    // floor; the intended value is used here.
                    ArtCapNanoseconds = ArtUnlimitedNanoseconds - 1_000;
                }

                _enabled = value;
            }
        }

        /// <summary>TargetFPS (default 15).</summary>
        public int TargetFps { get; set; } = 15;

        /// <summary>TuningFPSStrategy (default scene and avatars).</summary>
        public WorldTuningStrategy Strategy { get; set; } = WorldTuningStrategy.SceneAndAvatars;

        /// <summary>AutoTuneLock: keep tuning after the target is reached.</summary>
        public bool Locked { get; set; }

        /// <summary>AutoTuneRenderFarClipMin (32).</summary>
        public float MinimumDrawDistance { get; set; } = 32f;

        /// <summary>AutoTuneRenderFarClipTarget (256).</summary>
        public float TargetDrawDistance { get; set; } = 256f;

        /// <summary>AutoTuneImpostorByDistEnabled (default off).</summary>
        public bool ImpostorByDistance { get; set; }

        /// <summary>AutoTuneImpostorFarAwayDistance (64 m).</summary>
        public float ImpostorDistance { get; set; } = 64f;

        /// <summary>renderAvatarMaxART_ns: avatars at or above this render time are impostors; 0 is unlimited.</summary>
        public long ArtCapNanoseconds { get; set; }

        /// <summary>The non-impostor count set by impostor-by-distance; 0 is no limit.</summary>
        public int NonImpostors { get; private set; }

        /// <summary>Median of the last 50 smoothed frame times (getMeanTotalFrameTime).</summary>
        public double MeanFrameMilliseconds { get; private set; }

        /// <summary>The exponentially smoothed frame time the decisions use (RENDER_FRAME averaged over 50 periods).</summary>
        public double SmoothedFrameMilliseconds => _smoothedFrameMilliseconds;

        public bool BelowTarget => _belowTarget;

        /// <summary>Frames until the next scene-setting change may happen (diagnostics).</summary>
        public long FramesSinceLastChange => _frame - _lastGlobalPrefChange;

        /// <summary>Restarts the settle wait, as after a teleport (autoTuneTimeout).</summary>
        public void Timeout() => _lastSleptFrame = Math.Max(1, _frame);

        /// <summary>True when an avatar with this render time is over the cap (updateTooSlow's exceeds_max_ART).</summary>
        public static bool ExceedsCap(double renderMilliseconds, long capNanoseconds) =>
            capNanoseconds > 0 && renderMilliseconds * 1_000_000.0 >= capNanoseconds;

        public WorldTunerChanges Update(in WorldTunerFrame input)
        {
            _frame++;
            if (_enabled == false)
            {
                return default;
            }

            // Smoothing: RENDER_FRAME is averaged over SMOOTHING_PERIODS (llperfstats.cpp:198-203); a slept
            // frame keeps the previous average.
            if (input.Slept)
            {
                _lastSleptFrame = _frame;
                return default;
            }

            _smoothedFrameMilliseconds = _smoothedFrameMilliseconds <= 0
                ? input.FrameMilliseconds
                : _smoothedFrameMilliseconds + ((input.FrameMilliseconds - _smoothedFrameMilliseconds) / SmoothingPeriods);
            var targetFps = Math.Max(1, input.DisplayRateFps > 0 ? Math.Min(input.DisplayRateFps, TargetFps) : TargetFps);
            if (_lastSleptFrame != 0)
            {
                // Wait a short time after the viewer regains focus.
                if (_frame - _lastSleptFrame > targetFps * 5)
                {
                    _lastSleptFrame = 0;
                }
                else
                {
                    return default;
                }
            }

            var frameMilliseconds = _smoothedFrameMilliseconds;
            UpdateMeanFrameTime(frameMilliseconds);
            int? nonImpostors = null;
            if (ImpostorByDistance)
            {
                var count = input.NearbyAvatars < NonImpostorsMaximum ? input.NearbyAvatars : 0;
                if (count != NonImpostors)
                {
                    NonImpostors = count;
                    nonImpostors = count;
                }
            }

            var targetFrameMilliseconds = 1000.0 / targetFps;
            var inferredFps = (int)(1000.0 / Math.Max(frameMilliseconds, 1.0));
            var changeFrequency = Math.Max(inferredFps, 50);
            var buffer = targetFrameMilliseconds * 0.1;
            // The restore test below adds the cap to the frame time; an untouched "unlimited" seed counts as 0 there,
            // as the official's own unlimited cap (0) does, or reaching the target by draw distance alone would never
            // switch tuning off.
            var capMilliseconds = ArtCapNanoseconds >= ArtUnlimitedNanoseconds - 1_000 ? 0 : ArtCapNanoseconds / 1_000_000.0;
            if (targetFrameMilliseconds + buffer <= frameMilliseconds)
            {
                if (targetFrameMilliseconds - buffer >= MeanFrameMilliseconds)
                {
                    _belowTarget = false;
                    _lastGlobalPrefChange = _frame;
                    return new WorldTunerChanges(null, false, false, nonImpostors);
                }

                if (_belowTarget == false)
                {
                    // First frame under: hold fire for a little hysteresis.
                    _belowTarget = true;
                    _lastGlobalPrefChange = _frame;
                }

                var nonAvatarMilliseconds = Math.Max(0, frameMilliseconds - input.AvatarTotalMilliseconds);
                double targetAvatarMilliseconds;
                if (targetFrameMilliseconds < nonAvatarMilliseconds)
                {
                    // Avatar adjustment alone cannot reach the target.
                    if (_frame - _lastGlobalPrefChange <= changeFrequency)
                    {
                        return new WorldTunerChanges(null, false, false, nonImpostors);
                    }

                    if (Strategy != WorldTuningStrategy.AvatarsOnly)
                    {
                        var drawDistance = input.DrawDistance - DrawDistanceStep > MinimumDrawDistance
                            ? input.DrawDistance - DrawDistanceStep
                            : MinimumDrawDistance;
                        if (drawDistance != input.DrawDistance)
                        {
                            _lastGlobalPrefChange = _frame;
                            return new WorldTunerChanges(drawDistance, false, false, nonImpostors);
                        }
                    }

                    // No scenery left to tune: aggressive avatar tuning.
                    targetAvatarMilliseconds = 0;
                }
                else
                {
                    targetAvatarMilliseconds = targetFrameMilliseconds - nonAvatarMilliseconds;
                }

                if (targetAvatarMilliseconds < input.AvatarTotalMilliseconds && Strategy != WorldTuningStrategy.SceneOnly)
                {
                    // The slowest avatar this frame may be above the cap (new arrivals, jitter): never step up here.
                    var limit = (long)(input.AvatarMaxMilliseconds * 1_000_000.0);
                    if (limit > ArtCapNanoseconds)
                    {
                        limit = ArtCapNanoseconds;
                    }

                    if (limit > ArtMinimumAdjustDownNanoseconds)
                    {
                        limit -= ArtMinimumAdjustDownNanoseconds;
                    }

                    // Bounce at the bottom rather than reach "no limit".
                    limit = Math.Max(limit, ArtMinimumNanoseconds);
                    if (limit != ArtCapNanoseconds)
                    {
                        ArtCapNanoseconds = limit;
                        return new WorldTunerChanges(null, true, false, nonImpostors);
                    }
                }

                return new WorldTunerChanges(null, false, false, nonImpostors);
            }

            if (targetFrameMilliseconds > frameMilliseconds + capMilliseconds
                || (targetFps == input.DisplayRateFps && targetFrameMilliseconds > MeanFrameMilliseconds))
            {
                if (_belowTarget)
                {
                    // Reached the target: force a pause.
                    _lastGlobalPrefChange = _frame;
                    _belowTarget = false;
                }

                // Above the target, slow down further.
                if (_frame - _lastGlobalPrefChange > changeFrequency * 3L)
                {
                    var disabled = false;
                    if (Locked == false)
                    {
                        // Reached the target and stayed long enough to be stable.
                        _enabled = false;
                        disabled = true;
                    }

                    if (ArtCapNanoseconds > 0 && input.TunedAvatars > 0 && Strategy != WorldTuningStrategy.SceneOnly)
                    {
                        // Spare time: shift up a little in the hope of restoring an avatar.
                        ArtCapNanoseconds += input.TunedAvatars > 2 ? ArtMinimumAdjustUpNanoseconds : ArtMinimumAdjustUpNanoseconds * 2;
                        return new WorldTunerChanges(null, true, disabled, nonImpostors);
                    }

                    if (Strategy != WorldTuningStrategy.AvatarsOnly && input.DrawDistance < TargetDrawDistance)
                    {
                        _lastGlobalPrefChange = _frame;
                        return new WorldTunerChanges(Math.Min(input.DrawDistance + DrawDistanceStep, TargetDrawDistance), false, disabled, nonImpostors);
                    }

                    return new WorldTunerChanges(null, false, disabled, nonImpostors);
                }
            }

            return new WorldTunerChanges(null, false, false, nonImpostors);
        }

        /// <summary>updateMeanFrameTime: median of the last <see cref="SmoothingPeriods"/> frame times.</summary>
        private void UpdateMeanFrameTime(double frameMilliseconds)
        {
            _frameHistory[_frameHistoryNext] = frameMilliseconds;
            _frameHistoryNext = (_frameHistoryNext + 1) % SmoothingPeriods;
            _frameHistoryCount = Math.Min(_frameHistoryCount + 1, SmoothingPeriods);
            var count = _frameHistoryCount;
            Array.Copy(_frameHistory, _sortScratch, count);
            Array.Sort(_sortScratch, 0, count);
            MeanFrameMilliseconds = count % 2 == 0
                ? (_sortScratch[(count / 2) - 1] + _sortScratch[count / 2]) / 2
                : _sortScratch[count / 2];
        }
    }
}
