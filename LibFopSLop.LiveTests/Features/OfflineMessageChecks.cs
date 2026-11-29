using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class OfflineMessageChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            using var events = owner.Subscribe<OfflineMessageReceivedEvent>();
            var retrieval = await owner.Chat.RetrieveOfflineMessagesAsync(cancellationToken: token);
            var messages = retrieval.Messages;
            foreach (var message in messages)
            {
                if (message.FromAgentId == Guid.Empty || message.ToAgentId != owner.Avatar.Id || message.Message.Length == 0)
                {
                    throw new LiveCheckException("OfflineMessageFieldsIncomplete");
                }
            }

            var peer = await observer.Chat.FetchOfflineMessagesAsync(token);
            if (peer.Any(message => message.ToAgentId != observer.Avatar.Id) == true)
            {
                throw new LiveCheckException("OfflineMessageRecipientMismatch");
            }

            await owner.Chat.RequestLegacyOfflineMessagesAsync(token);
            await observer.Chat.RequestLegacyOfflineMessagesAsync(token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "offline-messages",
                code = "OfflineRequestChosenAndLegacyRequestAccepted",
                retrievalMethod = retrieval.Method,
                fallbackReason = retrieval.FallbackReason,
                ownerMessages = messages.Count,
                peerMessages = peer.Count,
                sampleDialog = messages.Count > 0 ? messages[0].Dialog : (int?)null,
            }));
        }
    }
}
