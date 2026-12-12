using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises TeleportCancel: a remote teleport starts and is cancelled by the caller token before TeleportFinish.
    /// The client must throw OperationCanceledException, publish RemoteTeleportCancelledEvent carrying
    /// TeleportCancelledByCaller, and leave the avatar in the origin region — confirmed by the second bot observing the
    /// owner move again inside the same region.
    /// </summary>
    internal static class TeleportCancelChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var origin = owner.Regions.Current ?? throw new LiveCheckException("TeleportCancelOriginNotReady");
            var destination = await owner.Map.GetRegionAsync("Omidyar", token);
            if (destination.Exists == false || destination.RegionHandle == origin.Handle)
            {
                throw new LiveCheckException("TeleportCancelDestinationMissing");
            }

            using var cancellations = owner.Subscribe<RemoteTeleportCancelledEvent>();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            var teleport = owner.Teleport.ToRegionAsync(destination.RegionHandle, new Vector3(128, 128, 25), new Vector3(0, 1, 0), cts.Token);
            await Task.Delay(TimeSpan.FromMilliseconds(150), token);
            cts.Cancel();
            try
            {
                await teleport;
                throw new LiveCheckException("TeleportCompletedBeforeCancel");
            }
            catch (OperationCanceledException)
            {
            }

            var cancelledEvent = false;
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
            {
                try
                {
                    await using var reader = cancellations.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    while (await reader.MoveNextAsync() == true)
                    {
                        if (reader.Current.DestinationHandle == destination.RegionHandle
                            && reader.Current.Code == "TeleportCancelledByCaller")
                        {
                            cancelledEvent = true;
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
                {
                }
            }

            if (cancelledEvent == false)
            {
                throw new LiveCheckException("TeleportCancelEventNotObserved");
            }

            await Task.Delay(TimeSpan.FromSeconds(2), token);
            if (owner.Regions.Current?.Handle != origin.Handle || owner.Avatar.Location?.RegionHandle != origin.Handle)
            {
                throw new LiveCheckException("TeleportCancelChangedRegion");
            }

            // The peer must still see the owner inside the origin region: move a little and watch the observer's feed.
            using var changes = observer.Subscribe<AvatarChangedEvent>();
            await owner.Movement.PulseAsync(MovementControls.Forward, TimeSpan.FromMilliseconds(300), token);
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
            {
                await using var reader = changes.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                try
                {
                    while (await reader.MoveNextAsync() == true)
                    {
                        if (reader.Current.Change != SceneChange.Removed
                            && reader.Current.Entity.Id == owner.Avatar.Id
                            && reader.Current.Entity.ParentLocalId == 0
                            && reader.Current.Entity.Position is { } position
                            && position.X is >= 0 and < 256
                            && position.Y is >= 0 and < 256)
                        {
                            Console.WriteLine(JsonSerializer.Serialize(new
                            {
                                kind = "teleport-cancel",
                                code = "OwnerStayedInOriginRegion",
                                destination = destination.RegionHandle,
                                origin = origin.Handle,
                                observedPosition = position.ToString(),
                            }));
                            return;
                        }
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
                {
                }
            }

            throw new LiveCheckException("PeerDidNotObserveOwnerInOrigin");
        }
    }
}
