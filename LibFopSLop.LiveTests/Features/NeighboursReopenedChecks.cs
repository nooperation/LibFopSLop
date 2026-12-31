using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// The phone's text only runs without neighbours. Closed and opened again before their simulators forget the agent, the
    /// regions around Ahern must have their objects again, and so must Dore when the agent goes there meanwhile.
    /// </summary>
    internal static class NeighboursReopenedChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var limit = client.MaximumNeighborRegions;
            await TeleportAsync(client, "Ahern", token);
            await ReportAsync(client, "opened", 25, token);
            client.MaximumNeighborRegions = 0;
            await ReportAsync(client, "closed", 10, token);
            client.MaximumNeighborRegions = limit;
            await ReportAsync(client, "opened again", 5, token);
            await ReportAsync(client, "opened again", 20, token);
            client.MaximumNeighborRegions = 0;
            await ReportAsync(client, "closed", 10, token);
            await TeleportAsync(client, "Dore", token);
            await ReportAsync(client, "in Dore, closed", 20, token);
            client.MaximumNeighborRegions = limit;
            await ReportAsync(client, "in Dore, opened again", 25, token);
            await ReportAsync(client, "in Dore, opened again", 25, token);
        }

        private static async Task TeleportAsync(SecondLifeClient client, string region, CancellationToken token)
        {
            var destination = await client.Map.GetRegionAsync(region, token);
            if (client.Avatar.Location?.RegionHandle != destination.RegionHandle)
            {
                await client.Teleport.ToRegionAsync(destination.RegionHandle, new Vector3(60, 60, 30), Vector3.UnitX, cancellationToken: token);
            }
        }

        private static async Task ReportAsync(SecondLifeClient client, string state, int seconds, CancellationToken token)
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds), token);
            var regions = client.Objects.GetObserved()
                .GroupBy(static item => item.RegionHandle)
                .OrderBy(static group => group.Key)
                .Select(static group => $"{group.Key >> 40},{(group.Key & 0xffffffff) >> 8}: {group.Count()}");
            var here = client.Avatar.Location?.RegionHandle ?? 0;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "neighbours-reopened",
                state,
                seconds,
                here = $"{here >> 40},{(here & 0xffffffff) >> 8}",
                objects = string.Join(" | ", regions),
            }));
        }
    }
}
