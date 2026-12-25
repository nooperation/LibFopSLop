using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>Read-only parcel fields from ParcelProperties (High 23); buy/manage flows are excluded.</summary>
    public sealed record SimParcelProperties(
        int RequestResult,
        int SequenceId,
        int LocalId,
        Guid OwnerId,
        bool IsGroupOwned,
        Guid GroupId,
        int Area,
        uint ParcelFlags,
        int SalePrice,
        string Name,
        string Description,
        string MusicUrl,
        string MediaUrl,
        Guid MediaId,
        int PassPrice,
        float PassHours,
        byte Category,
        int ClaimPrice,
        int RentPrice,
        int OtherCleanTime,
        int MaxPrims,
        int TotalPrims,
        int OwnerPrims,
        int GroupPrims,
        int OtherPrims,
        float PrimBonus,
        byte LandingType,
        bool RegionPushOverride,
        bool DenyAnonymous,
        bool DenyIdentified,
        bool DenyTransacted,
        bool AllowAccessOverride,
        byte Status)
    {
        public bool AllowsFly => (ParcelFlags & (1u << 0)) != 0;
        public bool AllowsOtherScripts => (ParcelFlags & (1u << 1)) != 0;
        public bool AllowsGroupScripts => (ParcelFlags & (1u << 25)) != 0;
        public bool AllowsCreateObjects => (ParcelFlags & (1u << 6)) != 0;
        public bool AllowsGroupObjects => (ParcelFlags & (1u << 26)) != 0;
        public bool AllowsVoiceChat => (ParcelFlags & (1u << 29)) != 0;
        public bool RestrictsPushObject => (ParcelFlags & (1u << 21)) != 0;
        /// <summary>PF_ALLOW_DAMAGE: damage combat is enabled, so Safe is off.</summary>
        public bool AllowsDamage => (ParcelFlags & (1u << 5)) != 0;
        /// <summary>PF_SHOW_DIRECTORY: the parcel can appear in search results.</summary>
        public bool ShowsInSearch => (ParcelFlags & (1u << 12)) != 0;
        /// <summary>PF_MATURE_PUBLISH: the parcel content is marked moderate.</summary>
        public bool IsModeratePublish => (ParcelFlags & (1u << 18)) != 0;
        /// <summary>PF_ALLOW_ALL_OBJECT_ENTRY: objects from other parcels may enter.</summary>
        public bool AllowsAllObjectEntry => (ParcelFlags & (1u << 27)) != 0;
        /// <summary>PF_ALLOW_GROUP_OBJECT_ENTRY: group objects may enter from other parcels.</summary>
        public bool AllowsGroupObjectEntry => (ParcelFlags & (1u << 28)) != 0;
        /// <summary>PF_USE_ESTATE_VOICE_CHAN: voice is not restricted to this parcel.</summary>
        public bool UsesEstateVoiceChannel => (ParcelFlags & (1u << 30)) != 0;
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
        /// <summary>PF_FOR_SALE: the parcel is listed for sale.</summary>
        public bool ForSale => (ParcelFlags & (1u << 2)) != 0;
        /// <summary>PF_ALLOW_TERRAFORM: anyone allowed to edit the land may terraform it.</summary>
        public bool AllowsTerraform => (ParcelFlags & (1u << 4)) != 0;
        /// <summary>PF_ALLOW_DEED_TO_GROUP: the parcel permits deeding to its group.</summary>
        public bool AllowsDeedToGroup => (ParcelFlags & (1u << 13)) != 0;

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
        /// <summary>ParcelExtendedFlags: media on a prim is restricted to this parcel.</summary>
        public bool ObscureMoap { get; init; }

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
    public sealed record SimParcelMedia(string Url, Guid MediaId, byte AutoScale, string MediaType, string Description, int Width, int Height, byte Loop);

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

        internal static byte[] ParcelPropertiesRequest(Guid agent, Guid session, int sequenceId, float west, float south, float east, float north, bool snapSelection)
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

        /// <summary>
        /// Builds ParcelAccessListUpdate (Low 217, Zerocoded) exactly as llviewerparcelmgr.cpp:2186-2246:
        /// one transaction id, SequenceID starting at 1, Sections = ceil(count/48), up to 48 rows per packet
        /// because the viewer tests its 1200-byte send total before adding the next 24-byte row, and one null
        /// placeholder row with Sections=0 for an empty list.
        /// </summary>
        internal static IReadOnlyList<byte[]> ParcelAccessListUpdate(Guid agent, Guid session, Guid transaction, uint flags, int localId, IReadOnlyList<(Guid Id, int Time, uint Flags)> entries)
        {
            ArgumentNullException.ThrowIfNull(entries);
            const int MaximumSendTotal = 1200;
            const int MaximumEntriesPerPacket = 48;
            const int RowSize = 16 + sizeof(int) + sizeof(uint);
            var sections = entries.Count == 0
                ? 0
                : (entries.Count + MaximumEntriesPerPacket - 1) / MaximumEntriesPerPacket;
            var packets = new List<byte[]>();
            var index = 0;
            var initial = true;
            do
            {
                var placeholder = initial && entries.Count == 0;
                initial = false;
                var start = index;
                var sendTotal = AgentDataSize + sizeof(uint) + sizeof(int) + 16 + sizeof(int) + sizeof(int);
                if (placeholder)
                {
                    sendTotal += RowSize;
                }
                else
                {
                    while (index < entries.Count && sendTotal < MaximumSendTotal)
                    {
                        index++;
                        sendTotal += RowSize;
                    }
                }

                var rows = placeholder ? 1 : index - start;
                var body = AgentBody(agent, session, sizeof(uint) + sizeof(int) + 16 + sizeof(int) + sizeof(int) + BlockCountSize + rows * RowSize);
                var writer = new FieldWriter(body.AsSpan(AgentDataSize));
                writer.UInt32(flags);
                writer.Int32(localId);
                writer.Guid(transaction);
                writer.Int32(packets.Count + 1); // SequenceID
                writer.Int32(sections);
                writer.BlockCount(checked((byte)rows));
                if (placeholder)
                {
                    writer.Guid(Guid.Empty);
                    writer.Int32(0);
                    writer.UInt32(0);
                }
                else
                {
                    for (var row = start; row < index; row++)
                    {
                        writer.Guid(entries[row].Id);
                        writer.Int32(entries[row].Time);
                        writer.UInt32(entries[row].Flags);
                    }
                }

                packets.Add(body);
            }
            while (index < entries.Count);
            return packets;
        }

        /// <summary>
        /// ParcelReturnObjects (Low 199, Zerocoded): the viewer always sends one null TaskID row and an
        /// OwnerIDs block that holds the supplied owners for RT_LIST or a single null row otherwise.
        /// </summary>
        internal static byte[] ParcelReturnObjects(Guid agent, Guid session, int localId, uint returnType, IReadOnlyList<Guid>? ownerIds)
        {
            var owners = ownerIds is { Count: > 0 } ? ownerIds : [Guid.Empty];
            var body = AgentBody(
                agent,
                session,
                sizeof(int) + sizeof(uint)
                + BlockCountSize + GuidSize + BlockCountSize + owners.Count * GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Int32(localId);
            writer.UInt32(returnType);
            writer.BlockCount(1); // TaskIDs: the viewer's dummy null row.
            writer.Guid(Guid.Empty);
            writer.BlockCount(checked((byte)owners.Count)); // OwnerIDs
            foreach (var owner in owners)
            {
                writer.Guid(owner);
            }

            return body;
        }

        /// <summary>
        /// ParcelSelectObjects (Low 202, Zerocoded): highlights objects by owner relation or by the supplied
        /// ids; an empty list still sends the viewer's single null ReturnID row.
        /// </summary>
        internal static byte[] ParcelSelectObjects(Guid agent, Guid session, int localId, uint returnType, IReadOnlyList<Guid>? returnIds)
        {
            var ids = returnIds is { Count: > 0 } ? returnIds : [Guid.Empty];
            var body = AgentBody(agent, session, sizeof(int) + sizeof(uint) + BlockCountSize + ids.Count * GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Int32(localId);
            writer.UInt32(returnType);
            writer.BlockCount(checked((byte)ids.Count)); // ReturnIDs
            foreach (var id in ids)
            {
                writer.Guid(id);
            }

            return body;
        }

        /// <summary>ParcelSetOtherCleanTime (Low 200, Zerocoded): LocalID and OtherCleanTime in minutes.</summary>
        internal static byte[] ParcelSetOtherCleanTime(Guid agent, Guid session, int localId, int otherCleanTime)
        {
            var body = AgentBody(agent, session, sizeof(int) + sizeof(int));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Int32(localId);
            writer.Int32(otherCleanTime);
            return body;
        }

        /// <summary>ParcelDeedToGroup (Low 207, Unencoded): AgentData plus GroupID and the parcel LocalID.</summary>
        internal static byte[] ParcelDeedToGroup(Guid agent, Guid session, Guid groupId, int localId)
        {
            var body = AgentBody(agent, session, GuidSize + sizeof(int));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId);
            writer.Int32(localId);
            return body;
        }

        /// <summary>ParcelRelease (Low 212, Unencoded): AgentData plus the parcel LocalID.</summary>
        internal static byte[] ParcelRelease(Guid agent, Guid session, int localId)
        {
            var body = AgentBody(agent, session, sizeof(int));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Int32(localId);
            return body;
        }

        /// <summary>ParcelBuyPass (Low 206, Unencoded): AgentData plus the parcel LocalID.</summary>
        internal static byte[] ParcelBuyPass(Guid agent, Guid session, int localId)
        {
            var body = AgentBody(agent, session, sizeof(int));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Int32(localId);
            return body;
        }

        /// <summary>ParcelReclaim (Low 208, Unencoded): AgentData plus the parcel LocalID.</summary>
        internal static byte[] ParcelReclaim(Guid agent, Guid session, int localId)
        {
            var body = AgentBody(agent, session, sizeof(int));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Int32(localId);
            return body;
        }

        /// <summary>
        /// ModifyLand (Low 124, Zerocoded): AgentData, ModifyBlock(action, deprecated brush index, seconds,
        /// height), one ParcelData row and one ModifyBlockExtended row with the exact brush size.
        /// </summary>
        internal static byte[] ModifyLand(
            Guid agent,
            Guid session,
            byte action,
            byte brushIndex,
            float seconds,
            float height,
            int localId,
            float west,
            float south,
            float east,
            float north,
            float brushSize)
        {
            var body = AgentBody(
                agent,
                session,
                2 * sizeof(byte) + 2 * sizeof(float)
                + BlockCountSize + sizeof(int) + 4 * sizeof(float)
                + BlockCountSize + sizeof(float));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt8(action);
            writer.UInt8(brushIndex);
            writer.Float32(seconds);
            writer.Float32(height);
            writer.BlockCount(1); // ParcelData
            writer.Int32(localId);
            writer.Float32(west);
            writer.Float32(south);
            writer.Float32(east);
            writer.Float32(north);
            writer.BlockCount(1); // ModifyBlockExtended
            writer.Float32(brushSize);
            return body;
        }

        /// <summary>UndoLand (Low 77, Unencoded): the AgentData block only.</summary>
        internal static byte[] UndoLand(Guid agent, Guid session)
        {
            return AgentBody(agent, session, 0);
        }

        /// <summary>
        /// ParcelPropertiesUpdate (Low 198, Zerocoded): the UDP fallback when the capability is absent. Flags is
        /// the viewer's selector 1, and the remaining ParcelData fields mirror LLParcel::packMessage.
        /// </summary>
        internal static byte[] ParcelPropertiesUpdate(Guid agent, Guid session, SimParcelProperties parcel)
        {
            var nameSize = StringPayloadSize(parcel.Name, terminateEmpty: true);
            var descSize = StringPayloadSize(parcel.Description, terminateEmpty: true);
            var musicSize = StringPayloadSize(parcel.MusicUrl, terminateEmpty: true);
            var mediaSize = StringPayloadSize(parcel.MediaUrl, terminateEmpty: true);
            var body = AgentBody(
                agent,
                session,
                4 * sizeof(int)
                + nameSize + descSize + musicSize + mediaSize + 4 * sizeof(byte)
                + GuidSize + sizeof(byte) + GuidSize + sizeof(int) + sizeof(float) + sizeof(byte)
                + GuidSize + GuidSize + VectorSize + VectorSize + sizeof(byte));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Int32(parcel.LocalId);
            writer.UInt32(1); // Flags
            writer.UInt32(parcel.ParcelFlags);
            writer.Int32(parcel.SalePrice);
            writer.String8(parcel.Name, terminateEmpty: true);
            writer.String8(parcel.Description, terminateEmpty: true);
            writer.String8(parcel.MusicUrl, terminateEmpty: true);
            writer.String8(parcel.MediaUrl, terminateEmpty: true);
            writer.Guid(parcel.MediaId);
            writer.UInt8(parcel.MediaAutoScale);
            writer.Guid(parcel.GroupId);
            writer.Int32(parcel.PassPrice);
            writer.Float32(parcel.PassHours);
            writer.UInt8(parcel.Category);
            writer.Guid(parcel.AuthBuyerId);
            writer.Guid(parcel.SnapshotId);
            writer.Vector(parcel.UserLocation);
            writer.Vector(parcel.UserLookAt);
            writer.UInt8(parcel.LandingType);
            return body;
        }

        /// <summary>ParcelDivide (Low 211, Unencoded): AgentData plus the region-local selection rectangle.</summary>
        internal static byte[] ParcelDivide(Guid agent, Guid session, float west, float south, float east, float north)
        {
            return ParcelBoundsBody(agent, session, west, south, east, north);
        }

        /// <summary>ParcelJoin (Low 210, Unencoded): AgentData plus the region-local selection rectangle.</summary>
        internal static byte[] ParcelJoin(Guid agent, Guid session, float west, float south, float east, float north)
        {
            return ParcelBoundsBody(agent, session, west, south, east, north);
        }

        private static byte[] ParcelBoundsBody(Guid agent, Guid session, float west, float south, float east, float north)
        {
            var body = AgentBody(agent, session, 4 * sizeof(float));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Float32(west);
            writer.Float32(south);
            writer.Float32(east);
            writer.Float32(north);
            return body;
        }

        /// <summary>
        /// ParcelClaim (Low 209, Zerocoded): AgentData, Data(GroupID, IsGroupOwned, Final) and one
        /// ParcelData rectangle row. The viewer always sets Final so an escrow buy is never attempted.
        /// </summary>
        internal static byte[] ParcelClaim(Guid agent, Guid session, Guid groupId, bool isGroupOwned, float west, float south, float east, float north)
        {
            var body = AgentBody(agent, session, GuidSize + 2 * sizeof(byte) + BlockCountSize + 4 * sizeof(float));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId);
            writer.Bool(isGroupOwned);
            writer.Bool(true); // Final
            writer.BlockCount(1); // ParcelData
            writer.Float32(west);
            writer.Float32(south);
            writer.Float32(east);
            writer.Float32(north);
            return body;
        }

        /// <summary>
        /// ParcelBuy (Low 213, Zerocoded): AgentData, Data(GroupID, IsGroupOwned, RemoveContribution,
        /// LocalID, Final) and ParcelData(Price, Area), with Final always true.
        /// </summary>
        internal static byte[] ParcelBuy(Guid agent, Guid session, Guid groupId, bool isGroupOwned, bool removeContribution, int localId, int price, int area)
        {
            var body = AgentBody(agent, session, GuidSize + 3 * sizeof(byte) + sizeof(int) + 2 * sizeof(int));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId);
            writer.Bool(isGroupOwned);
            writer.Bool(removeContribution);
            writer.Int32(localId);
            writer.Bool(true); // Final
            writer.Int32(price);
            writer.Int32(area);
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

        /// <summary>ForceObjectSelect (Low 205): Header ResetList, then the local ids of the objects to outline.</summary>
        internal static bool TryReadForceObjectSelect(ReadOnlySpan<byte> body, out bool resetList, out IReadOnlyList<uint> localIds)
        {
            localIds = [];
            var reader = new FieldReader(body);
            if (reader.TryBool(out resetList) == false || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var ids = new uint[count];
            for (var index = 0; index < ids.Length; index++)
            {
                if (reader.TryUInt32(out ids[index]) == false)
                {
                    return false;
                }
            }

            localIds = ids;
            return reader.AtEnd;
        }

        internal static bool TryReadParcelObjectOwnersReply(ReadOnlySpan<byte> body, out IReadOnlyList<SimParcelObjectOwner> owners)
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

        internal static bool TryReadParcelAccessListReply(ReadOnlySpan<byte> body, out Guid agent, out uint flags, out int localId, out SimParcelAccessEntry[] entries)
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

            properties = new SimParcelProperties(
                requestResult,
                sequenceId,
                localId,
                ownerId,
                isGroupOwned != 0,
                groupId,
                area,
                parcelFlags,
                salePrice,
                name,
                description,
                musicUrl,
                mediaUrl,
                mediaId,
                passPrice,
                passHours,
                category,
                claimPrice,
                rentPrice,
                otherCleanTime,
                maxPrims,
                totalPrims,
                ownerPrims,
                groupPrims,
                otherPrims,
                primBonus,
                landingType,
                regionPushOverride != 0,
                denyAnonymous != 0,
                denyIdentified != 0,
                denyTransacted != 0,
                allowAccess,
                status)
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
