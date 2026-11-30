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
        /// <summary>PF_SOUND_LOCAL: sounds inside this parcel are heard only by listeners in this parcel.</summary>
        public bool SoundLocal => (ParcelFlags & (1u << 15)) != 0;

        private const int BitmapEdge = 64;
        private const float BitmapGridStepMeters = 4f;

        /// <summary>
        /// True when the packed selection bitmap marks the region-local parcel cell containing the position,
        /// matching LLViewerParcelMgr::inAgentParcel's bitmap lookup.
        /// </summary>
        public bool ContainsPosition(Vector3 position)
        {
            var row = (int)(position.Y / BitmapGridStepMeters);
            var column = (int)(position.X / BitmapGridStepMeters);
            if (row is < 0 or >= BitmapEdge || column is < 0 or >= BitmapEdge)
            {
                return false;
            }

            var index = row * BitmapEdge + column;
            return index / 8 < Bitmap.Length && (Bitmap[index / 8] & (1 << (index % 8))) != 0;
        }
        public bool UsesAccessList => (ParcelFlags & (1u << 9)) != 0;
        public bool UsesBanList => (ParcelFlags & (1u << 10)) != 0;
        public bool UsesPassList => (ParcelFlags & (1u << 11)) != 0;

        /// <summary>Extended media fields last applied from ParcelMediaUpdate; empty before one arrives.</summary>
        public string MediaType { get; init; } = string.Empty;
        public string MediaDescription { get; init; } = string.Empty;
        public byte MediaAutoScale { get; init; }
        public int MediaWidth { get; init; }
        public int MediaHeight { get; init; }
        public byte MediaLoop { get; init; }
        /// <summary>MediaLinkSharing.MediaCurrentURL, present only on the EventQueueGet form.</summary>
        public string? MediaCurrentUrl { get; init; }
        public bool? MediaAllowNavigate { get; init; }
        public bool? MediaPreventCameraZoom { get; init; }
        public float? MediaUrlTimeout { get; init; }
        /// <summary>ParcelData.SeeAVs, present only on the EventQueueGet form.</summary>
        public bool? SeeAvs { get; init; }
        public bool? AllowAnyAvSounds { get; init; }
        public bool? AllowGroupAvSounds { get; init; }
        /// <summary>True when SeeAVs, AnyAVSounds and GroupAVSounds all arrived (LLParcel::unpackMessage).</summary>
        public bool HasNewParcelLimitData { get; init; }

        /// <summary>ParcelData.SnapSelection as sent by the simulator.</summary>
        public bool SnapSelection { get; init; }
        public int SelfCount { get; init; }
        public int OtherCount { get; init; }
        public int PublicCount { get; init; }
        public uint AuctionId { get; init; }
        /// <summary>Parcel claim date as a Unix timestamp.</summary>
        public int ClaimDate { get; init; }
        public Vector3 AabbMin { get; init; }
        public Vector3 AabbMax { get; init; }
        /// <summary>Packed selection bitmap, one bit per parcel grid cell.</summary>
        public byte[] Bitmap { get; init; } = [];
        public int SimWideMaxPrims { get; init; }
        public int SimWideTotalPrims { get; init; }
        public int SelectedPrims { get; init; }
        public Guid AuthBuyerId { get; init; }
        public Guid SnapshotId { get; init; }
        public Vector3 UserLocation { get; init; }
        public Vector3 UserLookAt { get; init; }
        /// <summary>AgeVerificationBlock: present only on simulators that send the later block.</summary>
        public bool RegionDenyAgeUnverified { get; init; }
        /// <summary>ParcelEnvironmentBlock version; zero when the block is absent.</summary>
        public int ParcelEnvironmentVersion { get; init; }
        public bool RegionAllowEnvironmentOverride { get; init; }

        public override string ToString()
        {
            return nameof(SimParcelProperties);
        }
    }

    public sealed record SimParcelDwell(int LocalId, Guid ParcelId, float Dwell);

    /// <summary>Parcel media fields from ParcelMediaUpdate; the extended fields are empty when the block is absent.</summary>
    public sealed record SimParcelMedia(string Url, Guid MediaId, byte AutoScale, string MediaType, string Description,
        int Width, int Height, byte Loop);

    /// <summary>ParcelMediaCommandMessage: raw command bits and the time argument.</summary>
    public sealed record SimParcelMediaCommand(uint Flags, uint Command, float Time);

    /// <summary>One ParcelAccessListReply row; for experience lists the Id is an experience key.</summary>
    public sealed record SimParcelAccessEntry(Guid Id, int Time, uint Flags);

    /// <summary>One ParcelObjectOwnersReply row.</summary>
    public sealed record SimParcelObjectOwner(Guid OwnerId, bool IsGroupOwned, int Count, bool Online)
    {
        /// <summary>DataExtended.TimeStamp when the EventQueueGet server sends the extended row.</summary>
        public uint? MostRecentTimeStamp { get; init; }
    }

    public static partial class SimMessages
    {
        /// <summary>LLParcel::unpackMessage's fallback when a ParcelProperties has no MediaData block.</summary>
        public const string LegacyParcelMediaType = "video/vnd.secondlife.qt.legacy";
        public const string LegacyParcelMediaDescription = "No Description available without Server Upgrade";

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

        /// <summary>EjectUser (Low 167): flags 0 ejects, flags 1 ejects and bans, as callback_eject sends.</summary>
        internal static byte[] EjectUser(Guid agent, Guid session, Guid target, uint flags)
        {
            return ParcelModerationBody(agent, session, target, flags);
        }

        /// <summary>FreezeUser (Low 168): flags 0 freezes, flags 1 unfreezes, as callback_freeze sends.</summary>
        internal static byte[] FreezeUser(Guid agent, Guid session, Guid target, uint flags)
        {
            return ParcelModerationBody(agent, session, target, flags);
        }

        private static byte[] ParcelModerationBody(Guid agent, Guid session, Guid target, uint flags)
        {
            var body = AgentBody(agent, session, 16 + sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(target);
            writer.UInt32(flags);
            return body;
        }

        internal static bool TryReadParcelMediaUpdate(ReadOnlySpan<byte> body, out SimParcelMedia media)
        {
            media = default!;
            var reader = new FieldReader(body);
            if (reader.TryString8(out var url) == false
                || reader.TryGuid(out var mediaId) == false
                || reader.TryUInt8(out var autoScale) == false)
            {
                return false;
            }

            var mediaType = string.Empty;
            var description = string.Empty;
            var width = 0;
            var height = 0;
            byte loop = 0;
            if (reader.AtEnd == false)
            {
                if (reader.TryString8(out mediaType) == false
                    || reader.TryString8(out description) == false
                    || reader.TryInt32(out width) == false
                    || reader.TryInt32(out height) == false
                    || reader.TryUInt8(out loop) == false)
                {
                    return false;
                }
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            media = new SimParcelMedia(url, mediaId, autoScale, mediaType, description, width, height, loop);
            return true;
        }

        internal static bool TryReadParcelMediaCommand(ReadOnlySpan<byte> body, out SimParcelMediaCommand command)
        {
            command = default!;
            var reader = new FieldReader(body);
            if (reader.TryUInt32(out var flags) == false
                || reader.TryUInt32(out var kind) == false
                || reader.TryFloat32(out var time) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            command = new SimParcelMediaCommand(flags, kind, time);
            return true;
        }

        internal static bool TryReadParcelOverlay(ReadOnlySpan<byte> body, out int sequenceId, out byte[] data)
        {
            sequenceId = 0;
            data = [];
            var reader = new FieldReader(body);
            if (reader.TryInt32(out var sequence) == false
                || reader.TryBytes16(out var packed) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            sequenceId = sequence;
            data = packed;
            return true;
        }

        internal static byte[] ParcelPropertiesRequestById(Guid agent, Guid session, int sequenceId, int localId)
        {
            var body = AgentBody(agent, session, 2 * sizeof(int));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Int32(sequenceId);
            writer.Int32(localId);
            return body;
        }

        internal static byte[] ParcelObjectOwnersRequest(Guid agent, Guid session, int localId)
        {
            var body = AgentBody(agent, session, sizeof(int));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Int32(localId);
            return body;
        }

        internal static bool TryReadParcelObjectOwnersReply(ReadOnlySpan<byte> body,
            out IReadOnlyList<SimParcelObjectOwner> owners)
        {
            owners = Array.Empty<SimParcelObjectOwner>();
            var reader = new FieldReader(body);
            if (reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimParcelObjectOwner[count];
            for (var index = 0; index < rows.Length; index++)
            {
                if (reader.TryGuid(out var ownerId) == false
                    || reader.TryBool(out var groupOwned) == false
                    || reader.TryInt32(out var objectCount) == false
                    || reader.TryBool(out var online) == false)
                {
                    return false;
                }

                rows[index] = new SimParcelObjectOwner(ownerId, groupOwned, objectCount, online);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            owners = Array.AsReadOnly(rows);
            return true;
        }

        internal static byte[] ParcelAccessListRequest(Guid agent, Guid session, uint flags, int localId)
        {
            var body = AgentBody(agent, session, 3 * sizeof(int));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Int32(0); // SequenceID
            writer.UInt32(flags);
            writer.Int32(localId);
            return body;
        }

        internal static bool TryReadParcelAccessListReply(ReadOnlySpan<byte> body, out Guid agent, out uint flags,
            out int localId, out SimParcelAccessEntry[] entries)
        {
            agent = Guid.Empty;
            flags = 0;
            localId = 0;
            entries = [];
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var replyAgent) == false
                || reader.TryInt32(out _) == false
                || reader.TryUInt32(out var replyFlags) == false
                || reader.TryInt32(out var replyLocalId) == false
                || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimParcelAccessEntry[count];
            for (var index = 0; index < rows.Length; index++)
            {
                if (reader.TryGuid(out var id) == false
                    || reader.TryInt32(out var time) == false
                    || reader.TryUInt32(out var rowFlags) == false)
                {
                    return false;
                }

                rows[index] = new SimParcelAccessEntry(id, time, rowFlags);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            agent = replyAgent;
            flags = replyFlags;
            localId = replyLocalId;
            entries = rows;
            return true;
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
                || reader.TryUInt8(out var snapSelection) == false
                || reader.TryInt32(out var selfCount) == false
                || reader.TryInt32(out var otherCount) == false
                || reader.TryInt32(out var publicCount) == false
                || reader.TryInt32(out var localId) == false
                || reader.TryGuid(out var ownerId) == false
                || reader.TryUInt8(out var isGroupOwned) == false
                || reader.TryUInt32(out var auctionId) == false
                || reader.TryInt32(out var claimDate) == false
                || reader.TryInt32(out var claimPrice) == false
                || reader.TryInt32(out var rentPrice) == false
                || reader.TryVector(out var aabbMin) == false
                || reader.TryVector(out var aabbMax) == false
                || reader.TryBytes16(out var bitmap) == false
                || reader.TryInt32(out var area) == false
                || reader.TryUInt8(out var status) == false
                || reader.TryInt32(out var simWideMaxPrims) == false
                || reader.TryInt32(out var simWideTotalPrims) == false
                || reader.TryInt32(out var maxPrims) == false
                || reader.TryInt32(out var totalPrims) == false
                || reader.TryInt32(out var ownerPrims) == false
                || reader.TryInt32(out var groupPrims) == false
                || reader.TryInt32(out var otherPrims) == false
                || reader.TryInt32(out var selectedPrims) == false
                || reader.TryFloat32(out var primBonus) == false
                || reader.TryInt32(out var otherCleanTime) == false
                || reader.TryUInt32(out var parcelFlags) == false
                || reader.TryInt32(out var salePrice) == false
                || reader.TryString8(out var name) == false
                || reader.TryString8(out var description) == false
                || reader.TryString8(out var musicUrl) == false
                || reader.TryString8(out var mediaUrl) == false
                || reader.TryGuid(out var mediaId) == false
                || reader.TryUInt8(out var mediaAutoScale) == false
                || reader.TryGuid(out var groupId) == false
                || reader.TryInt32(out var passPrice) == false
                || reader.TryFloat32(out var passHours) == false
                || reader.TryUInt8(out var category) == false
                || reader.TryGuid(out var authBuyerId) == false
                || reader.TryGuid(out var snapshotId) == false
                || reader.TryVector(out var userLocation) == false
                || reader.TryVector(out var userLookAt) == false
                || reader.TryUInt8(out var landingType) == false
                || reader.TryUInt8(out var regionPushOverride) == false
                || reader.TryUInt8(out var denyAnonymous) == false
                || reader.TryUInt8(out var denyIdentified) == false
                || reader.TryUInt8(out var denyTransacted) == false)
            {
                return false;
            }

            // The trailing single blocks were added later; each is read only when the simulator sent it.
            // LLViewerParcelMgr::processParcelProperties defaults the region access/environment overrides to
            // true when their blocks are absent (llviewerparcelmgr.cpp:1585-1586,1676-1690).
            var denyAgeUnverified = false;
            if (reader.Remaining > 0 && reader.TryUInt8(out var ageDeny) == true)
            {
                denyAgeUnverified = ageDeny != 0;
            }
            var allowAccess = true;
            if (reader.Remaining > 0 && reader.TryUInt8(out var access) == true)
            {
                allowAccess = access != 0;
            }
            var environmentVersion = 0;
            var allowEnvironmentOverride = true;
            if (reader.Remaining >= sizeof(int) + sizeof(byte)
                && reader.TryInt32(out var environment) == true
                && reader.TryUInt8(out var environmentOverride) == true)
            {
                environmentVersion = environment;
                allowEnvironmentOverride = environmentOverride != 0;
            }

            properties = new SimParcelProperties(requestResult, sequenceId, localId, ownerId, isGroupOwned != 0, groupId, area,
                parcelFlags, salePrice, name, description, musicUrl, mediaUrl, mediaId, passPrice, passHours, category,
                claimPrice, rentPrice, otherCleanTime, maxPrims, totalPrims, ownerPrims, groupPrims, otherPrims, primBonus,
                landingType, regionPushOverride != 0, denyAnonymous != 0, denyIdentified != 0, denyTransacted != 0,
                allowAccess, status)
            {
                SnapSelection = snapSelection != 0,
                SelfCount = selfCount,
                OtherCount = otherCount,
                PublicCount = publicCount,
                AuctionId = auctionId,
                ClaimDate = claimDate,
                AabbMin = aabbMin,
                AabbMax = aabbMax,
                Bitmap = bitmap,
                SimWideMaxPrims = simWideMaxPrims,
                SimWideTotalPrims = simWideTotalPrims,
                SelectedPrims = selectedPrims,
                MediaAutoScale = mediaAutoScale,
                // The UDP template has no MediaData block; LLParcel::unpackMessage falls back to the legacy
                // QuickTime media description until ParcelMediaUpdate supplies the current values.
                MediaType = LegacyParcelMediaType,
                MediaDescription = LegacyParcelMediaDescription,
                MediaLoop = 1,
                AuthBuyerId = authBuyerId,
                SnapshotId = snapshotId,
                UserLocation = userLocation,
                UserLookAt = userLookAt,
                RegionDenyAgeUnverified = denyAgeUnverified,
                ParcelEnvironmentVersion = environmentVersion,
                RegionAllowEnvironmentOverride = allowEnvironmentOverride,
            };
            return true;
        }
    }
}
