using System;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Which signal drove the last dynamic-resolution decision.</summary>
    public enum DynamicResolutionMode
    {
        /// <summary>No decision yet (just enabled or reset).</summary>
        Idle,

        /// <summary>Smoothed GPU frame time from timer queries.</summary>
        Gpu,

        /// <summary>CPU render-stage heuristic: timer queries unsupported, disjoint, stale or disabled.</summary>
        Cpu,
    }

    /// <summary>
    /// One frame of input for <see cref="DynamicResolutionController"/>. Timer-query results arrive a few
    /// frames late, so <see cref="GpuFrameMilliseconds"/> is null on frames without a fresh result.
    /// </summary>
    /// <param name="TimeSeconds">Monotonic time of this frame.</param>
    /// <param name="TargetFrameMilliseconds">Frame budget before headroom, e.g. 16.67 at 60 Hz.</param>
    /// <param name="GpuTimingAvailable">False when timer queries are unsupported or switched off; forces the CPU path.</param>
    /// <param name="GpuFrameMilliseconds">A fresh, non-disjoint GPU frame time, or null.</param>
    /// <param name="CpuRenderMilliseconds">Wall time of the previous render callback.</param>
    /// <param name="CpuStageMilliseconds">Sum of the previous frame's CPU render-stage timings.</param>
    /// <param name="FrameIntervalMilliseconds">Time since the previous frame started.</param>
    public readonly record struct DynamicResolutionSample(
        double TimeSeconds,
        double TargetFrameMilliseconds,
        bool GpuTimingAvailable,
        double? GpuFrameMilliseconds,
        double CpuRenderMilliseconds,
        double CpuStageMilliseconds,
        double FrameIntervalMilliseconds);

    /// <summary>
    /// Picks the scene render scale. With GPU timing it targets <c>TargetFrameMilliseconds * Headroom</c> using an
    /// EMA of the GPU frame time and a fragment-bound cost model (GPU time proportional to scale squared). Decreases
    /// are limited to <see cref="MaximumStep"/> per <see cref="DecreaseIntervalSeconds"/>; increases are one step at a
    /// time, only after the predicted cost at the higher level has stayed under <c>budget * IncreaseMargin</c> for
    /// <see cref="IncreaseIntervalSeconds"/>, which gives a dead band so a level cannot flip-flop. When the frame is
    /// CPU-bound (CPU render over budget while the GPU is well below it) the scale is never reduced, since fewer pixels
    /// would cost quality without raising the frame rate. Without fresh GPU samples it falls back to the original CPU
    /// stage heuristic. Scales are quantized to <see cref="ScaleQuantum"/> so the scene target only reallocates on a
    /// level change. Pure and single-threaded: the render thread owns it.
    /// </summary>
    public sealed class DynamicResolutionController
    {
        private double _lastChangeSeconds = double.NegativeInfinity;
        private double _lastCpuDecisionSeconds = double.NegativeInfinity;
        private double _lastGpuSampleSeconds = double.NegativeInfinity;
        private double _firstUpdateSeconds = double.NegativeInfinity;
        private double _increaseEligibleSinceSeconds = double.NaN;
        private int _samplesToSkip;
        private double _scale = double.NaN;
        private double _targetScale = double.NaN;

        public double MinimumScale { get; init; } = 0.5;
        public double MaximumScale { get; init; } = 1.0;

        /// <summary>Fraction of the frame budget the GPU may use (leaves room for compositor and noise).</summary>
        public double Headroom { get; init; } = 0.85;

        /// <summary>Scale levels: every applied scale is MaximumScale - n * ScaleQuantum.</summary>
        public double ScaleQuantum { get; init; } = 0.05;

        /// <summary>Largest change per decision.</summary>
        public double MaximumStep { get; init; } = 0.05;
        public double DecreaseIntervalSeconds { get; init; } = 0.25;
        public double IncreaseIntervalSeconds { get; init; } = 1.0;

        /// <summary>Predicted GPU time at the next level up must stay below budget times this.</summary>
        public double IncreaseMargin { get; init; } = 0.9;

        /// <summary>EMA weight of a new GPU sample.</summary>
        public double GpuSmoothing { get; init; } = 0.15;

        /// <summary>EMA weight of the CPU render and stage samples.</summary>
        public double CpuSmoothing { get; init; } = 0.1;

        /// <summary>CPU-bound when the GPU time is below CPU render time times this (and CPU is over budget).</summary>
        public double CpuBoundRatio { get; init; } = 0.8;

        /// <summary>GPU samples needed after enabling before the GPU path makes decisions.</summary>
        public int WarmupSamples { get; init; } = 8;

        /// <summary>Results still in flight from before a scale change (queries are read 2–3 frames late).</summary>
        public int LatencySamples { get; init; } = 3;

        /// <summary>Without a GPU sample for this long the controller uses the CPU heuristic.</summary>
        public double GpuStaleSeconds { get; init; } = 1.0;

        /// <summary>Cadence of the CPU fallback heuristic.</summary>
        public double CpuIntervalSeconds { get; init; } = 1.0;

        /// <summary>The applied scale; starts at <see cref="MaximumScale"/> (NaN backing so init-only bounds apply).</summary>
        public double Scale
        {
            get => double.IsNaN(_scale) == true ? MaximumScale : _scale;
            private set => _scale = value;
        }

        /// <summary>Where the controller is heading (the quantized ideal level); differs from Scale while rate-limited.</summary>
        public double TargetScale
        {
            get => double.IsNaN(_targetScale) == true ? Scale : _targetScale;
            private set => _targetScale = value;
        }

        public double SmoothedGpuMilliseconds { get; private set; }
        public double SmoothedCpuMilliseconds { get; private set; }
        public double SmoothedStageMilliseconds { get; private set; }
        public double SmoothedFrameMilliseconds { get; private set; }
        public double BudgetMilliseconds { get; private set; }
        public DynamicResolutionMode Mode { get; private set; }
        public string Reason { get; private set; } = "idle";
        public long Adjustments { get; private set; }
        public long GpuSamples { get; private set; }
        public long RejectedGpuSamples { get; private set; }

        public void Reset()
        {
            _scale = double.NaN;
            _targetScale = double.NaN;
            SmoothedGpuMilliseconds = 0;
            SmoothedCpuMilliseconds = 0;
            SmoothedStageMilliseconds = 0;
            SmoothedFrameMilliseconds = 0;
            BudgetMilliseconds = 0;
            Mode = DynamicResolutionMode.Idle;
            Reason = "idle";
            GpuSamples = 0;
            RejectedGpuSamples = 0;
            _lastChangeSeconds = double.NegativeInfinity;
            _lastCpuDecisionSeconds = double.NegativeInfinity;
            _lastGpuSampleSeconds = double.NegativeInfinity;
            _firstUpdateSeconds = double.NegativeInfinity;
            _increaseEligibleSinceSeconds = double.NaN;
            _samplesToSkip = 0;
        }

        /// <summary>Feeds one frame. Returns true when <see cref="Scale"/> changed.</summary>
        public bool Update(in DynamicResolutionSample sample)
        {
            var now = sample.TimeSeconds;
            var target = sample.TargetFrameMilliseconds > 0 ? sample.TargetFrameMilliseconds : 1000.0 / 60.0;
            BudgetMilliseconds = target * Headroom;
            SmoothedCpuMilliseconds = Smooth(SmoothedCpuMilliseconds, sample.CpuRenderMilliseconds, CpuSmoothing);
            SmoothedStageMilliseconds = Smooth(SmoothedStageMilliseconds, sample.CpuStageMilliseconds, CpuSmoothing);
            SmoothedFrameMilliseconds = Smooth(SmoothedFrameMilliseconds, sample.FrameIntervalMilliseconds, CpuSmoothing);
            if (double.IsNegativeInfinity(_firstUpdateSeconds) == true)
            {
                _firstUpdateSeconds = now;
            }

            if (sample.GpuTimingAvailable == true)
            {
                AddGpuSample(now, sample.GpuFrameMilliseconds);
            }

            // Until the first result arrives, the enable time stands in for the last sample so the first few
            // in-flight frames count as warm-up rather than a stale (fallback) source.
            var lastGpuEvidence = Math.Max(_lastGpuSampleSeconds, _firstUpdateSeconds);
            var gpuFresh = sample.GpuTimingAvailable == true && now - lastGpuEvidence <= GpuStaleSeconds;
            if (gpuFresh == false)
            {
                return UpdateCpu(now, target);
            }

            if (GpuSamples < WarmupSamples)
            {
                Mode = DynamicResolutionMode.Gpu;
                Reason = "warming-up";
                TargetScale = Scale;
                return false;
            }

            return UpdateGpu(now);
        }

        /// <summary>Snaps a scale down to the level grid within the configured bounds.</summary>
        public double Quantize(double scale)
        {
            var clamped = Math.Clamp(scale, MinimumScale, MaximumScale);
            if (ScaleQuantum <= 0)
            {
                return clamped;
            }

            // Round toward the lower level; the epsilon keeps exact grid values (after float error) in place.
            var levels = Math.Max(0, Math.Ceiling(((MaximumScale - clamped) / ScaleQuantum) - 1e-6));
            return Math.Clamp(Math.Round(MaximumScale - (levels * ScaleQuantum), 4), MinimumScale, MaximumScale);
        }

        /// <summary>
        /// CPU-fallback lowering rule (the original heuristic). The frame interval alone is not evidence: the
        /// compositor can lock at 2x the display period while the callback is only 2–3 ms, so lower only when the
        /// stage cost is over target, or a long interval is paired with a substantial stage cost.
        /// </summary>
        public static bool ShouldLowerCpu(
            double scale,
            double stageMilliseconds,
            double frameMilliseconds,
            double targetMilliseconds,
            double minimumScale = 0.5)
        {
            if (scale <= minimumScale)
            {
                return false;
            }

            return stageMilliseconds > targetMilliseconds
                || (frameMilliseconds > targetMilliseconds * 1.5
                    && stageMilliseconds > targetMilliseconds * 0.75);
        }

        /// <summary>CPU-fallback raising rule: only when the measured render cost is comfortably low.</summary>
        public static bool ShouldRaiseCpu(
            double scale,
            double stageMilliseconds,
            double targetMilliseconds,
            double maximumScale = 1.0)
        {
            return scale < maximumScale && stageMilliseconds < targetMilliseconds * 0.6;
        }

        private void AddGpuSample(double now, double? milliseconds)
        {
            if (milliseconds is not { } value || double.IsFinite(value) == false || value <= 0)
            {
                return;
            }

            _lastGpuSampleSeconds = now;
            if (_samplesToSkip > 0)
            {
                // Measured at the previous scale; the estimate was already rescaled at the change.
                _samplesToSkip--;
                RejectedGpuSamples++;
                return;
            }

            GpuSamples++;
            if (SmoothedGpuMilliseconds <= 0)
            {
                SmoothedGpuMilliseconds = value;
                return;
            }

            // Clip single-frame spikes (upload bursts, driver hiccups) so one bad sample cannot trigger a drop;
            // a sustained rise still gets through within a few frames.
            var clipped = Math.Min(value, (SmoothedGpuMilliseconds * 2.0) + 2.0);
            SmoothedGpuMilliseconds += GpuSmoothing * (clipped - SmoothedGpuMilliseconds);
        }

        private bool UpdateGpu(double now)
        {
            Mode = DynamicResolutionMode.Gpu;
            var gpu = SmoothedGpuMilliseconds;
            var budget = BudgetMilliseconds;
            var desired = Scale * Math.Sqrt(budget / Math.Max(gpu, 0.01));
            TargetScale = Quantize(desired);
            var cpuBound = SmoothedCpuMilliseconds > budget && gpu < SmoothedCpuMilliseconds * CpuBoundRatio;

            if (gpu > budget && Scale <= MinimumScale)
            {
                _increaseEligibleSinceSeconds = double.NaN;
                Reason = "minimum-scale";
                TargetScale = Scale;
                return false;
            }

            if (gpu > budget && TargetScale < Scale)
            {
                _increaseEligibleSinceSeconds = double.NaN;
                if (cpuBound == true)
                {
                    Reason = "cpu-bound";
                    TargetScale = Scale;
                    return false;
                }

                if (now - _lastChangeSeconds < DecreaseIntervalSeconds)
                {
                    Reason = "rate-limited";
                    return false;
                }

                var next = Quantize(Math.Max(TargetScale, Scale - MaximumStep));
                Reason = "gpu-over-budget";
                return Apply(now, next);
            }

            var up = Quantize(Math.Min(MaximumScale, Scale + MaximumStep + 1e-6));
            if (up <= Scale)
            {
                _increaseEligibleSinceSeconds = double.NaN;
                Reason = Scale >= MaximumScale ? "full-resolution" : "on-budget";
                TargetScale = Scale;
                return false;
            }

            var ratio = up / Scale;
            var predicted = gpu * ratio * ratio;
            if (predicted >= budget * IncreaseMargin)
            {
                _increaseEligibleSinceSeconds = double.NaN;
                Reason = cpuBound == true ? "cpu-bound" : "on-budget";
                TargetScale = Scale;
                return false;
            }

            if (double.IsNaN(_increaseEligibleSinceSeconds) == true)
            {
                _increaseEligibleSinceSeconds = now;
            }

            if (now - _increaseEligibleSinceSeconds < IncreaseIntervalSeconds
                || now - _lastChangeSeconds < IncreaseIntervalSeconds)
            {
                Reason = "gpu-headroom-waiting";
                return false;
            }

            Reason = "gpu-headroom";
            _increaseEligibleSinceSeconds = double.NaN;
            return Apply(now, up);
        }

        private bool UpdateCpu(double now, double target)
        {
            Mode = DynamicResolutionMode.Cpu;
            _increaseEligibleSinceSeconds = double.NaN;
            if (double.IsNegativeInfinity(_lastCpuDecisionSeconds) == true)
            {
                // First CPU-path frame: let the smoothed stage cost accumulate for one interval first.
                _lastCpuDecisionSeconds = now;
                Reason = "cpu-heuristic-warming-up";
                return false;
            }

            if (now - _lastCpuDecisionSeconds < CpuIntervalSeconds)
            {
                return false;
            }

            _lastCpuDecisionSeconds = now;
            if (ShouldLowerCpu(Scale, SmoothedStageMilliseconds, SmoothedFrameMilliseconds, target, MinimumScale))
            {
                Reason = "cpu-heuristic-lower";
                TargetScale = Quantize(Scale - 0.1);
                return Apply(now, TargetScale);
            }

            if (ShouldRaiseCpu(Scale, SmoothedStageMilliseconds, target, MaximumScale))
            {
                Reason = "cpu-heuristic-raise";
                TargetScale = Quantize(Math.Min(MaximumScale, Scale + 0.05 + 1e-6));
                return Apply(now, TargetScale);
            }

            Reason = "cpu-heuristic-hold";
            TargetScale = Scale;
            return false;
        }

        /// <summary>Goes straight down to a scale that is known to be needed. Never up.</summary>
        public bool DropTo(double now, double scale)
        {
            var next = Quantize(scale);
            return next < Scale && Apply(now, next);
        }

        private bool Apply(double now, double next)
        {
            if (Math.Abs(next - Scale) < 1e-6)
            {
                return false;
            }

            if (SmoothedGpuMilliseconds > 0)
            {
                // Expected cost at the new level under the fragment-bound model; real samples correct it.
                var ratio = next / Scale;
                SmoothedGpuMilliseconds *= ratio * ratio;
            }

            Scale = next;
            _lastChangeSeconds = now;
            _samplesToSkip = LatencySamples;
            Adjustments++;
            return true;
        }

        private static double Smooth(double current, double sample, double weight)
        {
            if (double.IsFinite(sample) == false || sample < 0)
            {
                return current;
            }

            return current <= 0 ? sample : current + (weight * (sample - current));
        }
    }
}
