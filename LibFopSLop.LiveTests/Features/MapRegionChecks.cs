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

            var byHandle = await first.Map.GetRegionByHandleAsync(entered.RegionHandle, token);
            if (byHandle is null || byHandle.RegionHandle != entered.RegionHandle
                || string.Equals(byHandle.Name, entered.Name, StringComparison.OrdinalIgnoreCase) == false)
            {
                throw new LiveCheckException("MapBlockHandleLookupMismatch");
            }

            var gridX = checked((ushort)((uint)(entered.RegionHandle >> 32) / 256u));
            var gridY = checked((ushort)((uint)(entered.RegionHandle & 0xFFFFFFFFu) / 256u));
            var block = await first.Map.GetRegionsAsync(gridX, gridY, gridX, gridY, token);
            var blockMatch = block.FirstOrDefault(region => region.RegionHandle == entered.RegionHandle);
            if (blockMatch is null || string.Equals(blockMatch.Name, entered.Name, StringComparison.OrdinalIgnoreCase) == false)
            {
                throw new LiveCheckException("MapBlockRangeLookupMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "map-region",
                code = "NamedBlockAndHandleLookupsMatchLiveHandshake",
                name = entered.Name,
                handle = entered.RegionHandle,
                blockRows = block.Count,
            }));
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
