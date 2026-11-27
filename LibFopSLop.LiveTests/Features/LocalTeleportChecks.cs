using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class LocalTeleportChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient second, EventSubscription<AvatarPositionEvent> positions, CancellationToken token)
        {
            using var observer = second.Subscribe<AvatarChangedEvent>();
            await using var reader = positions.ReadAllAsync(token).GetAsyncEnumerator(token);
            if (await reader.MoveNextAsync() == false)
            {
                throw new LiveCheckException("LocalTeleportInitialPositionMissing");
            }
            var origin = reader.Current.Position;
            var destination = origin + new Vector3(5, 0, 0);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                var arrival = await first.Movement.TeleportWithinRegionAsync(destination, cancellationToken: stop.Token);
                if (arrival.RegionHandle != reader.Current.RegionHandle || Vector3.Distance(arrival.Position, destination) > 2)
                {
                    throw new LiveCheckException("LocalTeleportDestinationMismatch");
                }
                await WaitForPositionAsync(observer, first.Avatar.Id, arrival.Position, stop.Token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "teleport-local", code = "PeerArrivalAndSecondBotPositionConfirmed" }));
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("LocalTeleportObserverTimeout");
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                var restored = await first.Movement.TeleportWithinRegionAsync(origin, cancellationToken: cleanup.Token);
                if (Vector3.Distance(restored.Position, origin) > 2)
                {
                    throw new LiveCheckException("LocalTeleportRestoreMismatch");
                }
                await WaitForPositionAsync(observer, first.Avatar.Id, restored.Position, cleanup.Token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "teleport-local", code = "OriginalPositionRestoredAndObserved" }));
            }
        }

        private static async Task WaitForPositionAsync(EventSubscription<AvatarChangedEvent> changes, Guid agentId, Vector3 position, CancellationToken token)
        {
            await foreach (var change in changes.ReadAllAsync(token))
            {
                if (change.Change != SceneChange.Removed && change.Entity.Id == agentId && change.Entity.ParentLocalId == 0
                    && change.Entity.Position is { } observed && Vector3.Distance(observed, position) < 2)
                {
                    return;
                }
            }
            throw new LiveCheckException("LocalTeleportObserverEnded");
        }
    }
}
