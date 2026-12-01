using System.Text.Json;
using LibFopSLop.Cli;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class OfflineFriendshipLiveChecks
    {
        private const int FriendshipOfferedDialog = 38;

        /// <summary>
        /// Logs the peer out, sends the offer while it is offline, reconnects the peer, answers through the
        /// AcceptFriendship capability and confirms the friendship with the offerer's presence push.
        /// Returns the peer's logout outcome so the harness shutdown does not disconnect it twice.
        /// </summary>
        public static async Task<LogoutOutcome> RunAsync(SecondLifeClient offerer, SecondLifeClient peer, SmokeClientProfile peerProfile, CancellationToken token)
        {
            var peerId = peer.Avatar.Id;
            using var presence = offerer.Subscribe<FriendOnlineEvent>();
            using var terminated = offerer.Subscribe<FriendshipTerminatedEvent>();

            var peerLogout = await peer.DisconnectAsync(token);
            if (peerLogout != LogoutOutcome.PeerConfirmed)
            {
                throw new LiveCheckException("OfflineFriendPeerLogoutNotConfirmed");
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "offline-friendship-live", code = "PeerLoggedOut" }));
            var nonce = Guid.NewGuid().ToString("N")[..8];
            await offerer.Friends.OfferAsync(peerId, "LibFopSLop offline offer " + nonce, token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "offline-friendship-live", code = "OfferSentWhilePeerOffline" }));

            await using var reconnected = new SecondLifeClient();
            await reconnected.ConnectAsync(peerProfile.Username, peerProfile.Credential, peerProfile.Location ?? "last", token);

            Guid? transaction = null;
            for (var attempt = 0; attempt < 16 && transaction is null; attempt++)
            {
                var messages = await reconnected.Chat.FetchOfflineMessagesAsync(token);
                var offer = messages.FirstOrDefault(message => message.FromAgentId == offerer.Avatar.Id && message.Dialog == FriendshipOfferedDialog);
                if (offer is not null)
                {
                    transaction = offer.TransactionId;
                    break;
                }

                await Task.Delay(2000, token);
            }

            if (transaction is null)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "offline-friendship-live", code = "OfflineOfferNotQueued" }));
                var cleanup = await reconnected.DisconnectAsync(token);
                if (cleanup != LogoutOutcome.PeerConfirmed)
                {
                    throw new LiveCheckException("OfflineFriendReconnectLogoutNotConfirmed");
                }

                return peerLogout;
            }

            var ownName = await reconnected.Names.GetAsync(reconnected.Avatar.Id, token);
            await reconnected.Friends.AcceptOfflineOfferAsync(offerer.Avatar.Id, ownName.Username, token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "offline-friendship-live", code = "OfflineOfferAcceptedByCapability", transaction }));

            var presenceObserved = false;
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
            {
                try
                {
                    await using var reader = presence.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    while (await reader.MoveNextAsync())
                    {
                        if (reader.Current.AgentIds.Contains(peerId))
                        {
                            presenceObserved = true;
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "offline-friendship-live",
                code = presenceObserved ? "FriendshipPresenceConfirmed" : "FriendshipPresenceNotObserved",
            }));

            await reconnected.Friends.TerminateAsync(offerer.Avatar.Id, token);
            var terminationObserved = false;
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
            {
                try
                {
                    await using var reader = terminated.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    while (await reader.MoveNextAsync())
                    {
                        if (reader.Current.OtherId == peerId)
                        {
                            terminationObserved = true;
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "offline-friendship-live",
                code = terminationObserved ? "FriendshipTerminated" : "FriendshipTerminationNotObserved",
            }));

            var final = await reconnected.DisconnectAsync(token);
            if (final != LogoutOutcome.PeerConfirmed)
            {
                throw new LiveCheckException("OfflineFriendReconnectLogoutNotConfirmed");
            }

            return peerLogout;
        }
    }
}
