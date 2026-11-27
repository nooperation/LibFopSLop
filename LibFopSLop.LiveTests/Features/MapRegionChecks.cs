using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class MapRegionChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient second, EventSubscription<RegionEnteredEvent> regions, CancellationToken token)
        {
            await using var reader = regions.ReadAllAsync(token).GetAsyncEnumerator(token);
            if (await reader.MoveNextAsync() == false)
            {
                throw new LiveCheckException("MapRegionHandshakeUnavailable");
            }

            var entered = reader.Current;
            var firstLookup = await LookupAsync(first, entered.Name, token);
            var secondLookup = await LookupAsync(second, entered.Name, token);
            if (firstLookup.RegionHandle != entered.RegionHandle
                || secondLookup.RegionHandle != entered.RegionHandle
                || string.Equals(firstLookup.Name, entered.Name, StringComparison.OrdinalIgnoreCase) == false
                || string.Equals(secondLookup.Name, entered.Name, StringComparison.OrdinalIgnoreCase) == false)
            {
                throw new LiveCheckException("NamedRegionMapHandshakeMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "map-region", code = "BothNamedLookupsMatchLiveHandshake", name = entered.Name, handle = entered.RegionHandle }));
        }

        private static async Task<MapRegion> LookupAsync(SecondLifeClient client, string name, CancellationToken token)
        {
            using var replies = client.Subscribe<MapRegionsEvent>();
            try
            {
                return await client.Map.GetRegionAsync(name, token);
            }
            catch (MapException error) when (error.Code == "MapRegionIdentityAmbiguous")
            {
                await foreach (var reply in replies.ReadAllAsync(token))
                {
                    if (reply.Flags == 2 && reply.Regions.Any(region => string.Equals(region.Name, name, StringComparison.OrdinalIgnoreCase)) == true)
                    {
                        var matching = reply.Regions.Where(region => string.Equals(region.Name, name, StringComparison.OrdinalIgnoreCase)).Select(region => new { region.Name, region.X, region.Y, region.Access });
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "map-region-diagnostic", code = error.Code, rows = matching }));
                        break;
                    }
                }
                throw;
            }
        }
    }
}
