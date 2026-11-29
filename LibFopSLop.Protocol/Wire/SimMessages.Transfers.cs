namespace LibFopSLop.Protocol.Wire
{
    public sealed record SimInventoryAssetParameters(Guid AgentId, Guid SessionId, Guid OwnerId, Guid ObjectId, Guid ItemId, Guid AssetId, int AssetType)
    {
        public override string ToString()
        {
            return nameof(SimInventoryAssetParameters);
        }
    }

    public sealed record SimTransferInfo(Guid TransferId, int Channel, int TargetType, int Status, int Size, ReadOnlyMemory<byte> Parameters);
    public sealed record SimTransferData(Guid TransferId, int Channel, int PacketNumber, int Status, ReadOnlyMemory<byte> Data);

    public static partial class SimMessages
    {
        public const int AssetTransferChannel = 2;

        public static bool TryReadTransferIdentity(ReadOnlySpan<byte> body, out Guid transferId)
        {
            var reader = new FieldReader(body);
            return reader.TryGuid(out transferId);
        }

        public static byte[] RequestInventoryAsset(Guid transferId, SimInventoryAssetParameters parameters)
        {
            const int InventorySourceType = 3;
            const float Priority = 101;
            var packed = PackInventoryAssetParameters(parameters);
            var body = new byte[GuidSize + 2 * sizeof(int) + sizeof(float) + sizeof(ushort) + packed.Length];
            var writer = new FieldWriter(body);
            writer.Guid(transferId);
            writer.Int32(AssetTransferChannel);
            writer.Int32(InventorySourceType);
            writer.Float32(Priority);
            writer.Binary16(packed);
            return body;
        }

        /// <summary>
        /// Estate-source transfer used by the covenant notecard: channel 2, source type 4 (LLTST_SIM_ESTATE), with the
        /// agent/session and estate asset type (ET_Covenant = 0) parameters.
        /// </summary>
        public static byte[] RequestEstateAsset(Guid transferId, Guid agentId, Guid sessionId, int estateAssetType)
        {
            const int EstateSourceType = 4;
            const float Priority = 101;
            var packed = new byte[2 * GuidSize + sizeof(int)];
            var writer = new FieldWriter(packed);
            writer.Guid(agentId);
            writer.Guid(sessionId);
            writer.Int32(estateAssetType);
            var body = new byte[GuidSize + 2 * sizeof(int) + sizeof(float) + sizeof(ushort) + packed.Length];
            var packet = new FieldWriter(body);
            packet.Guid(transferId);
            packet.Int32(AssetTransferChannel);
            packet.Int32(EstateSourceType);
            packet.Float32(Priority);
            packet.Binary16(packed);
            return body;
        }

        public static byte[] PackInventoryAssetParameters(SimInventoryAssetParameters parameters)
        {
            var body = new byte[6 * GuidSize + sizeof(int)];
            var writer = new FieldWriter(body);
            writer.Guid(parameters.AgentId);
            writer.Guid(parameters.SessionId);
            writer.Guid(parameters.OwnerId);
            writer.Guid(parameters.ObjectId);
            writer.Guid(parameters.ItemId);
            writer.Guid(parameters.AssetId);
            writer.Int32(parameters.AssetType);
            return body;
        }

        public static bool TryReadInventoryAssetParameters(ReadOnlySpan<byte> body, out SimInventoryAssetParameters parameters)
        {
            parameters = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false
                || reader.TryGuid(out var sessionId) == false
                || reader.TryGuid(out var ownerId) == false
                || reader.TryGuid(out var objectId) == false
                || reader.TryGuid(out var itemId) == false
                || reader.TryGuid(out var assetId) == false
                || reader.TryInt32(out var assetType) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            parameters = new SimInventoryAssetParameters(agentId, sessionId, ownerId, objectId, itemId, assetId, assetType);
            return true;
        }

        public static byte[] AbortAssetTransfer(Guid transferId)
        {
            var body = new byte[GuidSize + sizeof(int)];
            var writer = new FieldWriter(body);
            writer.Guid(transferId);
            writer.Int32(AssetTransferChannel);
            return body;
        }

        public static bool TryReadTransferInfo(ReadOnlySpan<byte> body, out SimTransferInfo info)
        {
            info = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var transferId) == false
                || reader.TryInt32(out var channel) == false
                || reader.TryInt32(out var targetType) == false
                || reader.TryInt32(out var status) == false
                || reader.TryInt32(out var size) == false
                || reader.TryBinary16Data(out var parameters) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            info = new SimTransferInfo(transferId, channel, targetType, status, size, parameters.ToArray());
            return true;
        }

        public static bool TryReadTransferData(ReadOnlySpan<byte> body, out SimTransferData data)
        {
            data = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var transferId) == false
                || reader.TryInt32(out var channel) == false
                || reader.TryInt32(out var packetNumber) == false
                || reader.TryInt32(out var status) == false
                || reader.TryBinary16Data(out var payload) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            data = new SimTransferData(transferId, channel, packetNumber, status, payload.ToArray());
            return true;
        }

        public static bool TryReadTransferAbort(ReadOnlySpan<byte> body, out Guid transferId, out int channel)
        {
            var reader = new FieldReader(body);
            channel = default;
            return reader.TryGuid(out transferId) == true && reader.TryInt32(out channel) == true && reader.AtEnd == true;
        }
    }
}
