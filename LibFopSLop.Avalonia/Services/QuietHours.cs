namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Turns Do Not Disturb on and off at set times of the day. It acts when the time begins and ends only, so whoever
    /// changes it by hand in between keeps what they chose.
    /// </summary>
    public sealed class QuietHours
    {
        private bool _wasWithin;

        /// <summary>True when Do Not Disturb is on because of the time.</summary>
        public bool IsHolding { get; private set; }

        /// <summary>From one time to another, over midnight when the end is earlier. The same time twice is no time at all.</summary>
        public static bool IsWithin(TimeOnly now, TimeOnly from, TimeOnly to)
        {
            return from != to && now.IsBetween(from, to);
        }

        /// <summary>What to do now: turn Do Not Disturb on, turn it off, or null for nothing.</summary>
        public bool? Next(bool isEnabled, TimeOnly now, TimeOnly from, TimeOnly to, bool isOn)
        {
            var isWithin = isEnabled && IsWithin(now, from, to);
            if (isWithin == _wasWithin)
            {
                return null;
            }

            _wasWithin = isWithin;
            if (isWithin)
            {
                // Already on by hand: then it is not ours to turn off
                IsHolding = isOn == false;
                return IsHolding ? true : null;
            }

            var turnsOff = IsHolding && isOn;
            IsHolding = false;
            return turnsOff ? false : null;
        }

        /// <summary>A new session starts without Do Not Disturb.</summary>
        public void Reset()
        {
            _wasWithin = false;
            IsHolding = false;
        }
    }
}
