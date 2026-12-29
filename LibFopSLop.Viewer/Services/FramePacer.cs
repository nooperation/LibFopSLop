namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// When capped frames are due. The times follow one another at the interval, whatever moment a frame really began: a
    /// frame that waited for the display does not push back all that come after it.
    /// </summary>
    public sealed class FramePacer
    {
        // A frame this early is on time; waiting would cost a whole refresh of the display
        private const double Tolerance = 0.001;

        private double _due = double.NegativeInfinity;

        /// <summary>Seconds until a frame is due at <paramref name="now"/>, or 0 when it is, and then the next one is set.</summary>
        public double Begin(double now, double interval)
        {
            // The clock or the cap changed
            if (_due > now + interval)
            {
                _due = now;
            }

            if (now + Tolerance < _due)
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
