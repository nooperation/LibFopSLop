using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises TrackAgent and FindAgent. Two bots become friends, the target grants map rights (bit 2), and the
    /// tracker calls Friends.TrackAsync — which queues FindAgent followed by TrackAgent. The FindAgent reply must
    /// arrive as a FriendLocationEvent matching the target's region origin plus local position. The friendship is
    /// terminated afterwards. The viewer's 29.7-second FindAgent refresh is left to the caller.
    /// </summary>
    internal static class FriendTrackingChecks
    {
        public static async Task RunAsync(SecondLifeClient tracker, SecondLifeClient target, CancellationToken token)
        {
            using var accepted = tracker.Subscribe<FriendshipAcceptedEvent>();
            using var offers = target.Subscribe<FriendshipOfferEvent>();
            using var rights = tracker.Subscribe<FriendRightsChangedEvent>();
            using var terminated = target.Subscribe<FriendshipTerminatedEvent>();

            await tracker.Friends.OfferAsync(target.Avatar.Id, "LibFopSLop tracking check", token);
            var offer = await WaitAsync(offers, token, 30, _ => true) ?? throw new LiveCheckException("TrackingOfferNotReceived");
            await target.Friends.RespondToOfferAsync(offer.TransactionId, accept: true, cancellationToken: token);
            _ = await WaitAsync(accepted, token, 40, item => item.SenderId == target.Avatar.Id)
                ?? throw new LiveCheckException("TrackingFriendshipNotAccepted");

            // The tracked resident must grant map rights (online 1, map 2, modify 4) to the tracker.
            await target.Friends.GrantRightsAsync(tracker.Avatar.Id, 7, token);
            _ = await WaitAsync(rights, token, 20, item => item.AgentId == target.Avatar.Id && (item.NewRightsFrom & 2u) != 0)
                ?? throw new LiveCheckException("TrackingMapRightsNotObserved");

            var location = target.Avatar.Location ?? throw new LiveCheckException("TrackingTargetLocationMissing");
            var expectedX = (double)(location.RegionHandle >> 32) + location.Position.X;
            var expectedY = (double)(uint)location.RegionHandle + location.Position.Y;

            using var fixes = tracker.Subscribe<FriendLocationEvent>();
            await tracker.Friends.TrackAsync(target.Avatar.Id, token);
            var fix = await WaitAsync(fixes, token, 40, item => item.PreyId == target.Avatar.Id)
                ?? throw new LiveCheckException("FindAgentLocationNotObserved");
            var distance = Math.Sqrt((fix.GlobalX - expectedX) * (fix.GlobalX - expectedX) + (fix.GlobalY - expectedY) * (fix.GlobalY - expectedY));
            if (distance > 10)
            {
                throw new LiveCheckException("FindAgentLocationMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "friend-tracking",
                code = "TrackAgentAndFindAgentLocationConfirmed",
                prey = fix.PreyId,
                globalX = fix.GlobalX,
                globalY = fix.GlobalY,
                expectedX,
                expectedY,
                distance = Math.Round(distance, 1),
            }));

            await tracker.Friends.UntrackAsync(token);
            await tracker.Friends.TerminateAsync(target.Avatar.Id, token);
            _ = await WaitAsync(terminated, token, 30, item => item.OtherId == tracker.Avatar.Id)
                ?? throw new LiveCheckException("TrackingFriendshipNotTerminated");
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "friend-tracking", code = "TrackingClearedAndFriendshipTerminated" }));
        }

        private static async Task<T?> WaitAsync<T>(EventSubscription<T> reader, CancellationToken token, int seconds, Func<T, bool> match)
            where T : ClientEvent
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await using var enumerator = reader.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                while (await enumerator.MoveNextAsync())
                {
                    if (match(enumerator.Current))
                    {
                        return enumerator.Current;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
            {
            }

            return null;
        }
    }
}
