namespace LibFopSLop.Protocol.Wire
{
    /// <summary>One PlacesReply QueryData row. Price is the parcel sale price and Dwell the parcel dwell score.</summary>
    public sealed record SimPlaceRow(
        Guid OwnerId,
        string Name,
        string Description,
        int ActualArea,
        int BillableArea,
        byte Flags,
        float GlobalX,
        float GlobalY,
        float GlobalZ,
        string SimName,
        Guid SnapshotId,
        float Dwell,
        int Price)
    {
        public override string ToString()
        {
            return nameof(SimPlaceRow);
        }
    }

    /// <summary>One PlacesReply packet: the query identity plus its parcel rows.</summary>
    public sealed record SimPlacesReply(Guid AgentId, Guid QueryId, Guid TransactionId, IReadOnlyList<SimPlaceRow> Rows)
    {
        public override string ToString()
        {
            return nameof(SimPlacesReply);
        }
    }

    public static partial class SimMessages
    {
        /// <summary>
        /// Builds the legacy PlacesQuery used by the land-holdings panel (null query id) and group land money
        /// (query id = group id), as send_places_query packs it.
        /// </summary>
        internal static byte[] PlacesQuery(Guid agent, Guid session, Guid queryId, Guid transactionId, string queryText, uint queryFlags, sbyte category, string simName)
        {
            ArgumentNullException.ThrowIfNull(queryText);
            ArgumentNullException.ThrowIfNull(simName);
            if (System.Text.Encoding.UTF8.GetByteCount(queryText) >= byte.MaxValue
                || System.Text.Encoding.UTF8.GetByteCount(simName) >= byte.MaxValue)
            {
                throw new ArgumentException("PlacesQuery strings are limited to 255 bytes.");
            }

            var body = new byte[4 * GuidSize + sizeof(uint) + 3 * sizeof(byte) + StringPayloadSize(queryText) + StringPayloadSize(simName)];
            var writer = new FieldWriter(body);
            writer.Guid(agent);
            writer.Guid(session);
            writer.Guid(queryId);
            writer.Guid(transactionId);
            writer.String8(queryText);
            writer.UInt32(queryFlags);
            writer.UInt8(unchecked((byte)category));
            writer.String8(simName);
            return body;
        }

        internal static bool TryReadPlacesReply(ReadOnlySpan<byte> body, out SimPlacesReply reply)
        {
            reply = default!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false
                || reader.TryGuid(out var queryId) == false
                || reader.TryGuid(out var transactionId) == false
                || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimPlaceRow[count];
            for (var index = 0; index < rows.Length; index++)
            {
                if (reader.TryGuid(out var ownerId) == false
                    || reader.TryString8(out var name) == false
                    || reader.TryString8(out var description) == false
                    || reader.TryInt32(out var actualArea) == false
                    || reader.TryInt32(out var billableArea) == false
                    || reader.TryUInt8(out var flags) == false
                    || reader.TryFloat32(out var globalX) == false
                    || reader.TryFloat32(out var globalY) == false
                    || reader.TryFloat32(out var globalZ) == false
                    || reader.TryString8(out var simName) == false
                    || reader.TryGuid(out var snapshotId) == false
                    || reader.TryFloat32(out var dwell) == false
                    || reader.TryInt32(out var price) == false)
                {
                    return false;
                }

                rows[index] = new SimPlaceRow(ownerId, name, description, actualArea, billableArea, flags, globalX, globalY, globalZ, simName, snapshotId, dwell, price);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            reply = new SimPlacesReply(agentId, queryId, transactionId, Array.AsReadOnly(rows));
            return true;
        }
    }
}
