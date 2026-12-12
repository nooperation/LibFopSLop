using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises TeleportLureRequest: bot B offers a lure to A, A receives the offer with its transaction id, accepts
    /// with Teleport.ToLureAsync, and lands at B's position. The same-region lure completes through TeleportLocal,
    /// reported by the remote-teleport pump as a RegionEnteredEvent; B confirms A's arrival position.
    /// </summary>
    internal static class TeleportLureChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient peer, CancellationToken token)
        {
            var origin = owner.Regions.Current ?? throw new LiveCheckException("LureTeleportOriginNotReady");
            var peerPosition = peer.Avatar.Location?.Position ?? throw new LiveCheckException("LurePeerPositionMissing");
            using var lures = owner.Subscribe<TeleportMessageEvent>();
            using var arrivals = peer.Subscribe<AvatarChangedEvent>();

            await peer.Teleport.OfferAsync(owner.Avatar.Id, "LibFopSLop lure check", token);
            TeleportMessageEvent? offer = null;
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
            {
                try
                {
                    await using var reader = lures.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    while (await reader.MoveNextAsync() == true)
                    {
                        if (reader.Current.Kind == TeleportMessageKind.Offer && reader.Current.SenderId == peer.Avatar.Id)
                        {
                            offer = reader.Current;
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
                {
                }
            }

            if (offer is null)
            {
                throw new LiveCheckException("TeleportLureOfferNotReceived");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "teleport-lure",
                code = "LureOfferReceived",
                transaction = offer.TransactionId,
                regionHandle = offer.RegionHandle,
                regionPosition = offer.RegionPosition?.ToString(),
            }));

            var arrival = await owner.Teleport.ToLureAsync(offer.TransactionId, token);
            if (arrival.RegionHandle != origin.Handle)
            {
                throw new LiveCheckException("TeleportLureWrongRegion");
            }

            var landed = owner.Avatar.Location ?? throw new LiveCheckException("TeleportLureArrivalMissing");
            var distance = Vector3.Distance(landed.Position, peerPosition);
            if (distance > 3)
            {
                throw new LiveCheckException("TeleportLurePositionMismatch");
            }

            var peerSaw = false;
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
            {
                await using var reader = arrivals.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                try
                {
                    while (await reader.MoveNextAsync() == true)
                    {
                        if (reader.Current.Change != SceneChange.Removed
                            && reader.Current.Entity.Id == owner.Avatar.Id
                            && reader.Current.Entity.ParentLocalId == 0
                            && reader.Current.Entity.Position is { } position
                            && Vector3.Distance(position, peerPosition) <= 3)
                        {
                            peerSaw = true;
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
                {
                }
            }

            if (peerSaw == false)
            {
                throw new LiveCheckException("TeleportLureNotObservedByPeer");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "teleport-lure",
                code = "LureTeleportArrivedNearPeer",
                position = landed.Position.ToString(),
                peer = peerPosition.ToString(),
                distance = Math.Round(distance, 2),
            }));
        }
    }
}
