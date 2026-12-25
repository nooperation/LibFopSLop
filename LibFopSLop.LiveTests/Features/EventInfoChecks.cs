using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class EventInfoChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, CancellationToken token)
        {
            IReadOnlyList<DirectoryEvent> events;
            try
            {
                events = await owner.Directory.FindEventsAsync("music", "u", 0, cancellationToken: token).WaitAsync(TimeSpan.FromSeconds(25), token);
            }
            catch (Exception error) when (error is ObjectException or TimeoutException)
            {
                events = Array.Empty<DirectoryEvent>();
            }

            var candidate = events.FirstOrDefault(item => item.EventId != 0);
            if (candidate is null)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "event-info",
                    code = "EventSearchReturnedNoIds",
                    eventsFound = events.Count,
                }));
                return;
            }

            string code;
            DirectoryEventInfo? info = null;
            try
            {
                info = await owner.Directory.GetEventInfoAsync(candidate.EventId, token).WaitAsync(TimeSpan.FromSeconds(25), token);
                code = info.EventId == candidate.EventId ? "EventInfoMatched" : "EventInfoMismatch";
            }
            catch (Exception error) when (error is ObjectException or TimeoutException)
            {
                code = "EventInfoNotAnswered";
            }

            // The notification pair has no reply, so it only confirms the sends do not disturb the session.
            var notification = "EventNotificationUntested";
            try
            {
                await owner.Directory.SetEventNotificationAsync(candidate.EventId, add: true, token);
                await owner.Directory.SetEventNotificationAsync(candidate.EventId, add: false, token);
                notification = "EventNotificationSent";
            }
            catch (ObjectException)
            {
                notification = "EventNotificationFailed";
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "event-info",
                code,
                eventsFound = events.Count,
                eventId = candidate.EventId,
                searchName = candidate.Name,
                name = info?.Name,
                creator = info?.Creator,
                simName = info?.SimName,
                duration = info?.Duration,
                notification,
            }));
        }
    }
}
