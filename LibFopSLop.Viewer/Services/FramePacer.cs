namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// When capped frames are due. The times follow one another at the interval, whatever moment a frame really began: a
    /// frame that waited for the display does not push back all that come after it.
    /// </summary>
    public sealed class FramePacer
    {
        // A frame this early is on time; waiting would cost a whole refresh of the display. The refreshes themselves come a
        // little unevenly to us, and the times of later frames stay as they are
        private const double Tolerance = 0.001;
        private const double IntervalTolerance = 0.1;
        private const double MostTolerance = 0.004;

        private double _due = double.NegativeInfinity;

        /// <summary>
        /// The lowest of the display's refresh rates that shows every frame equally long, or 0 when none does: 45 frames a
        /// second need 90, not 60.
        /// </summary>
        public static float LowestRefreshRate(int framesPerSecond, IEnumerable<float> refreshRates)
        {
            var lowest = 0f;
            foreach (var rate in refreshRates)
            {
                // Displays say 59.94 or 120.00001
                var whole = (int)MathF.Round(rate);
                if (framesPerSecond > 0 && whole >= framesPerSecond && whole % framesPerSecond == 0 && (lowest == 0 || rate < lowest))
                {
                    lowest = rate;
                }
            }

            return lowest;
        }

        /// <summary>Seconds until a frame is due at <paramref name="now"/>, or 0 when it is, and then the next one is set.</summary>
        public double Begin(double now, double interval)
        {
            var tolerance = Math.Clamp(interval * IntervalTolerance, Tolerance, MostTolerance);
            // The clock or the cap changed
            if (_due > now + interval + tolerance)
            {
                _due = now;
            }

            if (now + tolerance < _due)
            {
                return _due - now;
            }

            // One late frame is made up for, though not by two at once; after a longer pause the times begin anew
            _due = now - _due > interval ? now + interval : Math.Max(_due + interval, now + (interval / 2));
            return 0;
        }

        /// <summary>Seconds from <paramref name="now"/> to the next frame.</summary>
        public double UntilNext(double now) => Math.Max(0, _due - now);

        public void Reset() => _due = double.NegativeInfinity;
    }
}
