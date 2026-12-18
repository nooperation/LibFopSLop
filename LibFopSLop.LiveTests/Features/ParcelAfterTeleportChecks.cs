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
        public static async Task RunAsync(SecondLifeClient owner, CancellationToken token)
        {
            var steps = new List<object>();
            foreach (var region in new[] { "Ahern", "Dore", "Ahern" })
            {
                var destination = await owner.Map.GetRegionAsync(region, token);
                string teleport;
                try
                {
                    var entered = await owner.Teleport.ToRegionAsync(destination.RegionHandle, new Vector3(60, 60, 30), Vector3.UnitX, token);
                    teleport = "Arrived:" + entered.Name;
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    teleport = "Failed:" + error.GetType().Name + ":" + error.Message;
                }

                foreach (var delay in new[] { 0, 5 })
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
                    });
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "parcel-after-teleport", steps }));
        }
    }
}
