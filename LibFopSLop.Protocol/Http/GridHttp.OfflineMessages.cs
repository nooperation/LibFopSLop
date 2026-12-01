using System.Numerics;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>One pending offline message from the ReadOfflineMsgs capability.</summary>
    public sealed record OfflineMessage(
        Guid FromAgentId,
        Guid ToAgentId,
        string FromAgentName,
        string Message,
        int Dialog,
        uint Timestamp,
        int Offline,
        bool FromGroup,
        Guid TransactionId,
        Guid AssetId,
        Guid RegionId,
        Vector3 Position,
        int ParentEstateId,
        int BinaryBucketLength)
    {
        /// <summary>The raw binary_bucket bytes; the viewer substitutes one zero byte when the key is absent.</summary>
        public ReadOnlyMemory<byte> BinaryBucket { get; init; }

        /// <summary>The optional LLSD metadata map, passed through unmodified like the viewer does.</summary>
        public LlsdXml.Value? Metadata { get; init; }

        /// <summary>transaction-id, or asset_id when transaction-id is null and dialog is IM_FROM_TASK (19).</summary>
        public Guid SessionId { get; init; }

        public override string ToString()
        {
            return nameof(OfflineMessage);
        }
    }

    public sealed partial class GridHttp
    {
        /// <summary>Reads pending offline messages; an empty document means there is nothing waiting.</summary>
        public async Task<IReadOnlyList<OfflineMessage>> GetOfflineMessagesAsync(RegionCapabilities grants, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ct.ThrowIfCancellationRequested();
            var endpoint = grants.Find("ReadOfflineMsgs") ?? throw new GridException(GridErrorCode.CapabilityNotGranted);
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            var (document, status) = await SendXmlAsync(request, LlsdXml.MediaType, GridErrorCode.InvalidCapabilityResponse, ct).ConfigureAwait(false);
            if (document is null)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, httpStatus: status);
            }

            return ReadOfflineMessages(ReadCapability(document, status), status);
        }

        private static IReadOnlyList<OfflineMessage> ReadOfflineMessages(LlsdXml.Value contents, int status)
        {
            // The simulator returns an empty array, a nested array (older shim), an array of messages, or a map with
            // a "messages" array; each is accepted and anything else is rejected.
            if (contents is LlsdXml.Undefined or LlsdXml.Array { Items.Count: 0 } or LlsdXml.Map { Entries.Count: 0 })
            {
                return Array.Empty<OfflineMessage>();
            }

            LlsdXml.Array? array = contents switch
            {
                LlsdXml.Array { Items: [LlsdXml.Array inner, ..] } => inner,
                LlsdXml.Array direct => direct,
                LlsdXml.Map map when map.Entries.TryGetValue("messages", out var messages) => messages as LlsdXml.Array,
                _ => null,
            };

            if (array is null)
            {
                throw InvalidCapability(status);
            }

            var results = new List<OfflineMessage>(array.Items.Count);
            foreach (var item in array.Items)
            {
                if (item is not LlsdXml.Map message)
                {
                    throw InvalidCapability(status);
                }

                results.Add(ReadOfflineMessage(message, status));
            }

            return results.AsReadOnly();
        }

        private static OfflineMessage ReadOfflineMessage(LlsdXml.Map message, int status)
        {
            // The viewer reads every row with LLSD defaults (llimprocessing.cpp:1680-1708): absent keys become
            // empty/null values rather than rejecting the whole batch.
            var position = message.Entries.TryGetValue("position", out var vector) && vector is LlsdXml.Array { Items.Count: 3 } coordinates
                ? new Vector3((float)ReadReal(coordinates.Items[0]), (float)ReadReal(coordinates.Items[1]), (float)ReadReal(coordinates.Items[2]))
                : new Vector3(
                    (float)ReadReal(message.Entries.GetValueOrDefault("local_x")),
                    (float)ReadReal(message.Entries.GetValueOrDefault("local_y")),
                    (float)ReadReal(message.Entries.GetValueOrDefault("local_z")));
            var fromGroup = message.Entries.TryGetValue("from_group", out var group) && group switch
            {
                LlsdXml.Scalar<int> number => number.Data != 0,
                LlsdXml.Scalar<string> text => text.Data == "Y",
                _ => false,
            };
            var bucket = message.Entries.TryGetValue("binary_bucket", out var binary) && binary is LlsdXml.Scalar<ReadOnlyMemory<byte>> bytes
                ? bytes.Data.ToArray()
                : [0];
            var dialog = ReadInteger(message.Entries.GetValueOrDefault("dialog"));
            var transactionId = ReadUuid(message.Entries.GetValueOrDefault("transaction-id"));
            var assetId = ReadUuid(message.Entries.GetValueOrDefault("asset_id"));
            var metadata = message.Entries.TryGetValue("metadata", out var metadataValue) ? metadataValue : null;
            return new OfflineMessage(
                ReadUuid(message.Entries.GetValueOrDefault("from_agent_id")),
                ReadUuid(message.Entries.GetValueOrDefault("to_agent_id")),
                ReadText(message.Entries.GetValueOrDefault("from_agent_name")),
                ReadText(message.Entries.GetValueOrDefault("message")),
                dialog,
                unchecked((uint)ReadInteger(message.Entries.GetValueOrDefault("timestamp"))),
                message.Entries.TryGetValue("offline", out var offline) ? ReadInteger(offline) : 1,
                fromGroup,
                transactionId,
                assetId,
                ReadUuid(message.Entries.GetValueOrDefault("region_id")),
                position,
                message.Entries.TryGetValue("parent_estate_id", out var estate) ? ReadInteger(estate) : 1,
                bucket.Length)
            {
                BinaryBucket = bucket,
                Metadata = metadata,
                SessionId = transactionId == Guid.Empty && dialog == 19 ? assetId : transactionId,
            };
        }

        private static string ReadText(LlsdXml.Value? value)
        {
            return value switch
            {
                LlsdXml.Scalar<string> text => text.Data,
                LlsdXml.Scalar<Guid> uuid => uuid.Data.ToString("D"),
                LlsdXml.Scalar<int> number => number.Data.ToString(System.Globalization.CultureInfo.InvariantCulture),
                LlsdXml.Scalar<uint> number => number.Data.ToString(System.Globalization.CultureInfo.InvariantCulture),
                LlsdXml.Scalar<double> number => number.Data.ToString(System.Globalization.CultureInfo.InvariantCulture),
                LlsdXml.Scalar<bool> flag => flag.Data ? "1" : "0",
                _ => string.Empty,
            };
        }

        private static int ReadInteger(LlsdXml.Value? value)
        {
            return value switch
            {
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<uint> { Data: <= int.MaxValue } number => (int)number.Data,
                LlsdXml.Scalar<double> number when number.Data is >= int.MinValue and <= int.MaxValue => (int)number.Data,
                LlsdXml.Scalar<bool> flag => flag.Data ? 1 : 0,
                LlsdXml.Scalar<string> text when int.TryParse(text.Data, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => 0,
            };
        }

        private static double ReadReal(LlsdXml.Value? value)
        {
            return value switch
            {
                LlsdXml.Scalar<double> real => real.Data,
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<uint> number => number.Data,
                LlsdXml.Scalar<string> text when double.TryParse(text.Data, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => 0,
            };
        }

        private static Guid ReadUuid(LlsdXml.Value? value)
        {
            return value switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) == true => parsed,
                _ => Guid.Empty,
            };
        }
    }
}
