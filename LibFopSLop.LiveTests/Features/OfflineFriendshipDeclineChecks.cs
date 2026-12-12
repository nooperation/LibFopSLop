using System.Text.Json;
using LibFopSLop.Cli;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class OfflineFriendshipDeclineChecks
    {
        private const int FriendshipOfferedDialog = 38;

        /// <summary>
        /// Queues an offer while the peer is logged out, reconnects the peer, confirms the offer arrived in offline
        /// storage, then declines it through the DeclineFriendship capability (llfloaterfriends.cpp / the viewer's
        /// offline friendship branch). No friendship may appear in either buddy roster. Returns the peer's first
        /// logout outcome so the harness shutdown does not disconnect the original client twice.
        /// </summary>
        public static async Task<LogoutOutcome> RunAsync(SecondLifeClient offerer, SecondLifeClient peer, SmokeClientProfile peerProfile, CancellationToken token)
        {
            var peerId = peer.Avatar.Id;
            if (offerer.Friends.Buddies.Any(buddy => buddy.AgentId == peerId))
            {
                throw new LiveCheckException("DeclineProbeBotsAlreadyFriends");
            }

            var peerLogout = await peer.DisconnectAsync(token);
            if (peerLogout != LogoutOutcome.PeerConfirmed)
            {
                throw new LiveCheckException("DeclineProbePeerLogoutNotConfirmed");
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "offline-friendship-decline", code = "PeerLoggedOut" }));
            // Let the simulator observe the logout before the offer is sent; an offer racing the logout can be
            // delivered to the dead circuit instead of offline storage.
            await Task.Delay(TimeSpan.FromSeconds(8), token);
            var nonce = Guid.NewGuid().ToString("N")[..8];
            await offerer.Friends.OfferAsync(peerId, "LibFopSLop decline probe " + nonce, token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "offline-friendship-decline", code = "OfferSentWhilePeerOffline" }));

            await using var reconnected = new SecondLifeClient();
            await reconnected.ConnectAsync(peerProfile.Username, peerProfile.Credential, peerProfile.Location ?? "last", token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "offline-friendship-decline", code = "PeerReconnected" }));

            var queued = false;
            IReadOnlyList<OfflineMessage> seen = Array.Empty<OfflineMessage>();
            for (var attempt = 0; attempt < 16 && queued == false; attempt++)
            {
                try
                {
                    seen = await reconnected.Chat.FetchOfflineMessagesAsync(token);
                }
                catch (Exception error) when (error is RegionException or GridException)
                {
                    // The reconnected region may not have published its capabilities yet on the first polls.
                    seen = Array.Empty<OfflineMessage>();
                }

                queued = seen.Any(message => message.FromAgentId == offerer.Avatar.Id && message.Dialog == FriendshipOfferedDialog);
                if (queued == false)
                {
                    await Task.Delay(2000, token);
                }
            }

            if (queued == false)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "offline-friendship-decline",
                    code = "OfflineOfferNotQueued",
                    messages = seen.Select(message => new { message.FromAgentId, message.Dialog, message.TransactionId }),
                }));
                var cleanup = await reconnected.DisconnectAsync(token);
                if (cleanup != LogoutOutcome.PeerConfirmed)
                {
                    throw new LiveCheckException("DeclineProbeLogoutNotConfirmed");
                }

                throw new LiveCheckException("OfflineOfferNotQueued");
            }

            await reconnected.Friends.DeclineOfflineOfferAsync(offerer.Avatar.Id, token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "offline-friendship-decline", code = "OfflineOfferDeclinedByCapability" }));

            // Give any server-side roster push a moment, then require both sides to have no friendship.
            await Task.Delay(TimeSpan.FromSeconds(3), token);
            if (offerer.Friends.Buddies.Any(buddy => buddy.AgentId == peerId))
            {
                throw new LiveCheckException("FriendshipFormedOnOffererAfterDecline");
            }

            if (reconnected.Friends.Buddies.Any(buddy => buddy.AgentId == offerer.Avatar.Id))
            {
                throw new LiveCheckException("FriendshipFormedOnPeerAfterDecline");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "offline-friendship-decline",
                code = "DeclinedOfferFormedNoFriendship",
                offererBuddies = offerer.Friends.Buddies.Count,
                peerBuddies = reconnected.Friends.Buddies.Count,
            }));

            var final = await reconnected.DisconnectAsync(token);
            if (final != LogoutOutcome.PeerConfirmed)
            {
                throw new LiveCheckException("DeclineProbeLogoutNotConfirmed");
            }

            return peerLogout;
        }
    }
}
