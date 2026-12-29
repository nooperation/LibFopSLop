namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Frame-time statistics of the official Statistics floater (<c>LLViewerStats::updateFrameStats</c>,
    /// llviewerstats.cpp:331-421): per-frame jitter, a 5 s period of sorted frame times and jitters for the median,
    /// percentiles and standard deviations, frame events (a frame more than 10% longer than the previous one) and the
    /// normalized jitters. The viewport records only while the Statistics window is open, so a closed window costs
    /// nothing; session figures therefore start when the window opens. Recording and reading happen on the UI thread.
    /// </summary>
    internal sealed class FrameTimeStatistics
    {
        private const double PeriodMilliseconds = 5000; // StatsFrametimeSampleSeconds
        private const double EventThreshold = 0.1;      // StatsFrametimeEventThreshold
        private const int MaximumPeriodFrames = 4096;

        private readonly float[] _periodFrames = new float[MaximumPeriodFrames];
        private readonly float[] _periodJitters = new float[MaximumPeriodFrames];
        private int _periodCount;
        private double _periodElapsed;
        private double _lastFrame;
        private double _totalTime;
        private double _totalJitter;
        private long _events;
        private int _eventsLastMinute;
        private double _sinceEventSample;
        private int _eventMinutes;

        // Short window between two reads (the refresh tick).
        private double _windowFrameSum;
        private double _windowJitterSum;
        private int _windowFrames;

        /// <summary>Statistics of the last completed 5 s period (all zero before the first one completes).</summary>
        public FrameTimePeriod Period { get; private set; }

        public double CumulativeJitterMilliseconds => _totalJitter;

        public double NormalizedSessionJitter => _totalTime > 0 ? _totalJitter / _totalTime : 0;

        public long FrameEvents => _events;

        public double FrameEventsPerMinute { get; private set; }

        public int FrameEventsLastMinute { get; private set; }

        public void Reset()
        {
            _periodCount = 0;
            _periodElapsed = 0;
            _lastFrame = 0;
            _totalTime = 0;
            _totalJitter = 0;
            _events = 0;
            _eventsLastMinute = 0;
            _sinceEventSample = 0;
            _eventMinutes = 0;
            _windowFrameSum = 0;
            _windowJitterSum = 0;
            _windowFrames = 0;
            Period = default;
            FrameEventsPerMinute = 0;
            FrameEventsLastMinute = 0;
        }

        /// <summary>One frame interval in milliseconds; O(1) except once per 5 s period (two sorts of at most 4,096 floats).</summary>
        public void Record(double frameMilliseconds)
        {
            if (frameMilliseconds <= 0 || double.IsFinite(frameMilliseconds) == false)
            {
                return;
            }

            if (_lastFrame <= 0)
            {
                _lastFrame = frameMilliseconds;
                return;
            }

            _totalTime += frameMilliseconds;
            var jitter = Math.Abs(_lastFrame - frameMilliseconds);
            _totalJitter += jitter;
            if (frameMilliseconds - _lastFrame > _lastFrame * EventThreshold)
            {
                _events++;
                _eventsLastMinute++;
            }

            if (_periodCount < MaximumPeriodFrames)
            {
                _periodFrames[_periodCount] = (float)frameMilliseconds;
                _periodJitters[_periodCount] = (float)jitter;
                _periodCount++;
            }

            _windowFrameSum += frameMilliseconds;
            _windowJitterSum += jitter;
            _windowFrames++;
            _periodElapsed += frameMilliseconds;
            _sinceEventSample += frameMilliseconds;
            if (_periodElapsed >= PeriodMilliseconds)
            {
                ClosePeriod();
            }

            if (_sinceEventSample >= 60_000)
            {
                _eventMinutes++;
                FrameEventsPerMinute = (double)_events / _eventMinutes;
                FrameEventsLastMinute = _eventsLastMinute;
                _eventsLastMinute = 0;
                _sinceEventSample = 0;
            }

            _lastFrame = frameMilliseconds;
        }

        /// <summary>Mean frame time and jitter since the previous read, then starts a new window.</summary>
        public (double MeanFrameMilliseconds, double MeanJitterMilliseconds, int Frames) ReadWindow()
        {
            var result = _windowFrames == 0
                ? (0d, 0d, 0)
                : (_windowFrameSum / _windowFrames, _windowJitterSum / _windowFrames, _windowFrames);
            _windowFrameSum = 0;
            _windowJitterSum = 0;
            _windowFrames = 0;
            return result;
        }

        private void ClosePeriod()
        {
            var count = _periodCount;
            if (count > 0)
            {
                var frames = _periodFrames.AsSpan(0, count);
                var jitters = _periodJitters.AsSpan(0, count);
                frames.Sort();
                jitters.Sort();
                var frameStddev = StandardDeviation(frames, out var frameMean);
                var jitterStddev = StandardDeviation(jitters, out var jitterMean);
                Period = new FrameTimePeriod(
                    Percentile(frames, 0.5),
                    Percentile(frames, 0.95),
                    Percentile(frames, 0.99),
                    frameStddev,
                    Percentile(jitters, 0.95),
                    Percentile(jitters, 0.99),
                    jitterStddev,
                    // The official NFTV divides the jitter standard deviation (the reused variable) by the mean frame.
                    frameMean > 0 ? jitterStddev / frameMean : 0,
                    _periodElapsed > 0 ? jitterMean * count / _periodElapsed : 0);
            }

            _periodCount = 0;
            _periodElapsed = 0;
        }

        /// <summary>calcPercentile: linear interpolation between the neighbouring sorted samples.</summary>
        internal static double Percentile(ReadOnlySpan<float> sorted, double percent)
        {
            if (sorted.Length == 0)
            {
                return 0;
            }

            var index = percent * (sorted.Length - 1);
            var below = (int)Math.Floor(index);
            var above = (int)Math.Ceiling(index);
            if (below == above)
            {
                return sorted[below];
            }

            var weight = index - below;
            return sorted[below] * (1 - weight) + sorted[above] * weight;
        }

        /// <summary>calcStddev: population standard deviation, zero for fewer than two samples.</summary>
        internal static double StandardDeviation(ReadOnlySpan<float> values, out double mean)
        {
            mean = 0;
            if (values.Length == 0)
            {
                return 0;
            }

            double sum = 0;
            double squares = 0;
            foreach (var value in values)
            {
                sum += value;
                squares += (double)value * value;
            }

            mean = sum / values.Length;
            if (values.Length < 2)
            {
                return 0;
            }

            return Math.Sqrt(Math.Max(0, squares / values.Length - mean * mean));
        }
    }

    /// <summary>One 5 s frame-time period: frame median/95th/99th/stddev, jitter 95th/99th/stddev, NFTV, period jitter.</summary>
    internal readonly record struct FrameTimePeriod(
        double MedianMilliseconds,
        double Percentile95Milliseconds,
        double Percentile99Milliseconds,
        double StandardDeviationMilliseconds,
        double Jitter95Milliseconds,
        double Jitter99Milliseconds,
        double JitterStandardDeviationMilliseconds,
        double NormalizedFrameTimeVariation,
        double NormalizedPeriodJitter);
}
