using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Tests;

public sealed class EventRemindersTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 20, 0, 0, TimeSpan.Zero);

    private static EventReminder In(uint id, double minutes) => new(id, $"Event {id}", "text", Now.AddMinutes(minutes));

    [Fact]
    public void AReminderComesFiveMinutesAheadAndOnlyOnce()
    {
        var reminders = new EventReminders();
        reminders.Add(In(1, 30));
        reminders.Add(In(2, 10));

        Assert.Equal([2u, 1u], reminders.Upcoming.Select(static reminder => reminder.EventId));
        Assert.Empty(reminders.TakeDue(Now));
        var (reminder, tell) = Assert.Single(reminders.TakeDue(Now.AddMinutes(5.5)));
        Assert.Equal((2u, true), (reminder.EventId, tell));
        Assert.Empty(reminders.TakeDue(Now.AddMinutes(6)));
        Assert.False(reminders.Contains(2));
        Assert.True(reminders.Contains(1));
    }

    [Fact]
    public void AnEventLongPastIsDroppedQuietly()
    {
        var reminders = new EventReminders();
        reminders.Load([
            new LoginEventNotification(7, "Old", "text", (uint)Now.AddHours(-3).ToUnixTimeSeconds()),
            new LoginEventNotification(8, "Running", "text", (uint)Now.AddMinutes(-20).ToUnixTimeSeconds())]);

        Assert.Equal([(7u, false), (8u, true)], reminders.TakeDue(Now).Select(static due => (due.Reminder.EventId, due.Tell)));
        Assert.Empty(reminders.Upcoming);
    }

    [Fact]
    public void ANewListReplacesTheOldOne()
    {
        var reminders = new EventReminders();
        reminders.Add(In(1, 30));
        reminders.Load([]);

        Assert.Empty(reminders.Upcoming);
        Assert.False(reminders.Remove(1));
    }
}
