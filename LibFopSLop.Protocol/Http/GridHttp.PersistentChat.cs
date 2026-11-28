using System.Globalization;
using System.Text;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>One row from the PersistentChatConversationsRequest list. Direct rows name the other participant.</summary>
    public sealed record PersistentChatConversation(string ConversationType, string ConversationId, Guid OtherParticipantId, string LastMessageId);

    /// <summary>One message row from a PersistentChatHistoryRequest page.</summary>
    public sealed record PersistentChatMessage(string ConversationId, string MessageId, Guid FromId, string FromName, string Text, int Dialog, string CreatedAt);

    /// <summary>A persistent-chat history page. The next cursor is the last message id (older pages page backwards).</summary>
    public sealed record PersistentChatPage(string ConversationId, int Limit, string BeforeMessageId, IReadOnlyList<PersistentChatMessage> Messages)
    {
        public string? NextCursor => Messages.Count == 0 ? null : Messages[^1].MessageId;
    }

    public sealed partial class GridHttp
    {
        /// <summary>The fixed page size the viewer requests and the service echoes.</summary>
        public const int PersistentChatPageSize = 100;

        /// <summary>
        /// Builds the deterministic direct conversation id the chat service uses: the two lowercase account ids
        /// ordered lexicographically and joined with an underscore (llchatservicehistorycore.cpp:237-242).
        /// </summary>
        public static string DirectConversationId(Guid agentId, Guid residentId)
        {
            var first = agentId.ToString("D");
            var second = residentId.ToString("D");
            return string.CompareOrdinal(first, second) < 0 ? first + "_" + second : second + "_" + first;
        }

        /// <summary>Lists the account's persistent-chat conversations (PersistentChatConversationsRequest, no body).</summary>
        public async Task<IReadOnlyList<PersistentChatConversation>> GetPersistentChatConversationsAsync(RegionCapabilities grants, CancellationToken token)
        {
            var response = await SendCapabilityAsync(grants, "PersistentChatConversationsRequest", HttpMethod.Get, token, null, null).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Array rows)
            {
                throw InvalidCapability(response.Status);
            }

            var conversations = new List<PersistentChatConversation>(rows.Items.Count);
            foreach (var item in rows.Items)
            {
                if (item is not LlsdXml.Map entry)
                {
                    throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
                }

                conversations.Add(new PersistentChatConversation(Text(entry, "conversation_type", response.Status),
                    Text(entry, "conversation_id", response.Status), Uuid(entry, "other_participant_id", response.Status),
                    Text(entry, "last_msg_id", response.Status)));
            }

            return conversations;
        }

        /// <summary>
        /// Reads one page of persistent direct-message history (PersistentChatHistoryRequest). The cursor pages backwards:
        /// pass the previous page's <see cref="PersistentChatPage.NextCursor"/> to read older messages.
        /// </summary>
        public async Task<PersistentChatPage> GetPersistentChatHistoryAsync(RegionCapabilities grants, Guid agentId, Guid residentId,
            string? beforeMessageId, CancellationToken token)
        {
            if (agentId == Guid.Empty || residentId == Guid.Empty)
            {
                throw new ArgumentException("Both participants are required.", nameof(residentId));
            }

            var conversationId = DirectConversationId(agentId, residentId);
            var request = new Dictionary<string, LlsdXml.Value>
            {
                ["conversation_id"] = new LlsdXml.Scalar<string>(conversationId),
                ["limit"] = new LlsdXml.Scalar<int>(PersistentChatPageSize),
            };
            if (string.IsNullOrEmpty(beforeMessageId) == false)
            {
                request["before_msg_id"] = new LlsdXml.Scalar<string>(beforeMessageId);
            }

            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(request)));
            var response = await SendCapabilityAsync(grants, "PersistentChatHistoryRequest", HttpMethod.Post, token, body, LlsdXml.MediaType).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Map page)
            {
                throw InvalidCapability(response.Status);
            }

            if (Field(page, "conversation_id") is not LlsdXml.Scalar<string> { Data: var echoed } || echoed != conversationId)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }

            if (Field(page, "messages") is not LlsdXml.Array rows)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }

            var messages = new List<PersistentChatMessage>(rows.Items.Count);
            foreach (var item in rows.Items)
            {
                if (item is not LlsdXml.Map row)
                {
                    throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
                }

                messages.Add(new PersistentChatMessage(Text(row, "conversation_id", response.Status), Text(row, "msg_id", response.Status),
                    Uuid(row, "from_id", response.Status), Text(row, "from_name", response.Status), Text(row, "message", response.Status),
                    Integer(row, "dialog", response.Status), Text(row, "created_at", response.Status)));
            }

            return new PersistentChatPage(conversationId, Limit(page, response.Status), beforeMessageId ?? string.Empty, messages);
        }

        private static string Text(LlsdXml.Map map, string key, int status)
        {
            return Field(map, key) is LlsdXml.Scalar<string> text
                ? text.Data
                : throw new GridException(GridErrorCode.InvalidCapabilityResponse, status);
        }

        private static int Integer(LlsdXml.Map map, string key, int status)
        {
            return Field(map, key) is LlsdXml.Scalar<int> number
                ? number.Data
                : throw new GridException(GridErrorCode.InvalidCapabilityResponse, status);
        }

        private static int Limit(LlsdXml.Map map, int status)
        {
            return Integer(map, "limit", status);
        }

        private static Guid Uuid(LlsdXml.Map map, string key, int status)
        {
            if (Field(map, key) is LlsdXml.Scalar<Guid> uuid)
            {
                return uuid.Data;
            }

            if (Field(map, key) is LlsdXml.Scalar<string> text && Guid.TryParseExact(text.Data, "D", out var parsed))
            {
                return parsed;
            }

            throw new GridException(GridErrorCode.InvalidCapabilityResponse, status);
        }
    }
}