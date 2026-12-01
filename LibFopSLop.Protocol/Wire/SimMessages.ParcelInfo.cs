using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>
    /// Read-only parcel details from ParcelInfoReply (Low 55), the current parcel lookup the viewer uses for the world map,
    /// script limits and place info. ParcelProperties (High 23) is UDPDeprecated, so this pair is the supported path.
    /// </summary>
    public sealed record ParcelInfo(
        Guid ParcelId,
        Guid OwnerId,
        string Name,
        string Description,
        int ActualArea,
        int BillableArea,
        byte Flags,
        Vector3 GlobalPosition,
        string SimName,
        Guid SnapshotId,
        float Dwell,
        int SalePrice,
        int AuctionId)
    {
        public override string ToString()
        {
            return nameof(ParcelInfo);
        }
    }

    public static partial class SimMessages
    {
        internal static byte[] ParcelInfoRequest(Guid agent, Guid session, Guid parcelId)
        {
            var body = AgentBody(agent, session, GuidSize);
            WriteGuid(body.AsSpan(AgentDataSize), parcelId);
            return body;
        }

        internal static bool TryReadParcelInfo(ReadOnlySpan<byte> body, out ParcelInfo parcel)
        {
            parcel = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false || agentId == Guid.Empty)
            {
                return false;
            }

            if (reader.TryGuid(out var parcelId) == false || reader.TryGuid(out var ownerId) == false)
            {
                return false;
            }

            if (reader.TryString8(out var name) == false || reader.TryString8(out var description) == false)
            {
                return false;
            }

            if (reader.TryInt32(out var actualArea) == false || reader.TryInt32(out var billableArea) == false || reader.TryUInt8(out var flags) == false)
            {
                return false;
            }

            if (reader.TryFloat32(out var globalX) == false || reader.TryFloat32(out var globalY) == false || reader.TryFloat32(out var globalZ) == false)
            {
                return false;
            }

            if (reader.TryString8(out var simName) == false || reader.TryGuid(out var snapshotId) == false)
            {
                return false;
            }

            if (reader.TryFloat32(out var dwell) == false || reader.TryInt32(out var salePrice) == false || reader.TryInt32(out var auctionId) == false)
            {
                return false;
            }

            if (reader.AtEnd == false || parcelId == Guid.Empty)
            {
                return false;
            }

            parcel = new ParcelInfo(parcelId, ownerId, name, description, actualArea, billableArea, flags, new Vector3(globalX, globalY, globalZ), simName, snapshotId, dwell, salePrice, auctionId);
            return true;
        }
    }
}
