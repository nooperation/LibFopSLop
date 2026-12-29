using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.Audio;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Reminders of the user's own (/timer). They outlive the session and the viewer; one that came due meanwhile is told late.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Raised on the UI thread when a timer is due.</summary>
        public event EventHandler<TimerReminder>? TimerDue;

        /// <summary>The timers that run, the next one first.</summary>
        public IReadOnlyList<TimerReminder> Timers => [.. _settings.Timers.OrderBy(static timer => timer.Due)];

        /// <summary>Runs a timer again, from now.</summary>
        public void Snooze(TimerReminder timer, TimeSpan time)
        {
            var again = timer with { Due = TrueTime.Now + time };
            _settings.Timers.Add(again);
            _settings.Save();
            AddSystemMessage($"The timer runs out again at {again.Describe(TrueTime.Now)}.", ChatMessageKind.System);
        }

        /// <summary>A timer for something that begins at a time, set with a click.</summary>
        public void RemindOf(DateTimeOffset due, string text)
        {
            var now = TrueTime.Now;
            var reminder = new TimerReminder(due, text.Length > TimerReminder.LongestText ? text[..TimerReminder.LongestText] : text);
            if (due <= now || _settings.Timers.Count >= TimerReminder.MostReminders)
            {
                AddSystemMessage(due <= now ? "That time is over." : $"{TimerReminder.MostReminders} timers run already. /timer stop takes them away.", ChatMessageKind.System);
                return;
            }

            _settings.Timers.Add(reminder);
            _settings.Save();
            DiagnosticsHub.Record("timer", "Timer set.", reminder);
            var said = $"The timer runs out at {reminder.Describe(now)}. /timer lists the timers.";
            AddSystemMessage(said, ChatMessageKind.System);
            Announcer.Announce(said, AnnouncementPriority.Polite);
        }

        private string HandleTimerCommand(string argument)
        {
            var now = TrueTime.Now;
            if (argument.Length == 0)
            {
                return _settings.Timers.Count == 0
                    ? $"No timer runs. {TimerReminder.Usage}"
                    : string.Join('\n', Timers.Select((timer, index) => $"{index + 1}. {timer.Describe(now)}"));
            }

            var words = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words[0].Equals("stop", StringComparison.OrdinalIgnoreCase))
            {
                return StopTimers(words, now);
            }

            if (TimerReminder.Parse(argument, now) is not { } reminder)
            {
                return TimerReminder.Usage;
            }

            if (_settings.Timers.Count >= TimerReminder.MostReminders)
            {
                return $"{TimerReminder.MostReminders} timers run already. /timer stop takes them away.";
            }

            _settings.Timers.Add(reminder);
            _settings.Save();
            DiagnosticsHub.Record("timer", "Timer set.", reminder);
            return $"The timer runs out at {reminder.Describe(now)}.";
        }

        private string StopTimers(string[] words, DateTimeOffset now)
        {
            var timers = Timers;
            if (timers.Count == 0)
            {
                return "No timer runs.";
            }

            if (words.Length == 1)
            {
                _settings.Timers.Clear();
                _settings.Save();
                return timers.Count == 1 ? "The timer was stopped." : $"All {timers.Count} timers were stopped.";
            }

            if (words.Length != 2 || int.TryParse(words[1], out var number) == false || number < 1 || number > timers.Count)
            {
                return $"Usage: /timer stop, or /timer stop and a number from 1 to {timers.Count}.";
            }

            _settings.Timers.Remove(timers[number - 1]);
            _settings.Save();
            return $"Stopped: {timers[number - 1].Describe(now)}.";
        }

        private void TickTimers()
        {
            if (_settings.Timers.Count == 0)
            {
                return;
            }

            var now = TrueTime.Now;
            var due = Timers.Where(timer => timer.Due <= now).ToArray();
            if (due.Length == 0)
            {
                return;
            }

            foreach (var timer in due)
            {
                _settings.Timers.Remove(timer);
                var late = now - timer.Due > TimeSpan.FromMinutes(1) ? $" (due at {TimedBlock.UntilText(timer.Due, now)})" : string.Empty;
                AddSystemMessage($"{(timer.Text.Length == 0 ? "The timer has run out." : $"Timer: {timer.Text}")}{late}", ChatMessageKind.Notice);
                DiagnosticsHub.Record("timer", "Timer due.", timer);
                TimerDue?.Invoke(this, timer);
            }

            _settings.Save();
            // Set by the user for this moment, so it sounds in Do Not Disturb too
            PlayUiSoundEvent(SoundIds.UiAlert, "timer");
            RequestAttention("timer");
        }
    }
}
