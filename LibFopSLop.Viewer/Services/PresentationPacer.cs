namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// When each picture should reach the screen so that all stay there equally long. Frames are ready a little sooner or later each time;
    /// shown as soon as they are, one stays for two refreshes of the screen and the next for six. All times in nanoseconds of one clock.
    /// </summary>
    public sealed class PresentationPacer
    {
        // So many pictures in a row could have come a refresh earlier before they do
        internal const int PicturesJudged = 60;
        private const double WholeTolerance = 0.02;
        // Of the interval: how much later than possible the first picture is shown, and the first after a late one. Without it
        // the next that is a little late is seen to be
        private const double Reserve = 0.5;

        private long _last;
        private long _leastSlack = long.MaxValue;
        private int _judged;

        /// <summary>Pictures that came too late for their time.</summary>
        public long Late { get; private set; }

        /// <summary>How long the last picture waits beyond what it needs.</summary>
        public long Slack { get; private set; }

        /// <param name="earliest">The soonest this picture can be on the screen.</param>
        /// <param name="interval">Between two pictures.</param>
        /// <param name="refresh">The time of some refresh of the screen.</param>
        /// <param name="period">Between two refreshes.</param>
        /// <returns>The refresh this picture is for.</returns>
        public long Next(long earliest, long interval, long refresh, long period)
        {
            if (interval <= 0 || period <= 0)
            {
                Reset();
                return earliest;
            }

            // The screen says 59.94 for a limit of 30
            var refreshes = Math.Max(1, (long)Math.Round((double)interval / period));
            var isWhole = Math.Abs(interval - (refreshes * period)) <= interval * WholeTolerance;
            var step = isWhole ? refreshes * period : interval;
            var due = _last + step;
            var slack = due - earliest;
            var reserve = (long)(step * Reserve);
            if (_last == 0 || slack < 0 || slack > step * 2)
            {
                Late += _last != 0 && slack < 0 ? 1 : 0;
                due = After(earliest + reserve, refresh, period);
                StartJudging();
            }
            else
            {
                _leastSlack = Math.Min(_leastSlack, slack);
                if (++_judged >= PicturesJudged)
                {
                    if (_leastSlack > reserve + period + (period / 4))
                    {
                        due -= period;
                    }

                    StartJudging();
                }
            }

            var shown = Nearest(due, refresh, period);
            _last = isWhole ? shown : due;
            Slack = shown - earliest;
            return shown;
        }

        public void Reset()
        {
            _last = 0;
            Slack = 0;
            StartJudging();
        }

        private void StartJudging()
        {
            _leastSlack = long.MaxValue;
            _judged = 0;
        }

        private static long Nearest(long time, long refresh, long period) =>
            refresh + ((long)Math.Round((double)(time - refresh) / period) * period);

        private static long After(long time, long refresh, long period) =>
            refresh + ((long)Math.Ceiling((double)(time - refresh) / period) * period);
    }
}
