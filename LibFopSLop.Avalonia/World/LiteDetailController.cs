using System;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// One frame of input for <see cref="LiteDetailController"/>, taken from the dynamic resolution controller.
    /// </summary>
    /// <param name="TimeSeconds">Monotonic time of this frame.</param>
    /// <param name="TargetFrameMilliseconds">Frame budget before headroom, e.g. 16.67 at 60 Hz.</param>
    /// <param name="GpuBudgetMilliseconds">GPU time the frame may use (the resolution controller's budget).</param>
    /// <param name="GpuMeasured">True when the resolution controller decides from fresh GPU timings.</param>
    /// <param name="SmoothedGpuMilliseconds">Smoothed GPU frame time; only meaningful when <paramref name="GpuMeasured"/>.</param>
    /// <param name="SmoothedCpuRenderMilliseconds">Smoothed wall time of the render callback.</param>
    /// <param name="ScaleAtMinimum">True when the render scale has nothing left to give.</param>
    /// <param name="SmoothedFrameMilliseconds">Smoothed time between frames; only used without GPU timings. 0 when unknown.</param>
    public readonly record struct LiteDetailSample(
        double TimeSeconds,
        double TargetFrameMilliseconds,
        double GpuBudgetMilliseconds,
        bool GpuMeasured,
        double SmoothedGpuMilliseconds,
        double SmoothedCpuRenderMilliseconds,
        bool ScaleAtMinimum,
        double SmoothedFrameMilliseconds = 0);

    /// <summary>
    /// Lite mode's scene detail level (not an official viewer behaviour): 1 draws everything the mode normally
    /// draws, 0 the least. The dynamic resolution only reaches the pixel half of what a weak GPU pays for a frame;
    /// this takes the geometry half down once the render scale is at its floor and the GPU is still over budget, or
    /// when the render callback itself does not fit the frame (a weak processor submitting draws). It comes back
    /// one step at a time after both have stayed comfortably under budget, so a level does not flip-flop.
    /// What a level means is the renderer's business (<c>WorldViewport.ApplyLiteDetail</c>, the avatar budgets).
    /// Pure and single-threaded: the render thread owns it.
    /// </summary>
    public sealed class LiteDetailController
    {
        private double _lastChangeSeconds = double.NegativeInfinity;
        private double _raiseEligibleSinceSeconds = double.NaN;
        private double _slowFramesSinceSeconds = double.NaN;
        private bool _loweredForSlowFrames;

        /// <summary>Size of one change.</summary>
        public double Step { get; init; } = 0.125;

        /// <summary>Shortest time between two steps down.</summary>
        public double LowerIntervalSeconds { get; init; } = 0.5;

        /// <summary>Both costs must stay under their raise thresholds this long before a step up.</summary>
        public double RaiseIntervalSeconds { get; init; } = 2.0;

        /// <summary>GPU time over the GPU budget times this (with the scale at its floor) lowers the detail.</summary>
        public double GpuLowerRatio { get; init; } = 1.0;

        /// <summary>GPU time must be under the GPU budget times this before the detail rises.</summary>
        public double GpuRaiseRatio { get; init; } = 0.7;

        /// <summary>A render callback over the frame target times this lowers the detail.</summary>
        public double CpuLowerRatio { get; init; } = 0.9;

        /// <summary>The render callback must be under the frame target times this before the detail rises.</summary>
        public double CpuRaiseRatio { get; init; } = 0.55;

        /// <summary>
        /// Without GPU timings, frames this many times longer than the target lower the detail. A compositor that
        /// waits for the next refresh doubles the interval of a cheap frame, so twice is no evidence.
        /// </summary>
        public double SlowFrameRatio { get; init; } = 2.5;

        /// <summary>No display is expected to be faster than this when frame intervals are judged.</summary>
        public double ShortestJudgedFrameMilliseconds { get; init; } = 1000.0 / 60.0;

        /// <summary>Frames must stay that slow this long before each step down.</summary>
        public double SlowFrameSeconds { get; init; } = 2.0;

        /// <summary>
        /// Wait before a step up after slow frames took the detail down. Without a GPU figure a step up is a try,
        /// and a failed one costs <see cref="SlowFrameSeconds"/> of slow frames.
        /// </summary>
        public double SlowFrameRaiseIntervalSeconds { get; init; } = 20.0;

        /// <summary>The current level, 0 to 1.</summary>
        public double Detail { get; private set; } = 1.0;

        /// <summary>Why the level last changed or held: for diagnostics.</summary>
        public string Reason { get; private set; } = "idle";

        public long Adjustments { get; private set; }

        public void Reset()
        {
            Detail = 1.0;
            Reason = "idle";
            _lastChangeSeconds = double.NegativeInfinity;
            _raiseEligibleSinceSeconds = double.NaN;
            _slowFramesSinceSeconds = double.NaN;
            _loweredForSlowFrames = false;
        }

        /// <summary>True once frames without GPU timings have been slow for <see cref="SlowFrameSeconds"/>.</summary>
        private bool HasSlowFrames(in LiteDetailSample sample, double target)
        {
            var limit = Math.Max(target, ShortestJudgedFrameMilliseconds) * SlowFrameRatio;
            if (sample.GpuMeasured == true || sample.SmoothedFrameMilliseconds <= limit)
            {
                _slowFramesSinceSeconds = double.NaN;
                return false;
            }

            if (double.IsNaN(_slowFramesSinceSeconds) == true)
            {
                _slowFramesSinceSeconds = sample.TimeSeconds;
            }

            return sample.TimeSeconds - _slowFramesSinceSeconds >= SlowFrameSeconds;
        }

        /// <summary>Goes straight down to a level that is known to be needed. Never up.</summary>
        public void DropTo(double now, double detail)
        {
            if (detail >= Detail)
            {
                return;
            }

            Detail = Math.Max(0, detail);
            _lastChangeSeconds = now;
            _raiseEligibleSinceSeconds = double.NaN;
            Reason = "as before the rest";
            Adjustments++;
        }

        /// <summary>Feeds one frame. Returns true when <see cref="Detail"/> changed.</summary>
        public bool Update(in LiteDetailSample sample)
        {
            var now = sample.TimeSeconds;
            var target = sample.TargetFrameMilliseconds > 0 ? sample.TargetFrameMilliseconds : 1000.0 / 60.0;
            var gpuOver = sample.GpuMeasured == true
                && sample.ScaleAtMinimum == true
                && sample.GpuBudgetMilliseconds > 0
                && sample.SmoothedGpuMilliseconds > sample.GpuBudgetMilliseconds * GpuLowerRatio;
            var cpuOver = sample.SmoothedCpuRenderMilliseconds > target * CpuLowerRatio;
            var framesSlow = HasSlowFrames(sample, target);
            if (gpuOver == true || cpuOver == true || framesSlow == true)
            {
                _raiseEligibleSinceSeconds = double.NaN;
                if (Detail <= 0 || now - _lastChangeSeconds < LowerIntervalSeconds)
                {
                    Reason = Detail <= 0 ? "at-minimum" : "lowering";
                    return false;
                }

                Detail = Math.Max(0, Detail - Step);
                _lastChangeSeconds = now;
                Reason = gpuOver == true ? "gpu-over-budget" : cpuOver == true ? "cpu-over-budget" : "slow-frames";
                _loweredForSlowFrames = gpuOver == false && cpuOver == false;
                _slowFramesSinceSeconds = double.NaN;
                Adjustments++;
                return true;
            }

            if (Detail >= 1)
            {
                Reason = "full";
                return false;
            }

            // Without GPU timings the render callback has to be comfortably short and the frames not slow.
            var gpuUnder = sample.GpuMeasured == false
                || sample.GpuBudgetMilliseconds <= 0
                || sample.SmoothedGpuMilliseconds < sample.GpuBudgetMilliseconds * GpuRaiseRatio;
            var cpuUnder = sample.SmoothedCpuRenderMilliseconds < target * CpuRaiseRatio;
            if (gpuUnder == false || cpuUnder == false || double.IsNaN(_slowFramesSinceSeconds) == false)
            {
                _raiseEligibleSinceSeconds = double.NaN;
                Reason = "holding";
                return false;
            }

            if (double.IsNaN(_raiseEligibleSinceSeconds) == true)
            {
                _raiseEligibleSinceSeconds = now;
            }

            var wait = _loweredForSlowFrames && sample.GpuMeasured == false ? SlowFrameRaiseIntervalSeconds : RaiseIntervalSeconds;
            if (now - _raiseEligibleSinceSeconds < wait || now - _lastChangeSeconds < wait)
            {
                Reason = "recovering";
                return false;
            }

            Detail = Math.Min(1, Detail + Step);
            _lastChangeSeconds = now;
            _raiseEligibleSinceSeconds = now;
            Reason = "headroom";
            Adjustments++;
            return true;
        }
    }
}
