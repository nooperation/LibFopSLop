using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.LiveTests.Features
{
    internal static class DirectorySearchChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var name = await owner.Names.GetAsync(observer.Avatar.Id, token);
            var query = string.IsNullOrWhiteSpace(name.Username) ? "Sandbox" : name.Username;
            // The legacy directory datasource may be retired, so both a reply and a timeout are informative outcomes.
            var code = "LegacyDirectoryNotAnswered";
            var people = 0;
            try
            {
                var found = await owner.Directory.FindPeopleAsync(query, cancellationToken: token).WaitAsync(TimeSpan.FromSeconds(25), token);
                people = found.Count;
                code = found.Any(item => item.AgentId == observer.Avatar.Id) ? "LegacyDirectoryFoundObserver" : "LegacyDirectoryAnswered";
            }
            catch (Exception error) when (error is ObjectException or TimeoutException)
            {
                code = "LegacyDirectoryNotAnswered";
            }

            var groupsCode = "LegacyDirectoryGroupsNotAnswered";
            var groups = 0;
            try
            {
                var found = await owner.Directory.FindGroupsAsync("Bad Coders", cancellationToken: token).WaitAsync(TimeSpan.FromSeconds(25), token);
                groups = found.Count;
                groupsCode = "LegacyDirectoryGroupsAnswered";
            }
            catch (Exception error) when (error is ObjectException or TimeoutException)
            {
                groupsCode = "LegacyDirectoryGroupsNotAnswered";
            }

            var placesCode = "LegacyDirectoryPlacesNotAnswered";
            var places = 0;
            string? placeName = null;
            try
            {
                var found = await owner.Directory.FindPlacesAsync("Sandbox", cancellationToken: token).WaitAsync(TimeSpan.FromSeconds(25), token);
                places = found.Count;
                placeName = found.FirstOrDefault()?.Name;
                placesCode = "LegacyDirectoryPlacesAnswered";
            }
            catch (Exception error) when (error is ObjectException or TimeoutException)
            {
                placesCode = "LegacyDirectoryPlacesNotAnswered";
            }

            var landCode = "LegacyDirectoryLandNotAnswered";
            var land = 0;
            string? landName = null;
            try
            {
                var found = await owner.Directory.FindLandAsync(DirLandSearchType.Mainland, cancellationToken: token).WaitAsync(TimeSpan.FromSeconds(25), token);
                land = found.Count;
                landName = found.FirstOrDefault()?.Name;
                landCode = "LegacyDirectoryLandAnswered";
            }
            catch (Exception error) when (error is ObjectException or TimeoutException)
            {
                landCode = "LegacyDirectoryLandNotAnswered";
            }

            var eventsCode = "LegacyDirectoryEventsNotAnswered";
            var events = 0;
            string? eventName = null;
            try
            {
                var found = await owner.Directory.FindEventsAsync("0|music", cancellationToken: token).WaitAsync(TimeSpan.FromSeconds(25), token);
                events = found.Count;
                eventName = found.FirstOrDefault()?.Name;
                eventsCode = "LegacyDirectoryEventsAnswered";
            }
            catch (Exception error) when (error is ObjectException or TimeoutException)
            {
                eventsCode = "LegacyDirectoryEventsNotAnswered";
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "directory-search",
                code,
                query,
                peopleFound = people,
                groupsCode,
                groupsFound = groups,
                placesCode,
                placesFound = places,
                placeName,
                landCode,
                landFound = land,
                landName,
                eventsCode,
                eventsFound = events,
                eventName,
            }));
        }
    }
}
