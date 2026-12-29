namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Additive-increase/multiplicative-decrease window for asset downloads. Quick completions grow the
    /// window a step at a time; failures or a saturated link shrink it, so a slow connection stops opening
    /// more parallel requests while a fast one can use the full allowance.
    /// </summary>
    public sealed class AdaptiveDownloadConcurrency
    {
        private const double FastCompletionMilliseconds = 900;
        private const double SlowCompletionMilliseconds = 3000;
        private const int SuccessesPerGrowth = 4;

        private readonly Lock _gate = new();
        private readonly int _minimum;
        private readonly int _maximum;
        private int _limit;
        private double _smoothedMilliseconds = -1;
        private int _successesSinceGrowth;

        public AdaptiveDownloadConcurrency(int initial, int minimum, int maximum)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(minimum, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(maximum, minimum);
            _minimum = minimum;
            _maximum = maximum;
            _limit = Math.Clamp(initial, minimum, maximum);
        }

        /// <summary>The current number of downloads allowed in flight.</summary>
        public int Limit
        {
            get
            {
                lock (_gate)
                {
                    return _limit;
                }
            }
        }

        /// <summary>Exponentially smoothed completion time in milliseconds; negative before the first result.</summary>
        public double SmoothedMilliseconds
        {
            get
            {
                lock (_gate)
                {
                    return _smoothedMilliseconds;
                }
            }
        }

        /// <summary>Records one download outcome and returns the window it produced.</summary>
        public int Record(TimeSpan elapsed, bool succeeded)
        {
            var milliseconds = Math.Max(0, elapsed.TotalMilliseconds);
            lock (_gate)
            {
                _smoothedMilliseconds = _smoothedMilliseconds < 0
                    ? milliseconds
                    : _smoothedMilliseconds * 0.7 + milliseconds * 0.3;

                if (succeeded == false)
                {
                    _successesSinceGrowth = 0;
                    _limit = Math.Max(_minimum, _limit - 2);
                }
                else if (_smoothedMilliseconds > SlowCompletionMilliseconds)
                {
                    _successesSinceGrowth = 0;
                    _limit = Math.Max(_minimum, _limit - 1);
                }
                else if (_smoothedMilliseconds < FastCompletionMilliseconds)
                {
                    if (++_successesSinceGrowth >= SuccessesPerGrowth)
                    {
                        _successesSinceGrowth = 0;
                        _limit = Math.Min(_maximum, _limit + 1);
                    }
                }
                else
                {
                    _successesSinceGrowth = 0;
                }

                return _limit;
            }
        }

        /// <summary>Returns the window to <paramref name="initial"/> and clears the latency estimate.</summary>
        public void Reset(int initial)
        {
            lock (_gate)
            {
                _limit = Math.Clamp(initial, _minimum, _maximum);
                _smoothedMilliseconds = -1;
                _successesSinceGrowth = 0;
            }
        }
    }
}
