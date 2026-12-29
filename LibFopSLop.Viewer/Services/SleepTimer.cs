namespace LibFopSLop.Avalonia.Services
{
    /// <summary>When the music stops for somebody who falls asleep to it, and whether the viewer signs out then as well.</summary>
    public sealed record SleepTimer(DateTimeOffset Due, bool SignsOut)
    {
        public const string Usage = "Usage: /sleeptimer 45 (minutes), 1h30 or 23:30 stops the music then; with \"out\" after it the viewer signs out too. /sleeptimer stop takes it away.";

        /// <summary>The music gets quieter for this long, and as long before the end there is a notice.</summary>
        public static readonly TimeSpan Fade = TimeSpan.FromMinutes(1);

        /// <param name="argument">A time as for /timer, and "out" for signing out.</param>
        /// <param name="signsOut">What counts without that word.</param>
        /// <returns>Null when it is neither.</returns>
        public static SleepTimer? Parse(string argument, bool signsOut, DateTimeOffset now)
        {
            if (TimerReminder.Parse(argument.Trim(), now) is not { } time)
            {
                return null;
            }

            return time.Text.ToUpperInvariant() switch
            {
                "" => new SleepTimer(time.Due, signsOut),
                "OUT" => new SleepTimer(time.Due, true),
                _ => null,
            };
        }

        /// <summary>1 until the last minute, then down to 0.</summary>
        public float LoudnessAt(DateTimeOffset now) => (float)Math.Clamp((Due - now) / Fade, 0, 1);

        public string Describe(DateTimeOffset now)
        {
            return $"{(SignsOut ? "The music stops and the viewer signs out" : "The music stops")} at {TimedBlock.UntilText(Due, now)}, in {TimerReminder.LengthText(Due - now)}.";
        }
    }
}
