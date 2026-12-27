using System.Globalization;
using System.Text;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>One row from the PersistentChatConversationsRequest list. Direct rows name the other participant.</summary>
    public sealed record PersistentChatConversation(string ConversationType, string ConversationId, Guid OtherParticipantId, string LastMessageId)
    {
        /// <summary>When the last message was written, which its id tells; null for an id without a time.</summary>
        public DateTimeOffset? LastMessageTime => GridHttp.TimeOfMessageId(LastMessageId);
    }

    /// <summary>One message row from a PersistentChatHistoryRequest page.</summary>
    public sealed record PersistentChatMessage(string ConversationId, string MessageId, Guid FromId, string FromName, string Text, int Dialog, string CreatedAt);

    /// <summary>A persistent-chat history page. The next cursor is the last message id (older pages page backwards).</summary>
    public sealed record PersistentChatPage(string ConversationId, int Limit, string BeforeMessageId, IReadOnlyList<PersistentChatMessage> Messages)
    {
        public string? NextCursor => Messages.Count == 0 ? null : Messages[^1].MessageId;

        /// <summary>A page that is not full is the last one.</summary>
        public bool MayHaveOlder => Messages.Count >= Limit;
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

        /// <summary>The time in a message id (UUIDv1: 100 ns steps since 15 October 1582); null for another id.</summary>
        public static DateTimeOffset? TimeOfMessageId(string messageId)
        {
            const long GregorianStartTicks = 499163040000000000;
            return TryReadTimeUuid(messageId, out var ticks) && ticks <= (ulong)(DateTimeOffset.MaxValue.Ticks - GregorianStartTicks)
                ? new DateTimeOffset(GregorianStartTicks + (long)ticks, TimeSpan.Zero)
                : null;
        }

        /// <summary>
        /// Lists the account's persistent-chat conversations (PersistentChatConversationsRequest, no body). Direct rows without a
        /// resident (system messages) and with the account itself are left out.
        /// </summary>
        public async Task<IReadOnlyList<PersistentChatConversation>> GetPersistentChatConversationsAsync(RegionCapabilities grants, Guid agentId, CancellationToken token)
        {
            if (agentId == Guid.Empty)
            {
                throw new ArgumentException("An agent id is required.", nameof(agentId));
            }

            var response = await SendCapabilityAsync(grants, "PersistentChatConversationsRequest", HttpMethod.Get, token, null, null).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Array rows || rows.Items.Count > 10000)
            {
                throw InvalidCapability(response.Status);
            }

            // The viewer rejects the whole discovery response before extracting any row
            // (llchatservicehistorycore.cpp:1139-1195). Unlike there, a row with the account itself does not make the list
            // worthless: the live grid sends one.
            var conversations = new List<PersistentChatConversation>(rows.Items.Count);
            var residents = new HashSet<Guid>();
            foreach (var item in rows.Items)
            {
                if (item is not LlsdXml.Map entry)
                {
                    throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
                }

                var type = Text(entry, "conversation_type", response.Status);
                var conversationId = Text(entry, "conversation_id", response.Status);
                if (string.IsNullOrEmpty(conversationId) || IsCleanText(conversationId, 512) == false
                    || type is not ("direct" or "group" or "adhoc"))
                {
                    throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
                }

                if (type != "direct")
                {
                    // Non-direct rows are only shape-checked; the viewer ignores them for direct history.
                    conversations.Add(new PersistentChatConversation(type, conversationId, Guid.Empty, TextOrEmpty(entry, "last_msg_id")));
                    continue;
                }

                var residentText = Text(entry, "other_participant_id", response.Status);
                var tokenText = Text(entry, "last_msg_id", response.Status);
                if (TryParseCanonicalUuid(residentText, out var resident) == false
                    || TryReadTimeUuid(tokenText, out _) == false
                    || conversationId != DirectConversationId(agentId, resident)
                    || residents.Add(resident) == false)
                {
                    throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
                }

                if (resident != Guid.Empty && resident != agentId)
                {
                    conversations.Add(new PersistentChatConversation(type, conversationId, resident, tokenText));
                }
            }

            return conversations;
        }

        /// <summary>
        /// Reads one page of persistent direct-message history (PersistentChatHistoryRequest). The cursor pages backwards:
        /// pass the previous page's <see cref="PersistentChatPage.NextCursor"/> to read older messages.
        /// </summary>
        public async Task<PersistentChatPage> GetPersistentChatHistoryAsync(RegionCapabilities grants, Guid agentId, Guid residentId, string? beforeMessageId, CancellationToken token)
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

            // The viewer validates the whole page before any row can affect history state
            // (llchatservicehistorycore.cpp:1197-1270).
            if (Field(page, "conversation_id") is not LlsdXml.Scalar<string> { Data: var echoed } || echoed != conversationId
                || Field(page, "limit") is not LlsdXml.Scalar<int> { Data: PersistentChatPageSize }
                || Field(page, "messages") is not LlsdXml.Array { Items.Count: <= PersistentChatPageSize } rows)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }

            var echoedCursor = Field(page, "before_msg_id");
            if (string.IsNullOrEmpty(beforeMessageId) == false)
            {
                if (echoedCursor is not LlsdXml.Scalar<string> cursorEcho || cursorEcho.Data != beforeMessageId
                    || TryReadTimeUuid(beforeMessageId, out _) == false)
                {
                    throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
                }
            }
            else if (echoedCursor is not null and not LlsdXml.Undefined)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }

            var haveCursor = false;
            var cursorTicks = 0UL;
            if (string.IsNullOrEmpty(beforeMessageId) == false)
            {
                if (echoedCursor is not LlsdXml.Scalar<string> cursorEcho || cursorEcho.Data != beforeMessageId
                    || TryReadTimeUuid(beforeMessageId, out cursorTicks) == false)
                {
                    throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
                }

                haveCursor = true;
            }
            else if (echoedCursor is not null and not LlsdXml.Undefined)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }
            var havePrevious = false;
            var previous = 0UL;
            var messages = new List<PersistentChatMessage>(rows.Items.Count);
            foreach (var item in rows.Items)
            {
                if (item is not LlsdXml.Map row)
                {
                    throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
                }

                var messageConversation = Text(row, "conversation_id", response.Status);
                var messageId = Text(row, "msg_id", response.Status);
                var fromText = Text(row, "from_id", response.Status);
                var fromName = Text(row, "from_name", response.Status);
                var messageText = Text(row, "message", response.Status);
                var dialog = Integer(row, "dialog", response.Status);
                var createdAt = Text(row, "created_at", response.Status);
                if (messageConversation != conversationId
                    || TryReadTimeUuid(messageId, out var ticks) == false
                    || TryParseCanonicalUuid(fromText, out var fromId) == false
                    || (fromId != agentId && fromId != residentId)
                    || IsCleanText(fromName, 256) == false
                    || IsCleanText(messageText, 1024) == false
                    || IsPersistedDirectDialog(dialog) == false
                    || ParseCreatedAt(createdAt) == false
                    || (havePrevious == true && ticks >= previous)
                    || (haveCursor == true && ticks >= cursorTicks))
                {
                    throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
                }

                havePrevious = true;
                previous = ticks;
                messages.Add(new PersistentChatMessage(messageConversation, messageId, fromId, fromName, messageText, dialog, createdAt));
            }

            return new PersistentChatPage(conversationId, PersistentChatPageSize, beforeMessageId ?? string.Empty, messages);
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

        private static bool IsCleanText(string value, int maximumBytes)
        {
            if (value.Contains('\0') == true)
            {
                return false;
            }

            try
            {
                return new UTF8Encoding(false, true).GetByteCount(value) <= maximumBytes;
            }
            catch (EncoderFallbackException)
            {
                return false;
            }
        }

        private static bool TryParseCanonicalUuid(string text, out Guid id)
        {
            return Guid.TryParseExact(text, "D", out id) && string.Equals(text, id.ToString("D"), StringComparison.Ordinal);
        }

        /// <summary>Reads the UUIDv1 time key: version 1 and RFC 4122 variant, with the 60-bit timestamp.</summary>
        private static bool TryReadTimeUuid(string text, out ulong ticks)
        {
            ticks = 0;
            if (TryParseCanonicalUuid(text, out _) == false
                || text[14] != '1'
                || text[19] is not ('8' or '9' or 'a' or 'b'))
            {
                return false;
            }

            var timeLow = Convert.ToUInt32(text[..8], 16);
            var timeMid = Convert.ToUInt32(text.Substring(9, 4), 16);
            var timeHigh = Convert.ToUInt32(text.Substring(15, 3), 16);
            ticks = ((ulong)timeHigh << 48) | ((ulong)timeMid << 32) | timeLow;
            return true;
        }

        private static bool IsPersistedDirectDialog(int dialog)
        {
            return dialog is 0 or 3 or 4 or 20 or 22 or 26 or 38;
        }

        private static bool ParseCreatedAt(string text)
        {
            // The viewer matches the whole ISO shape, validates the calendar day and then parses it
            // (llchatservicehistorycore.cpp:1083-1124).
            var match = CreatedAtPattern.Match(text);
            if (match.Success == false)
            {
                return false;
            }

            var year = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var month = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            var day = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            if (year == 0 || month is < 1 or > 12)
            {
                return false;
            }

            int[] daysPerMonth = [31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];
            var monthDays = daysPerMonth[month - 1];
            if (month == 2 && (year % 400 == 0 || (year % 4 == 0 && year % 100 != 0)))
            {
                monthDays++;
            }

            return day >= 1 && day <= monthDays;
        }

        private static readonly System.Text.RegularExpressions.Regex CreatedAtPattern = new(
            @"^([0-9]{4})-([0-9]{2})-([0-9]{2})T(?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9](?:\.[0-9]+)?(Z|[+-](?:[01][0-9]|2[0-3]):[0-5][0-9])?$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }
}
