using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class OfflineFriendshipChecks
    {
        public static async Task RunAsync(SecondLifeClient offerer, SecondLifeClient recipient, CancellationToken token)
        {
            using var online = offerer.Subscribe<FriendOnlineEvent>();
            using var offers = recipient.Subscribe<FriendshipOfferEvent>();

            await offerer.Friends.OfferAsync(recipient.Avatar.Id, "LibFopSLop offline-friendship check", token);
            FriendshipOfferEvent? offer = null;
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
            {
                try
                {
                    await using var reader = offers.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    while (await reader.MoveNextAsync())
                    {
                        offer = reader.Current;
                        break;
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                }
            }

            if (offer is null)
            {
                throw new LiveCheckException("FriendshipOfferNotReceived");
            }

            // The capability is the offline branch; exercise it against the live service and report what it answers.
            try
            {
                var ownName = await recipient.Names.GetAsync(recipient.Avatar.Id, token);
                await recipient.Friends.AcceptOfflineOfferAsync(offerer.Avatar.Id, ownName.Username, token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "offline-friendship", code = "OfflineAcceptCapabilityAccepted" }));
            }
            catch (RegionException error)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "offline-friendship",
                    code = "OfflineAcceptCapabilityRejected",
                    error = error.Code,
                }));
                await recipient.Friends.RespondToOfferAsync(offer.TransactionId, accept: true, cancellationToken: token);
            }

            var presence = await WaitForPresenceAsync(online, recipient.Avatar.Id, token, 25);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "offline-friendship",
                code = presence ? "FriendshipPresenceConfirmed" : "FriendshipPresenceNotObserved",
            }));

            await recipient.Friends.TerminateAsync(offerer.Avatar.Id, token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "offline-friendship", code = "FriendshipTerminated" }));
        }

        private static async Task<bool> WaitForPresenceAsync(EventSubscription<FriendOnlineEvent> online, Guid agentId, CancellationToken token, int seconds)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await using var reader = online.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                while (await reader.MoveNextAsync())
                {
                    if (reader.Current.AgentIds.Contains(agentId))
                    {
                        return true;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            return false;
        }
    }
}
