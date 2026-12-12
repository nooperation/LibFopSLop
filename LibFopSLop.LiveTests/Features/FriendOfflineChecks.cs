using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises OfflineNotification: two bots become friends, the peer logs out, and the tracker must receive a
    /// FriendOfflineEvent carrying the peer id and flip that buddy's Online flag while keeping it in the roster. The
    /// friendship is then terminated from the tracker and removed from its roster. Returns the peer's logout outcome
    /// so the harness shutdown does not disconnect the peer twice.
    /// </summary>
    internal static class FriendOfflineChecks
    {
        public static async Task<LogoutOutcome> RunAsync(SecondLifeClient tracker, SecondLifeClient peer, CancellationToken token)
        {
            using var accepted = tracker.Subscribe<FriendshipAcceptedEvent>();
            using var offers = peer.Subscribe<FriendshipOfferEvent>();
            using var offline = tracker.Subscribe<FriendOfflineEvent>();
            using var terminated = tracker.Subscribe<FriendshipTerminatedEvent>();

            await tracker.Friends.OfferAsync(peer.Avatar.Id, "LibFopSLop offline-presence check", token);
            var offer = await WaitAsync(offers, token, 30, _ => true)
                ?? throw new LiveCheckException("OfflineProbeOfferNotReceived");
            await peer.Friends.RespondToOfferAsync(offer.TransactionId, accept: true, cancellationToken: token);
            _ = await WaitAsync(accepted, token, 40, item => item.SenderId == peer.Avatar.Id)
                ?? throw new LiveCheckException("OfflineProbeFriendshipNotAccepted");
            if (tracker.Friends.Buddies.Any(buddy => buddy.AgentId == peer.Avatar.Id) == false)
            {
                throw new LiveCheckException("OfflineProbeBuddyMissing");
            }

            var peerId = peer.Avatar.Id;
            var logout = await peer.DisconnectAsync(token);
            if (logout != LogoutOutcome.PeerConfirmed)
            {
                throw new LiveCheckException("OfflineProbePeerLogoutNotConfirmed");
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "friend-offline", code = "PeerLoggedOut" }));
            var observed = await WaitAsync(offline, token, 40, item => item.AgentIds.Contains(peerId))
                ?? throw new LiveCheckException("FriendOfflineEventNotObserved");
            var buddy = tracker.Friends.Buddies.FirstOrDefault(candidate => candidate.AgentId == peerId);
            if (buddy is null || buddy.Online)
            {
                throw new LiveCheckException("BuddyStillOnlineAfterLogout");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "friend-offline",
                code = "FriendOfflineEventAndRosterApplied",
                ids = observed.AgentIds,
                online = buddy.Online,
            }));

            await tracker.Friends.TerminateAsync(peerId, token);
            _ = await WaitAsync(terminated, token, 30, item => item.OtherId == peerId)
                ?? throw new LiveCheckException("FriendshipTerminationNotObserved");
            if (tracker.Friends.Buddies.Any(candidate => candidate.AgentId == peerId))
            {
                throw new LiveCheckException("BuddyRosterNotCleanedUp");
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "friend-offline", code = "FriendshipCleanedUp" }));
            return logout;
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
