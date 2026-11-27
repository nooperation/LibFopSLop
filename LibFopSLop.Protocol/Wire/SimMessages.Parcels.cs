using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>Read-only parcel fields from ParcelProperties (High 23); buy/manage flows are excluded.</summary>
    public sealed record SimParcelProperties(int RequestResult, int SequenceId, int LocalId, Guid OwnerId, bool IsGroupOwned,
        Guid GroupId, int Area, uint ParcelFlags, int SalePrice, string Name, string Description, string MusicUrl,
        string MediaUrl, Guid MediaId, int PassPrice, float PassHours, byte Category, int ClaimPrice, int RentPrice,
        int OtherCleanTime, int MaxPrims, int TotalPrims, int OwnerPrims, int GroupPrims, int OtherPrims,
        float PrimBonus, byte LandingType, bool RegionPushOverride, bool DenyAnonymous, bool DenyIdentified,
        bool DenyTransacted, bool AllowAccessOverride, byte Status)
    {
        public bool AllowsFly => (ParcelFlags & (1u << 0)) != 0;
        public bool AllowsOtherScripts => (ParcelFlags & (1u << 1)) != 0;
        public bool AllowsGroupScripts => (ParcelFlags & (1u << 25)) != 0;
        public bool AllowsCreateObjects => (ParcelFlags & (1u << 6)) != 0;
        public bool AllowsGroupObjects => (ParcelFlags & (1u << 26)) != 0;
        public bool AllowsVoiceChat => (ParcelFlags & (1u << 29)) != 0;
        public bool RestrictsPushObject => (ParcelFlags & (1u << 21)) != 0;
        public bool UsesAccessList => (ParcelFlags & (1u << 9)) != 0;
        public bool UsesBanList => (ParcelFlags & (1u << 10)) != 0;
        public bool UsesPassList => (ParcelFlags & (1u << 11)) != 0;

        public override string ToString()
        {
            return nameof(SimParcelProperties);
        }
    }

    public sealed record SimParcelDwell(int LocalId, Guid ParcelId, float Dwell);

    public static partial class SimMessages
    {
        internal static byte[] ParcelPropertiesRequest(Guid agent, Guid session, int sequenceId, float west, float south,
            float east, float north, bool snapSelection)
        {
            var body = AgentBody(agent, session, sizeof(int) + 4 * sizeof(float) + sizeof(byte));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Int32(sequenceId);
            writer.Float32(west);
            writer.Float32(south);
            writer.Float32(east);
            writer.Float32(north);
            writer.Bool(snapSelection);
            return body;
        }

        internal static byte[] ParcelDwellRequest(Guid agent, Guid session, int localId)
        {
            var body = AgentBody(agent, session, sizeof(int) + GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Int32(localId);
            writer.Guid(Guid.Empty);
            return body;
        }

        internal static bool TryReadParcelDwell(ReadOnlySpan<byte> body, out SimParcelDwell dwell)
        {
            dwell = default!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out _) == false
                || reader.TryInt32(out var localId) == false
                || reader.TryGuid(out var parcelId) == false
                || reader.TryFloat32(out var value) == false
                || reader.Remaining != 0)
            {
                return false;
            }

            dwell = new SimParcelDwell(localId, parcelId, value);
            return true;
        }

        internal static bool TryReadParcelProperties(ReadOnlySpan<byte> body, out SimParcelProperties properties)
        {
            properties = default!;
            var reader = new FieldReader(body);
            if (reader.TryInt32(out var requestResult) == false
                || reader.TryInt32(out var sequenceId) == false
                || reader.TryUInt8(out _) == false
                || reader.TryInt32(out _) == false
                || reader.TryInt32(out _) == false
                || reader.TryInt32(out _) == false
                || reader.TryInt32(out var localId) == false
                || reader.TryGuid(out var ownerId) == false
                || reader.TryUInt8(out var isGroupOwned) == false
                || reader.TryUInt32(out _) == false
                || reader.TryInt32(out _) == false
                || reader.TryInt32(out var claimPrice) == false
                || reader.TryInt32(out var rentPrice) == false
                || reader.TryVector(out _) == false
                || reader.TryVector(out _) == false
                || reader.TryUInt16(out var bitmapSize) == false
                || reader.TrySkip(bitmapSize) == false
                || reader.TryInt32(out var area) == false
                || reader.TryUInt8(out var status) == false
                || reader.TryInt32(out _) == false
                || reader.TryInt32(out _) == false
                || reader.TryInt32(out var maxPrims) == false
                || reader.TryInt32(out var totalPrims) == false
                || reader.TryInt32(out var ownerPrims) == false
                || reader.TryInt32(out var groupPrims) == false
                || reader.TryInt32(out var otherPrims) == false
                || reader.TryInt32(out _) == false
                || reader.TryFloat32(out var primBonus) == false
                || reader.TryInt32(out var otherCleanTime) == false
                || reader.TryUInt32(out var parcelFlags) == false
                || reader.TryInt32(out var salePrice) == false
                || reader.TryString8(out var name) == false
                || reader.TryString8(out var description) == false
                || reader.TryString8(out var musicUrl) == false
                || reader.TryString8(out var mediaUrl) == false
                || reader.TryGuid(out var mediaId) == false
                || reader.TryUInt8(out _) == false
                || reader.TryGuid(out var groupId) == false
                || reader.TryInt32(out var passPrice) == false
                || reader.TryFloat32(out var passHours) == false
                || reader.TryUInt8(out var category) == false
                || reader.TryGuid(out _) == false
                || reader.TryGuid(out _) == false
                || reader.TryVector(out _) == false
                || reader.TryVector(out _) == false
                || reader.TryUInt8(out var landingType) == false
                || reader.TryUInt8(out var regionPushOverride) == false
                || reader.TryUInt8(out var denyAnonymous) == false
                || reader.TryUInt8(out var denyIdentified) == false
                || reader.TryUInt8(out var denyTransacted) == false)
            {
                return false;
            }

            // The trailing single blocks are optional in practice; each is read when present.
            var allowAccess = false;
            if (reader.Remaining > 0 && reader.TryUInt8(out var ageDeny) == true && reader.Remaining > 0 && reader.TryUInt8(out var access) == true)
            {
                allowAccess = access != 0;
                _ = ageDeny;
            }

            properties = new SimParcelProperties(requestResult, sequenceId, localId, ownerId, isGroupOwned != 0, groupId, area,
                parcelFlags, salePrice, name, description, musicUrl, mediaUrl, mediaId, passPrice, passHours, category,
                claimPrice, rentPrice, otherCleanTime, maxPrims, totalPrims, ownerPrims, groupPrims, otherPrims, primBonus,
                landingType, regionPushOverride != 0, denyAnonymous != 0, denyIdentified != 0, denyTransacted != 0,
                allowAccess, status);
            return true;
        }
    }
}
