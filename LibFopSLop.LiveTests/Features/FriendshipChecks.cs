using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class FriendshipChecks
    {
        public static async Task RunAsync(SecondLifeClient offerer, SecondLifeClient recipient, CancellationToken token)
        {
            using var accepted = offerer.Subscribe<FriendshipAcceptedEvent>();
            using var online = offerer.Subscribe<FriendOnlineEvent>();
            using var terminated = recipient.Subscribe<FriendshipTerminatedEvent>();
            using var offers = recipient.Subscribe<FriendshipOfferEvent>();

            await offerer.Friends.OfferAsync(recipient.Avatar.Id, "LibFopSLop friendship check", token);
            var offer = await WaitAsync(offers, token, 30, item => true) ?? throw new LiveCheckException("FriendshipOfferNotReceived");
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "friendship",
                code = "FriendshipOfferReceived",
                sender = offer.SenderId,
                transaction = offer.TransactionId,
            }));

            await recipient.Friends.RespondToOfferAsync(offer.TransactionId, accept: true, cancellationToken: token);

            // The accepting peer confirms through the ImprovedInstantMessage reply; presence is a separate server push.
            var confirmation = await WaitAsync(accepted, token, 40, item => item.SenderId == recipient.Avatar.Id)
                ?? throw new LiveCheckException("FriendshipConfirmationNotReceived");
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "friendship",
                code = "FriendshipAccepted",
                sender = confirmation.SenderId,
                name = confirmation.SenderName,
            }));

            var presence = await WaitAsync(online, token, 20, item => item.AgentIds.Contains(recipient.Avatar.Id));
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "friendship",
                code = presence is null ? "OnlineNotificationNotObserved" : "OnlineNotificationReceived",
                ids = presence?.AgentIds,
            }));

            await offerer.Friends.TerminateAsync(recipient.Avatar.Id, token);
            var ended = await WaitAsync(terminated, token, 30, item => true);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "friendship",
                code = ended is null ? "FriendshipTerminationNotReceived" : "FriendshipTerminated",
                other = ended?.OtherId,
                expectedOther = offerer.Avatar.Id,
            }));
            if (ended is null)
            {
                throw new LiveCheckException("FriendshipTerminationNotReceived");
            }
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
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            return null;
        }
    }
}