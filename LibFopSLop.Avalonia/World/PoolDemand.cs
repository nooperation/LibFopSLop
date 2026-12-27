namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// How many buffers of a pool were rented at the same time lately. A pool otherwise keeps what the busiest moment of the
    /// session needed, such as the arrival in a crowd.
    /// </summary>
    internal sealed class PoolDemand(TimeSpan window)
    {
        private readonly Lock _gate = new();
        private int _rented;
        private int _peak;
        private int _earlierPeak;
        private TimeSpan _windowStart;

        public void Rent()
        {
            lock (_gate)
            {
                _rented++;
                _peak = Math.Max(_peak, _rented);
            }
        }

        public void Return()
        {
            lock (_gate)
            {
                _rented--;
            }
        }

        /// <summary>The most rented at once in the window that is over and the one under way. Those still rented count.</summary>
        /// <param name="now">Any clock that only goes forward.</param>
        public int Peak(TimeSpan now)
        {
            lock (_gate)
            {
                if (now - _windowStart >= window)
                {
                    // Asked for the first time in long: the peak may be old, and is dropped one window later
                    _earlierPeak = _peak;
                    _peak = _rented;
                    _windowStart = now;
                }

                return Math.Max(_peak, _earlierPeak);
            }
        }
    }
}
