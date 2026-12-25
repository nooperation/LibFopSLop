namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Notices when the number of running scripts in a region jumps, as when somebody rezzes a scripted vendor or a
    /// visitor's things arrive. Other open viewer forks report it too.
    /// </summary>
    public sealed class ScriptCountWatch
    {
        /// <summary>LL_SIM_STAT_NUMSCRIPTSACTIVE (llviewerstats.h:52).</summary>
        public const uint StatId = 15;

        private (uint X, uint Y)? _region;
        private int _reported;

        /// <summary>The count before and now when it differs by at least <paramref name="threshold"/> from what was reported last; 0 for never.</summary>
        public (int Before, int Now)? Note(uint regionX, uint regionY, float scripts, int threshold)
        {
            var now = (int)scripts;
            if (_region != (regionX, regionY))
            {
                _region = (regionX, regionY);
                _reported = now;
                return null;
            }

            if (threshold <= 0)
            {
                _reported = now;
                return null;
            }

            if (Math.Abs(now - _reported) < threshold)
            {
                return null;
            }

            var before = _reported;
            _reported = now;
            return (before, now);
        }

        public void Forget() => _region = null;
    }
}
