using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Reminders of events (LLEventNotifier): set in the search window, kept by the grid.</summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan EventReminderInterval = TimeSpan.FromSeconds(30);
        private DateTimeOffset _eventRemindersChecked;

        public EventReminders EventReminders { get; } = new();

        /// <summary>Raised on the UI thread when an event is about to start.</summary>
        public event EventHandler<EventReminder>? EventReminderDue;

        /// <summary>Raised on the UI thread when a reminder is set, cancelled or done.</summary>
        public event EventHandler? EventRemindersChanged;

        private void LoadEventReminders()
        {
            EventReminders.Load(Client?.Agent.EventNotifications ?? []);
            _eventRemindersChecked = default;
            DiagnosticsHub.Record("event-reminder", "Event reminders loaded.", new { count = EventReminders.Upcoming.Count });
            EventRemindersChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ForgetEventReminders()
        {
            EventReminders.Clear();
            EventRemindersChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Sets or cancels a reminder, on the grid too.</summary>
        public async Task SetEventReminderAsync(EventReminder reminder, bool remind)
        {
            if (Client is not { } client)
            {
                return;
            }

            await client.Directory.SetEventNotificationAsync(reminder.EventId, remind, _sessionLifetime.Token).ConfigureAwait(true);
            if (remind)
            {
                EventReminders.Add(reminder);
            }
            else
            {
                EventReminders.Remove(reminder.EventId);
            }

            DiagnosticsHub.Record("event-reminder", remind ? "Event reminder set." : "Event reminder cancelled.", new { reminder.EventId, reminder.Starts });
            EventRemindersChanged?.Invoke(this, EventArgs.Empty);
        }

        private void TickEventReminders()
        {
            var now = DateTimeOffset.UtcNow;
            if (now - _eventRemindersChecked < EventReminderInterval || Client is not { } client)
            {
                return;
            }

            _eventRemindersChecked = now;
            foreach (var (reminder, tell) in EventReminders.TakeDue(now))
            {
                _ = ForgetReminderOnGridAsync(client, reminder.EventId);
                DiagnosticsHub.Record("event-reminder", "Event reminder due.", new { reminder.EventId, reminder.Starts, tell });
                if (tell)
                {
                    EventReminderDue?.Invoke(this, reminder);
                }

                EventRemindersChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private async Task ForgetReminderOnGridAsync(SecondLifeClient client, uint eventId)
        {
            try
            {
                await client.Directory.SetEventNotificationAsync(eventId, add: false, _sessionLifetime.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException or IOException)
            {
                // The grid sends it again at the next sign-in, and it is dropped then
                DiagnosticsHub.Record("event-reminder", "The grid was not told that a reminder is done.", new { eventId, error = exception.Message });
            }
        }

        /// <summary>Teleports to where an event takes place.</summary>
        public async Task TeleportToEventAsync(uint eventId)
        {
            if (Client is not { } client)
            {
                return;
            }

            StopResidentPursuitForManualMovement();
            var info = await client.Directory.GetEventInfoAsync(eventId, _sessionLifetime.Token).ConfigureAwait(true);
            Announcer.Announce($"Teleporting to {info.Name}…", AnnouncementPriority.Polite);
            var position = new Vector3(
                (float)(info.GlobalX - (Math.Floor(info.GlobalX / 256) * 256)),
                (float)(info.GlobalY - (Math.Floor(info.GlobalY / 256) * 256)),
                (float)Math.Max(0, info.GlobalZ));
            var entered = await client.Teleport
                .ToRegionAsync(RegionsClient.HandleFromGlobal(info.GlobalX, info.GlobalY), position, Vector3.UnitX, _sessionLifetime.Token)
                .ConfigureAwait(true);
            Announcer.Announce($"Arrived in {RlvLocationText(entered.Name)}.", AnnouncementPriority.Polite);
        }
    }
}
