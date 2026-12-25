using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Agent-parcel reads after teleports between neighbouring regions: Ahern → Dore → Ahern. The return trip lands
    /// in a region that was a child circuit of Dore, which is where the viewer's parcel requests went unanswered.
    /// </summary>
    internal static class ParcelAfterTeleportChecks
    {
        public static readonly IReadOnlyList<string> NeighborRoute = ["Ahern", "Dore", "Ahern"];

        /// <summary>The regions are not neighbours, so the queue of the region left is abandoned, not kept as a child.</summary>
        public static readonly IReadOnlyList<string> FarRoute = ["Sandbox Island", "Dore", "Sandbox Island"];

        /// <summary>A region with neighbours, left and entered again while the simulators still remember the agent.</summary>
        public static readonly IReadOnlyList<string> FarAndBackRoute = ["Ahern", "Sandbox Island", "Ahern"];

        public static async Task RunAsync(SecondLifeClient owner, IReadOnlyList<string> route, CancellationToken token)
        {
            var steps = new List<object>();
            using var departures = owner.Subscribe<DepartedRegionClosedEvent>();
            _ = Task.Run(async () =>
            {
                await foreach (var departure in departures.ReadAllAsync(token))
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "departed", departure.RegionHandle, departure.Code, departure.ObjectsRestored, seconds = departure.After.TotalSeconds }));
                }
            }, token);
            foreach (var region in route)
            {
                var destination = await owner.Map.GetRegionAsync(region, token);
                string teleport;
                try
                {
                    var entered = await owner.Teleport.ToRegionAsync(destination.RegionHandle, region == "Sandbox Island" ? new Vector3(130, 126, 27) : new Vector3(60, 60, 30), Vector3.UnitX, token);
                    teleport = "Arrived:" + entered.Name;
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    teleport = "Failed:" + error.GetType().Name + ":" + error.Message;
                }

                foreach (var delay in new[] { 0, 5, 12 })
                {
                    await Task.Delay(TimeSpan.FromSeconds(delay), token);
                    var location = owner.Avatar.Location;
                    string parcel;
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(15));
                        var properties = await owner.Parcels.GetParcelAtAsync(location?.Position ?? new Vector3(60, 60, 30), timeout.Token);
                        parcel = "Received:" + properties.Name + "#" + properties.LocalId;
                    }
                    catch (Exception error) when (error is not OperationCanceledException || token.IsCancellationRequested == false)
                    {
                        parcel = "Failed:" + error.GetType().Name + ":" + error.Message;
                    }

                    steps.Add(new
                    {
                        region,
                        teleport,
                        delay,
                        locationRegion = location?.RegionHandle,
                        destination = destination.RegionHandle,
                        parcel,
                        // In-world roots of this region; a region that answers but never streams its scene shows none.
                        objects = owner.Objects.GetObserved().Count(entity => entity.RegionHandle == location?.RegionHandle && entity.ParentLocalId == 0),
                        neighbours = string.Join(' ', owner.Objects.GetObserved()
                            .Where(entity => entity.RegionHandle != location?.RegionHandle && entity.ParentLocalId == 0)
                            .GroupBy(entity => entity.RegionHandle)
                            .OrderBy(group => group.Key)
                            .Select(group => $"{group.Key:x}:{group.Count()}")),
                        nearest = owner.Objects.GetObserved()
                            .Where(entity => entity.RegionHandle == location?.RegionHandle && entity.ParentLocalId == 0)
                            .OrderBy(entity => Vector3.Distance(entity.Position ?? default, location?.Position ?? default))
                            .Take(8)
                            .Select(entity => $"{entity.Id.ToString("D")[..8]} {entity.LocalId} {entity.Position:F0}"),
                        position = location?.Position.ToString("F0"),
                        cacheProbes = owner.Objects.CachedRowsReceived,
                    });
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "parcel-after-teleport", steps }));
        }
    }
}
