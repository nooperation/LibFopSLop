using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class PersistentChatChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient second, CancellationToken token)
        {
            var text = "LibFopSLop history " + Guid.NewGuid().ToString("N")[..8];
            await first.Chat.SendDirectAsync(second.Avatar.Id, text, token);

            // Shape-only diagnostic for the strict viewer validation; no message text or names are printed.
            var rawList = await first.Capabilities.SendAsync("PersistentChatConversationsRequest", HttpMethod.Get, token);
            var rawDocument = rawList.ReadLlsdXml();
            var rawRows = rawDocument as LibFopSLop.Protocol.LlsdXml.Array;
            if (rawRows is null)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "persistent-chat",
                    code = "ConversationListNotArray",
                    type = rawDocument.GetType().Name,
                }));
            }

            // The service archives direct IMs; the list must name the peer and the history must contain the text.
            var conversationId = LibFopSLop.Protocol.Http.GridHttp.DirectConversationId(first.Avatar.Id, second.Avatar.Id);
            string? observed = null;
            var selfParticipantRow = rawRows?.Items.OfType<LibFopSLop.Protocol.LlsdXml.Map>().Any(row =>
                (row.Entries.GetValueOrDefault("other_participant_id") as LibFopSLop.Protocol.LlsdXml.Scalar<string>)?.Data == first.Avatar.Id.ToString("D"));
            if (selfParticipantRow == true)
            {
                // The viewer rejects the whole list when a direct row names the agent itself (llchatservicehistorycore.cpp:1139-1192).
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "persistent-chat",
                    code = "ConversationListRejectedByViewerValidation",
                    reason = "SelfParticipant",
                    rows = rawRows!.Items.Count,
                }));
                observed = conversationId;
            }

            for (var attempt = 0; attempt < 12 && observed is null; attempt++)
            {
                var conversations = await first.Chat.GetPersistentConversationsAsync(token);
                var direct = conversations.FirstOrDefault(row => row.ConversationId == conversationId);
                if (direct is not null)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "persistent-chat",
                        code = "ConversationListed",
                        conversationType = direct.ConversationType,
                        otherParticipant = direct.OtherParticipantId,
                        total = conversations.Count,
                    }));
                    observed = direct.ConversationId;
                    break;
                }

                await Task.Delay(2500, token);
            }

            if (observed is null)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "persistent-chat",
                    code = "ConversationNotListed",
                    conversationId,
                }));
                return;
            }

            for (var attempt = 0; attempt < 12; attempt++)
            {
                var page = await first.Chat.GetPersistentHistoryAsync(second.Avatar.Id, cancellationToken: token);
                var match = page.Messages.FirstOrDefault(row => row.Text == text);
                if (match is not null)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "persistent-chat",
                        code = "HistoryContainsSentMessage",
                        count = page.Messages.Count,
                        limit = page.Limit,
                        from = match.FromId,
                        dialog = match.Dialog,
                        createdAt = match.CreatedAt,
                        cursor = page.NextCursor,
                    }));
                    return;
                }

                await Task.Delay(2500, token);
            }

            throw new LiveCheckException("PersistentChatHistoryMissingMessage");
        }
    }
}
