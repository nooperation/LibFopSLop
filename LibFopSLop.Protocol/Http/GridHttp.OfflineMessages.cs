using System.Numerics;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>One pending offline message from the ReadOfflineMsgs capability.</summary>
    public sealed record OfflineMessage(Guid FromAgentId, Guid ToAgentId, string FromAgentName, string Message,
        int Dialog, uint Timestamp, int Offline, bool FromGroup, Guid TransactionId, Guid AssetId, Guid RegionId,
        Vector3 Position, int ParentEstateId, int BinaryBucketLength)
    {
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
            LlsdXml.Array? array = contents switch
            {
                LlsdXml.Array { Items.Count: 0 } => null,
                LlsdXml.Array { Items: [LlsdXml.Array inner, ..] } => inner,
                LlsdXml.Array direct => direct,
                LlsdXml.Map map when map.Entries.TryGetValue("messages", out var messages) => messages as LlsdXml.Array,
                _ => null,
            };
            if (contents is LlsdXml.Array { Items.Count: 0 })
            {
                return Array.Empty<OfflineMessage>();
            }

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
            var position = message.Entries.TryGetValue("position", out var vector) && vector is LlsdXml.Array { Items.Count: 3 } coordinates
                ? new Vector3(ReadReal(coordinates.Items[0], status), ReadReal(coordinates.Items[1], status), ReadReal(coordinates.Items[2], status))
                : new Vector3(ReadReal(Required(message, "local_x", status), status), ReadReal(Required(message, "local_y", status), status),
                    ReadReal(Required(message, "local_z", status), status));
            var fromGroup = message.Entries.TryGetValue("from_group", out var group) && group switch
            {
                LlsdXml.Scalar<int> number => number.Data != 0,
                LlsdXml.Scalar<string> text => text.Data == "Y",
                _ => false,
            };
            var bucket = message.Entries.TryGetValue("binary_bucket", out var binary) && binary is LlsdXml.Scalar<ReadOnlyMemory<byte>> bytes
                ? bytes.Data.Length
                : 0;
            return new OfflineMessage(
                ReadUuid(Required(message, "from_agent_id", status), status),
                ReadUuid(Required(message, "to_agent_id", status), status),
                ReadText(Required(message, "from_agent_name", status), status),
                ReadText(Required(message, "message", status), status),
                ReadInteger(Required(message, "dialog", status), status),
                (uint)ReadInteger(Required(message, "timestamp", status), status),
                message.Entries.TryGetValue("offline", out var offline) ? ReadInteger(offline, status) : 1,
                fromGroup,
                message.Entries.TryGetValue("transaction-id", out var transaction) ? ReadUuid(transaction, status) : Guid.Empty,
                message.Entries.TryGetValue("asset_id", out var asset) ? ReadUuid(asset, status) : Guid.Empty,
                message.Entries.TryGetValue("region_id", out var region) ? ReadUuid(region, status) : Guid.Empty,
                position,
                message.Entries.TryGetValue("parent_estate_id", out var estate) ? ReadInteger(estate, status) : 1,
                bucket);
        }

        private static LlsdXml.Value Required(LlsdXml.Map map, string key, int status)
        {
            return map.Entries.TryGetValue(key, out var value) ? value : throw InvalidCapability(status);
        }

        private static string ReadText(LlsdXml.Value value, int status)
        {
            return value is LlsdXml.Scalar<string> text ? text.Data : throw InvalidCapability(status);
        }

        private static int ReadInteger(LlsdXml.Value value, int status)
        {
            return value switch
            {
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<uint> { Data: <= int.MaxValue } number => (int)number.Data,
                _ => throw InvalidCapability(status),
            };
        }

        private static float ReadReal(LlsdXml.Value value, int status)
        {
            return value switch
            {
                LlsdXml.Scalar<double> real => (float)real.Data,
                LlsdXml.Scalar<int> number => number.Data,
                _ => throw InvalidCapability(status),
            };
        }

        private static Guid ReadUuid(LlsdXml.Value value, int status)
        {
            return value switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) == true => parsed,
                _ => throw InvalidCapability(status),
            };
        }
    }
}
