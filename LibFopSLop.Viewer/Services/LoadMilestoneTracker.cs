namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Detects when the received object count first reached 90% of the final count for a region load. The
    /// simulator never announces a total, so the final count is assumed once the scene has been stable for a
    /// couple of seconds; later growth invalidates the milestone and it is re-detected after the next lull.
    /// </summary>
    public sealed class LoadMilestoneTracker
    {
        private const double StableSeconds = 2;

        private readonly List<(int Count, double ElapsedMs)> _history = [];
        private int _lastCount = -1;
        private double _lastChangeMs = -1;
        private int _stableCount;
        private double _ninetyPercentMs = -1;

        /// <summary>Timeline-relative milliseconds when the object count first reached 90% of the final count.</summary>
        public double NinetyPercentMs => _ninetyPercentMs;

        public void Observe(int objectCount, double elapsedMs)
        {
            if (objectCount < 0 || elapsedMs < 0 || double.IsFinite(elapsedMs) == false)
            {
                return;
            }

            if (objectCount != _lastCount)
            {
                _lastCount = objectCount;
                _lastChangeMs = elapsedMs;
                if (objectCount > 0)
                {
                    _history.Add((objectCount, elapsedMs));
                }
                if (_ninetyPercentMs >= 0 && objectCount != _stableCount)
                {
                    // New objects (or removals) moved the 90% point; wait for the next stable count.
                    _ninetyPercentMs = -1;
                    _stableCount = -1;
                }

                return;
            }

            if (_ninetyPercentMs >= 0
                || objectCount <= 0
                || objectCount == _stableCount
                || elapsedMs - _lastChangeMs < StableSeconds * 1000)
            {
                return;
            }

            _stableCount = objectCount;
            var target = (int)Math.Ceiling(objectCount * 0.9);
            foreach (var entry in _history)
            {
                if (entry.Count >= target)
                {
                    _ninetyPercentMs = entry.ElapsedMs;
                    return;
                }
            }
        }

        public void Reset()
        {
            _history.Clear();
            _lastCount = -1;
            _lastChangeMs = -1;
            _stableCount = 0;
            _ninetyPercentMs = -1;
        }
    }
}
