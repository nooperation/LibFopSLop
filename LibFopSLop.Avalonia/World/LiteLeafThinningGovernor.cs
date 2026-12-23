using System;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Decides when lite mode thins tree leaves (not an official viewer behaviour). Leaf cards are alpha-masked
    /// and stacked many layers deep: in a Linden-built park they are about a quarter of the lite frame's GPU time,
    /// and thinning them is the cheapest thing to give up, but it changes how the trees look and re-tessellates
    /// them. So leaves are thinned only once the GPU has been short for a few seconds (the render scale has left
    /// its maximum, or the scene detail level has dropped), and they come back only after the frame has run with
    /// clear head-room for a good while: restoring them costs more GPU time than was just saved, and a quick
    /// return would flip-flop and rebuild the trees each time.
    /// Pure and single-threaded: the render thread owns it.
    /// </summary>
    public sealed class LiteLeafThinningGovernor
    {
        private double _pressureSince = double.NaN;
        private double _relaxedSince = double.NaN;

        /// <summary>Seconds the GPU must stay short before leaves are thinned.</summary>
        public double EngageSeconds { get; init; } = 3.0;

        /// <summary>Seconds of clear head-room before the leaves return.</summary>
        public double ReleaseSeconds { get; init; } = 20.0;

        /// <summary>
        /// Share of the GPU budget the smoothed GPU time must stay under for the leaves to return. Thinning took
        /// roughly a fifth off a tree-heavy frame, so a frame at three quarters of the budget still fits with its
        /// leaves back.
        /// </summary>
        public double ReleaseGpuRatio { get; init; } = 0.75;

        /// <summary>True while leaves should be thinned.</summary>
        public bool Thinned { get; private set; }

        /// <summary>Number of times <see cref="Thinned"/> changed.</summary>
        public long Changes { get; private set; }

        public void Reset()
        {
            _pressureSince = double.NaN;
            _relaxedSince = double.NaN;
            Thinned = false;
        }

        /// <summary>
        /// Feeds one frame. <paramref name="underPressure"/>: the render scale is below its maximum or the detail
        /// level is below 1. <paramref name="gpuMeasured"/> says whether the GPU figures are real; without them the
        /// leaves return on the absence of pressure alone, after twice the usual wait. Returns true when
        /// <see cref="Thinned"/> changed.
        /// </summary>
        public bool Update(double timeSeconds, bool underPressure, bool gpuMeasured, double smoothedGpuMilliseconds, double gpuBudgetMilliseconds)
        {
            if (double.IsFinite(timeSeconds) == false)
            {
                return false;
            }

            if (Thinned == false)
            {
                _relaxedSince = double.NaN;
                if (underPressure == false)
                {
                    _pressureSince = double.NaN;
                    return false;
                }

                if (double.IsNaN(_pressureSince) == true)
                {
                    _pressureSince = timeSeconds;
                }

                if (timeSeconds - _pressureSince < EngageSeconds)
                {
                    return false;
                }

                Thinned = true;
                Changes++;
                _pressureSince = double.NaN;
                return true;
            }

            var relaxed = underPressure == false
                && (gpuMeasured == false
                    || (gpuBudgetMilliseconds > 0 && smoothedGpuMilliseconds < gpuBudgetMilliseconds * ReleaseGpuRatio));
            if (relaxed == false)
            {
                _relaxedSince = double.NaN;
                return false;
            }

            if (double.IsNaN(_relaxedSince) == true)
            {
                _relaxedSince = timeSeconds;
            }

            var wait = gpuMeasured == true ? ReleaseSeconds : ReleaseSeconds * 2;
            if (timeSeconds - _relaxedSince < wait)
            {
                return false;
            }

            Thinned = false;
            Changes++;
            _relaxedSince = double.NaN;
            return true;
        }
    }
}
