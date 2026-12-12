using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises TeleportFailed with an unreachable destination: a handle offset far into empty grid space must make
    /// the simulator answer TeleportFailed (RemoteTeleportException with the server reason), publish the
    /// RemoteTeleportCancelledEvent, and leave the client in its origin region.
    /// </summary>
    internal static class TeleportFailedChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, CancellationToken token)
        {
            var origin = owner.Regions.Current ?? throw new LiveCheckException("TeleportFailedOriginNotReady");
            const ulong Cells = 4096;
            var invalid = (((origin.Handle >> 32) + Cells * 256) << 32) | ((origin.Handle & 0xFFFFFFFFUL) + Cells * 256);
            using var cancellations = owner.Subscribe<RemoteTeleportCancelledEvent>();

            RemoteTeleportException? failure = null;
            try
            {
                await owner.Teleport.ToRegionAsync(invalid, new Vector3(128, 128, 25), new Vector3(0, 1, 0), token);
                throw new LiveCheckException("TeleportToEmptyGridSpaceSucceeded");
            }
            catch (RemoteTeleportException error)
            {
                failure = error;
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "teleport-failed",
                code = "SimulatorReportedTeleportFailed",
                destination = invalid,
                error = failure.Code,
                reason = failure.Detail,
                alertId = failure.AlertId,
                regionName = failure.RegionName,
            }));

            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
            {
                try
                {
                    await using var reader = cancellations.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    while (await reader.MoveNextAsync() == true)
                    {
                        if (reader.Current.DestinationHandle == invalid && reader.Current.Code == "TeleportFailed")
                        {
                            Console.WriteLine(JsonSerializer.Serialize(new
                            {
                                kind = "teleport-failed",
                                code = "CancellationEventPublished",
                                destination = reader.Current.DestinationHandle,
                            }));
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
                {
                    throw new LiveCheckException("TeleportFailureEventNotObserved");
                }
            }

            if (owner.Regions.Current?.Handle != origin.Handle || owner.Avatar.Location?.RegionHandle != origin.Handle)
            {
                throw new LiveCheckException("TeleportFailureChangedRegion");
            }
        }
    }
}
