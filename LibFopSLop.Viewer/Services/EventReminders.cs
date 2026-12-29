using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>An event the user wants to be reminded of. <paramref name="Date"/> is the grid's own text, in Second Life time.</summary>
    public sealed record EventReminder(uint EventId, string Name, string Date, DateTimeOffset Starts);

    /// <summary>
    /// The events to remind of (LLEventNotifier, lleventnotifier.cpp:112-148). The grid keeps the list and sends it at
    /// sign-in; a reminder comes five minutes ahead and then leaves the list.
    /// </summary>
    public sealed class EventReminders
    {
        private static readonly TimeSpan s_ahead = TimeSpan.FromMinutes(5);

        // An event that began while the user was away; after this it is no news any more
        private static readonly TimeSpan s_stillNews = TimeSpan.FromHours(1);

        private readonly Dictionary<uint, EventReminder> _reminders = [];

        /// <summary>The reminders to come, soonest first.</summary>
        public IReadOnlyList<EventReminder> Upcoming => [.. _reminders.Values.OrderBy(static reminder => reminder.Starts)];

        public void Load(IEnumerable<LoginEventNotification> rows)
        {
            _reminders.Clear();
            foreach (var row in rows)
            {
                Add(new EventReminder(row.EventId, row.EventName, row.EventDate, DateTimeOffset.FromUnixTimeSeconds(row.EventDateUt)));
            }
        }

        public void Add(EventReminder reminder)
        {
            _reminders[reminder.EventId] = reminder;
        }

        public bool Remove(uint eventId)
        {
            return _reminders.Remove(eventId);
        }

        public bool Contains(uint eventId)
        {
            return _reminders.ContainsKey(eventId);
        }

        public void Clear()
        {
            _reminders.Clear();
        }

        /// <summary>
        /// Takes the reminders whose time has come off the list. <c>Tell</c> is false for an event that began too long ago.
        /// </summary>
        public IReadOnlyList<(EventReminder Reminder, bool Tell)> TakeDue(DateTimeOffset now)
        {
            var due = _reminders.Values.Where(reminder => reminder.Starts < now + s_ahead).OrderBy(static reminder => reminder.Starts).ToArray();
            foreach (var reminder in due)
            {
                _reminders.Remove(reminder.EventId);
            }

            return [.. due.Select(reminder => (reminder, reminder.Starts > now - s_stillNews))];
        }
    }
}
