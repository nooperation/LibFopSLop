namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>Frame pacing over the most recent rendered frames, in milliseconds.</summary>
    public sealed record WorldFrameTiming(
        int Samples,
        double AverageIntervalMs,
        double P50IntervalMs,
        double P95IntervalMs,
        double P99IntervalMs,
        double MaximumIntervalMs,
        int Hitches,
        double AverageRenderMs,
        double P95RenderMs);

    /// <summary>
    /// A fixed ring of frame-to-frame intervals and render-callback durations. A hitch is an interval longer than twice
    /// the median and at least 25 ms: the visible stutter a dropped or late frame causes at typical refresh rates.
    /// </summary>
    internal sealed class WorldFrameTimer
    {
        private const int Capacity = 600;

        private readonly double[] _intervals = new double[Capacity];
        private readonly double[] _renders = new double[Capacity];
        private readonly Lock _gate = new();
        private int _count;
        private int _next;

        public void Record(double intervalMs, double renderMs)
        {
            if (intervalMs <= 0 || double.IsFinite(intervalMs) == false)
            {
                return;
            }

            lock (_gate)
            {
                _intervals[_next] = intervalMs;
                _renders[_next] = renderMs;
                _next = (_next + 1) % Capacity;
                _count = Math.Min(_count + 1, Capacity);
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                _count = 0;
                _next = 0;
            }
        }

        /// <summary>
        /// Mean frame-to-frame interval over the ring, computed without allocating or sorting. The status
        /// line uses this instead of a one-second frame-count delta, which is dominated by whichever
        /// single second it samples and by the cost of the status update itself.
        /// </summary>
        public double MeanIntervalMilliseconds
        {
            get
            {
                lock (_gate)
                {
                    if (_count == 0)
                    {
                        return 0;
                    }

                    var sum = 0.0;
                    for (var index = 0; index < _count; index++)
                    {
                        sum += _intervals[index];
                    }

                    return sum / _count;
                }
            }
        }

        public WorldFrameTiming Capture()
        {
            double[] intervals;
            double[] renders;
            lock (_gate)
            {
                intervals = new double[_count];
                renders = new double[_count];
                for (var index = 0; index < _count; index++)
                {
                    var slot = (_next - _count + index + Capacity) % Capacity;
                    intervals[index] = _intervals[slot];
                    renders[index] = _renders[slot];
                }
            }

            if (intervals.Length == 0)
            {
                return new WorldFrameTiming(0, 0, 0, 0, 0, 0, 0, 0, 0);
            }

            var sortedIntervals = intervals.Order().ToArray();
            var sortedRenders = renders.Order().ToArray();
            var median = Percentile(sortedIntervals, 0.50);
            var hitchThreshold = Math.Max(25.0, median * 2.0);
            return new WorldFrameTiming(
                intervals.Length,
                Math.Round(intervals.Average(), 2),
                Math.Round(median, 2),
                Math.Round(Percentile(sortedIntervals, 0.95), 2),
                Math.Round(Percentile(sortedIntervals, 0.99), 2),
                Math.Round(sortedIntervals[^1], 2),
                intervals.Count(interval => interval > hitchThreshold),
                Math.Round(renders.Average(), 2),
                Math.Round(Percentile(sortedRenders, 0.95), 2));
        }

        private static double Percentile(double[] sorted, double fraction)
        {
            var index = (int)Math.Ceiling(fraction * sorted.Length) - 1;
            return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
        }
    }
}
