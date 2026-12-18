using System.Buffers.Binary;
using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>
    /// Reads EventQueueGet message bodies. EQ delivers the same template blocks as UDP but as LLSD maps keyed by
    /// block name whose values are arrays of field maps (llsdmessagereader.cpp:43-110); U64/IPADDR fields are
    /// binary scalars, vectors are three-real arrays and UUIDs are LLSD UUID/tag strings.
    /// </summary>
    public static partial class SimMessages
    {
        internal static bool TryReadParcelPropertiesLlsd(LlsdXml.Value body, out SimParcelProperties properties)
        {
            properties = default!;
            if (TryBlock(body, "ParcelData", out var data) == false)
            {
                return false;
            }

            var requestResult = Int(data, "RequestResult");
            var sequenceId = Int(data, "SequenceID");
            var snapSelection = Bool(data, "SnapSelection");
            var selfCount = Int(data, "SelfCount");
            var otherCount = Int(data, "OtherCount");
            var publicCount = Int(data, "PublicCount");
            var localId = Int(data, "LocalID");
            var ownerId = Uuid(data, "OwnerID");
            var isGroupOwned = Bool(data, "IsGroupOwned");
            var auctionId = UInt(data, "AuctionID");
            var claimDate = Int(data, "ClaimDate");
            var claimPrice = Int(data, "ClaimPrice");
            var rentPrice = Int(data, "RentPrice");
            var aabbMin = Vector(data, "AABBMin");
            var aabbMax = Vector(data, "AABBMax");
            var bitmap = Bytes(data, "Bitmap");
            var area = Int(data, "Area");
            var status = (byte)Int(data, "Status");
            var simWideMaxPrims = Int(data, "SimWideMaxPrims");
            var simWideTotalPrims = Int(data, "SimWideTotalPrims");
            var maxPrims = Int(data, "MaxPrims");
            var totalPrims = Int(data, "TotalPrims");
            var ownerPrims = Int(data, "OwnerPrims");
            var groupPrims = Int(data, "GroupPrims");
            var otherPrims = Int(data, "OtherPrims");
            var selectedPrims = Int(data, "SelectedPrims");
            var primBonus = Float(data, "ParcelPrimBonus");
            var otherCleanTime = Int(data, "OtherCleanTime");
            var parcelFlags = UInt(data, "ParcelFlags");
            var salePrice = Int(data, "SalePrice");
            var name = Text(data, "Name");
            var description = Text(data, "Desc");
            var musicUrl = Text(data, "MusicURL");
            var mediaUrl = Text(data, "MediaURL");
            var mediaId = Uuid(data, "MediaID");
            var mediaAutoScale = (byte)Int(data, "MediaAutoScale");
            var groupId = Uuid(data, "GroupID");
            var passPrice = Int(data, "PassPrice");
            var passHours = Float(data, "PassHours");
            var category = (byte)Int(data, "Category");
            var authBuyerId = Uuid(data, "AuthBuyerID");
            var snapshotId = Uuid(data, "SnapshotID");
            var userLocation = Vector(data, "UserLocation");
            var userLookAt = Vector(data, "UserLookAt");
            var landingType = (byte)Int(data, "LandingType");
            var regionPushOverride = Bool(data, "RegionPushOverride");
            var denyAnonymous = Bool(data, "RegionDenyAnonymous");
            var denyIdentified = Bool(data, "RegionDenyIdentified");
            var denyTransacted = Bool(data, "RegionDenyTransacted");
            // Absent optional blocks default both region overrides to true, as processParcelProperties does.
            var allowAccess = TryBlock(body, "RegionAllowAccessBlock", out var accessBlock) == false
                || Bool(accessBlock, "RegionAllowAccessOverride");
            var denyAgeUnverified = TryBlock(body, "AgeVerificationBlock", out var ageBlock) && Bool(ageBlock, "RegionDenyAgeUnverified");
            var environmentVersion = 0;
            var allowEnvironmentOverride = true;
            if (TryBlock(body, "ParcelEnvironmentBlock", out var environmentBlock) == true)
            {
                environmentVersion = Int(environmentBlock, "ParcelEnvironmentVersion");
                allowEnvironmentOverride = Bool(environmentBlock, "RegionAllowEnvironmentOverride");
            }

            // MediaData and MediaLinkSharing are EQ-only blocks the viewer applies on top of the core fields.
            var mediaType = LegacyParcelMediaType;
            var mediaDescription = LegacyParcelMediaDescription;
            var mediaLoop = (byte)1;
            var mediaWidth = 0;
            var mediaHeight = 0;
            if (TryBlock(body, "MediaData", out var media) == true)
            {
                mediaDescription = Text(media, "MediaDesc");
                mediaType = Text(media, "MediaType");
                mediaWidth = Int(media, "MediaWidth");
                mediaHeight = Int(media, "MediaHeight");
                mediaLoop = (byte)Int(media, "MediaLoop");
            }

            string? mediaCurrentUrl = null;
            bool? mediaAllowNavigate = null;
            bool? mediaPreventCameraZoom = null;
            float? mediaUrlTimeout = null;
            if (TryBlock(body, "MediaLinkSharing", out var sharing) == true)
            {
                mediaCurrentUrl = Text(sharing, "MediaCurrentURL");
                mediaAllowNavigate = Bool(sharing, "MediaAllowNavigate");
                mediaPreventCameraZoom = Bool(sharing, "MediaPreventCameraZoom");
                mediaUrlTimeout = Float(sharing, "MediaURLTimeout");
            }

            // LLParcel::unpackMessage treats the three limit fields as a set: all three present means new data.
            var hasSeeAvs = data.Entries.ContainsKey("SeeAVs");
            var hasAnyAvSounds = data.Entries.ContainsKey("AnyAVSounds");
            var hasGroupAvSounds = data.Entries.ContainsKey("GroupAVSounds");
            var hasNewParcelLimitData = hasSeeAvs && hasAnyAvSounds && hasGroupAvSounds;

            properties = new SimParcelProperties(
                requestResult,
                sequenceId,
                localId,
                ownerId,
                isGroupOwned,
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
                regionPushOverride,
                denyAnonymous,
                denyIdentified,
                denyTransacted,
                allowAccess,
                status)
            {
                SnapSelection = snapSelection,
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
                AuthBuyerId = authBuyerId,
                SnapshotId = snapshotId,
                UserLocation = userLocation,
                UserLookAt = userLookAt,
                RegionDenyAgeUnverified = denyAgeUnverified,
                ParcelEnvironmentVersion = environmentVersion,
                RegionAllowEnvironmentOverride = allowEnvironmentOverride,
                MediaType = mediaType,
                MediaDescription = mediaDescription,
                MediaWidth = mediaWidth,
                MediaHeight = mediaHeight,
                MediaLoop = mediaLoop,
                MediaCurrentUrl = mediaCurrentUrl,
                MediaAllowNavigate = mediaAllowNavigate,
                MediaPreventCameraZoom = mediaPreventCameraZoom,
                MediaUrlTimeout = mediaUrlTimeout,
                SeeAvs = hasNewParcelLimitData ? Bool(data, "SeeAVs") : null,
                AllowAnyAvSounds = hasNewParcelLimitData ? Bool(data, "AnyAVSounds") : null,
                AllowGroupAvSounds = hasNewParcelLimitData ? Bool(data, "GroupAVSounds") : null,
                HasNewParcelLimitData = hasNewParcelLimitData,
                ObscureMoap = Bool(data, "ObscureMOAP") || Bool(data, "obscure_moap"),
            };
            return true;
        }

        internal static bool TryReadParcelObjectOwnersLlsd(LlsdXml.Value body, out IReadOnlyList<SimParcelObjectOwner> owners)
        {
            owners = Array.Empty<SimParcelObjectOwner>();
            var rows = Blocks(body, "Data");
            if (rows is null)
            {
                return false;
            }

            var result = new SimParcelObjectOwner[rows.Count];
            var extended = Blocks(body, "DataExtended");
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                result[index] = new SimParcelObjectOwner(Uuid(row, "OwnerID"), Bool(row, "IsGroupOwned"), Int(row, "Count"), Bool(row, "OnlineStatus"))
                {
                    MostRecentTimeStamp = extended is not null && index < extended.Count
                        ? UInt(extended[index], "TimeStamp")
                        : null,
                };
            }

            owners = Array.AsReadOnly(result);
            return true;
        }

        internal static bool TryReadLandStatReplyLlsd(LlsdXml.Value body, out SimLandStatReport report)
        {
            report = default!;
            if (TryBlock(body, "RequestData", out var request) == false)
            {
                return false;
            }

            var rows = Blocks(body, "ReportData") ?? [];
            var extended = Blocks(body, "DataExtended");
            var entries = new SimLandStatEntry[rows.Count];
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                var extra = extended is not null && index < extended.Count ? extended[index] : null;
                entries[index] = new SimLandStatEntry(
                    UInt(row, "TaskLocalID"),
                    Uuid(row, "TaskID"),
                    Float(row, "LocationX"),
                    Float(row, "LocationY"),
                    Float(row, "LocationZ"),
                    Float(row, "Score"),
                    Text(row, "TaskName"),
                    Text(row, "OwnerName"))
                {
                    MostRecentTimeStamp = extra is null ? null : UInt(extra, "TimeStamp"),
                    MonoScore = extra is null ? null : Float(extra, "MonoScore"),
                    PublicUrls = extra is null ? null : Int(extra, "PublicURLs"),
                    ParcelName = extra is null ? null : Text(extra, "ParcelName"),
                    ScriptSize = extra is null ? null : Float(extra, "Size"),
                };
            }

            report = new SimLandStatReport(UInt(request, "ReportType"), UInt(request, "RequestFlags"), UInt(request, "TotalObjectCount"), Array.AsReadOnly(entries));
            return true;
        }

        internal static bool TryReadPlacesReplyLlsd(LlsdXml.Value body, out SimPlacesReply reply)
        {
            reply = default!;
            if (TryBlock(body, "AgentData", out var agentData) == false
                || TryBlock(body, "TransactionData", out var transaction) == false)
            {
                return false;
            }

            var rows = Blocks(body, "QueryData") ?? [];
            var places = new SimPlaceRow[rows.Count];
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                places[index] = new SimPlaceRow(
                    Uuid(row, "OwnerID"),
                    Text(row, "Name"),
                    Text(row, "Desc"),
                    Int(row, "ActualArea"),
                    Int(row, "BillableArea"),
                    (byte)Int(row, "Flags"),
                    Float(row, "GlobalX"),
                    Float(row, "GlobalY"),
                    Float(row, "GlobalZ"),
                    Text(row, "SimName"),
                    Uuid(row, "SnapshotID"),
                    Float(row, "Dwell"),
                    Int(row, "Price"));
            }

            reply = new SimPlacesReply(Uuid(agentData, "AgentID"), Uuid(agentData, "QueryID"), Uuid(transaction, "TransactionID"), Array.AsReadOnly(places));
            return true;
        }

        internal static bool TryReadTeleportFailureLlsd(LlsdXml.Value body, out SimTeleportFailure failure)
        {
            failure = null!;
            if (TryBlock(body, "Info", out var info) == false)
            {
                return false;
            }

            var alerts = Blocks(body, "AlertInfo") ?? [];
            var rows = new SimTeleportAlert[alerts.Count];
            for (var index = 0; index < rows.Length; index++)
            {
                rows[index] = new SimTeleportAlert(Text(alerts[index], "Message"), Text(alerts[index], "ExtraParams"));
            }

            failure = new SimTeleportFailure(Uuid(info, "AgentID"), Text(info, "Reason"))
            {
                Alerts = Array.AsReadOnly(rows),
            };
            return true;
        }

        internal static bool TryReadCoarseLocationsLlsd(LlsdXml.Value body, int maximumAvatars, out CoarseLocations locations)
        {
            locations = new CoarseLocations(-1, -1, Array.Empty<CoarseAvatarLocation>());
            var rows = Blocks(body, "Location");
            if (rows is null || rows.Count > maximumAvatars || TryBlock(body, "Index", out var index) == false)
            {
                return false;
            }

            var agentRows = Blocks(body, "AgentData") ?? [];
            if (agentRows.Count != 0 && agentRows.Count != rows.Count)
            {
                return false;
            }

            var youIndex = Int(index, "You", -1);
            var preyIndex = Int(index, "Prey", -1);
            var avatars = new List<CoarseAvatarLocation>(rows.Count);
            CoarseAvatarLocation? prey = null;
            for (var position = 0; position < rows.Count; position++)
            {
                var row = rows[position];
                var agentId = agentRows.Count == 0 ? Guid.Empty : Uuid(agentRows[position], "AgentID");
                var location = new CoarseAvatarLocation(agentId, (byte)Int(row, "X"), (byte)Int(row, "Y"), (byte)Int(row, "Z"));
                if (position == preyIndex)
                {
                    prey = location;
                }

                // The EQ handler treats the tracked target specially and omits it from the map rows as well as you.
                if (position != youIndex && position != preyIndex)
                {
                    avatars.Add(location);
                }
            }

            locations = new CoarseLocations(youIndex, preyIndex, avatars.AsReadOnly()) { Prey = prey };
            return true;
        }

        internal static bool TryReadTeleportFinishLlsd(LlsdXml.Value body, out SimTeleportFinish finish)
        {
            finish = default;
            if (TryBlock(body, "Info", out var info) == false
                || TryEndpoint(info, "SimIP", "SimPort", out var endpoint) == false)
            {
                return false;
            }

            finish = new SimTeleportFinish(Uuid(info, "AgentID"), UInt(info, "LocationID"),
                endpoint with { RegionHandle = U64(info, "RegionHandle") }, Text(info, "SeedCapability"),
                (byte)Int(info, "SimAccess"), UInt(info, "TeleportFlags"));
            return true;
        }

        internal static bool TryReadCrossedRegionLlsd(LlsdXml.Value body, out SimCrossedRegion region)
        {
            region = default;
            if (TryBlock(body, "AgentData", out var agentData) == false
                || TryBlock(body, "RegionData", out var regionData) == false
                || TryEndpoint(regionData, "SimIP", "SimPort", out var endpoint) == false
                || TryBlock(body, "Info", out var info) == false)
            {
                return false;
            }

            var handle = U64(regionData, "RegionHandle");
            if (handle != 0)
            {
                endpoint = endpoint with { RegionHandle = handle };
            }

            region = new SimCrossedRegion(Uuid(agentData, "AgentID"), Uuid(agentData, "SessionID"), endpoint, Text(regionData, "SeedCapability"), Vector(info, "Position"), Vector(info, "LookAt"));
            return true;
        }

        internal static bool TryReadEnableSimulatorLlsd(LlsdXml.Value body, out SimulatorEndpoint simulator)
        {
            simulator = default;
            if (TryBlock(body, "SimulatorInfo", out var info) == false
                || TryEndpoint(info, "IP", "Port", out var endpoint) == false)
            {
                return false;
            }

            simulator = endpoint with { RegionHandle = U64(info, "Handle") };
            return true;
        }

        /// <summary>
        /// Reads EstablishAgentCommunication. The simulator endpoint is one string, "address:port", and the seed is
        /// the child region's agent-specific capability URL (llviewermessage.cpp:handleEstablishAgentCommunication).
        /// </summary>
        internal static bool TryReadEstablishAgentCommunicationLlsd(LlsdXml.Value body, out SimEstablishAgentCommunication message)
        {
            message = default;
            if (body is not LlsdXml.Map map)
            {
                return false;
            }

            var agent = Uuid(map, "agent-id");
            var seed = Text(map, "seed-capability");
            if (agent == Guid.Empty
                || Uri.TryCreate(seed, UriKind.Absolute, out var seedCapability) == false
                || TryParseHostAndPort(Text(map, "sim-ip-and-port"), out var endpoint) == false)
            {
                return false;
            }

            message = new SimEstablishAgentCommunication(agent, seedCapability, endpoint);
            return true;
        }

        private static bool TryParseHostAndPort(string text, out System.Net.IPEndPoint endpoint)
        {
            endpoint = default!;
            var separator = text.LastIndexOf(':');
            if (separator <= 0 || separator == text.Length - 1)
            {
                return false;
            }

            if (System.Net.IPAddress.TryParse(text[..separator], out var address) == false
                || int.TryParse(text[(separator + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port) == false
                || port is < 1 or > ushort.MaxValue)
            {
                return false;
            }

            endpoint = new System.Net.IPEndPoint(address, port);
            return true;
        }

        private static bool TryEndpoint(LlsdXml.Map map, string addressKey, string portKey, out SimulatorEndpoint endpoint)
        {
            endpoint = default;
            if (TryIpAddress(map, addressKey, out var address) == false)
            {
                return false;
            }

            var port = Int(map, portKey);
            if (port is < 1 or > ushort.MaxValue)
            {
                return false;
            }

            endpoint = new SimulatorEndpoint(0, new System.Net.IPEndPoint(address, port));
            return true;
        }

        private static bool TryIpAddress(LlsdXml.Map map, string key, out System.Net.IPAddress address)
        {
            address = System.Net.IPAddress.None;
            switch (map.Entries.GetValueOrDefault(key))
            {
                case LlsdXml.Scalar<ReadOnlyMemory<byte>> { Data.Length: >= 4 } binary:
                    address = new System.Net.IPAddress(binary.Data.Span[..4].ToArray());
                    return true;
                case LlsdXml.Scalar<string> text when System.Net.IPAddress.TryParse(text.Data, out var parsed):
                    address = parsed;
                    return true;
                case LlsdXml.Scalar<int> number:
                    address = new System.Net.IPAddress(unchecked((uint)number.Data));
                    return true;
                case LlsdXml.Scalar<uint> number:
                    address = new System.Net.IPAddress(number.Data);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Reads the EventQueueGet RemoveInventoryItem form for this agent.</summary>
        internal static bool TryReadRemoveInventoryItemLlsd(LlsdXml.Value body, Guid agent, out IReadOnlyList<Guid> itemIds)
        {
            itemIds = Array.Empty<Guid>();
            if (body is not LlsdXml.Map map
                || Blocks(map, "AgentData") is not { Count: > 0 } agents
                || Uuid(agents[0], "AgentID") != agent)
            {
                return false;
            }

            var rows = Blocks(map, "InventoryData") ?? [];
            itemIds = Array.AsReadOnly(rows.Select(row => Uuid(row, "ItemID")).Where(id => id != Guid.Empty).ToArray());
            return true;
        }

        /// <summary>Reads the EventQueueGet RemoveInventoryFolder form for this agent.</summary>
        internal static bool TryReadRemoveInventoryFolderLlsd(LlsdXml.Value body, Guid agent, out IReadOnlyList<Guid> folderIds)
        {
            folderIds = Array.Empty<Guid>();
            if (body is not LlsdXml.Map map
                || Blocks(map, "AgentData") is not { Count: > 0 } agents
                || Uuid(agents[0], "AgentID") != agent)
            {
                return false;
            }

            var rows = Blocks(map, "FolderData") ?? [];
            folderIds = Array.AsReadOnly(rows.Select(row => Uuid(row, "FolderID")).Where(id => id != Guid.Empty).ToArray());
            return true;
        }

        /// <summary>Reads the EventQueueGet RemoveInventoryObjects form for this agent.</summary>
        internal static bool TryReadRemoveInventoryObjectsLlsd(LlsdXml.Value body, Guid agent, out IReadOnlyList<Guid> folderIds, out IReadOnlyList<Guid> itemIds)
        {
            folderIds = Array.Empty<Guid>();
            itemIds = Array.Empty<Guid>();
            if (body is not LlsdXml.Map map
                || Blocks(map, "AgentData") is not { Count: > 0 } agents
                || Uuid(agents[0], "AgentID") != agent)
            {
                return false;
            }

            var folderRows = Blocks(map, "FolderData") ?? [];
            var itemRows = Blocks(map, "ItemData") ?? [];
            folderIds = Array.AsReadOnly(folderRows.Select(row => Uuid(row, "FolderID")).Where(id => id != Guid.Empty).ToArray());
            itemIds = Array.AsReadOnly(itemRows.Select(row => Uuid(row, "ItemID")).Where(id => id != Guid.Empty).ToArray());
            return true;
        }

        /// <summary>Reads the EventQueueGet SaveAssetIntoInventory form.</summary>
        internal static bool TryReadSaveAssetIntoInventoryLlsd(LlsdXml.Value body, Guid agent, out SimInventoryAssetSaved saved)
        {
            saved = null!;
            if (body is not LlsdXml.Map map
                || Blocks(map, "AgentData") is not { Count: > 0 } agents
                || Uuid(agents[0], "AgentID") != agent
                || Blocks(map, "InventoryData") is not { Count: > 0 } rows)
            {
                return false;
            }

            saved = new SimInventoryAssetSaved(agent, Uuid(rows[0], "ItemID"), Uuid(rows[0], "NewAssetID"));
            return saved.ItemId != Guid.Empty;
        }

        /// <summary>Reads the EventQueueGet MoveInventoryItem form for this agent.</summary>
        internal static bool TryReadMoveInventoryItemsLlsd(LlsdXml.Value body, Guid agent, out SimInventoryMove[] moves)
        {
            moves = [];
            if (body is not LlsdXml.Map map
                || Blocks(map, "AgentData") is not { Count: > 0 } agents
                || Uuid(agents[0], "AgentID") != agent)
            {
                return false;
            }

            var rows = Blocks(map, "InventoryData") ?? [];
            moves = rows.Select(row => new SimInventoryMove(Uuid(row, "ItemID"), Uuid(row, "FolderID"), Text(row, "NewName")))
                .Where(row => row.ItemId != Guid.Empty).ToArray();
            return true;
        }

        private static bool TryBlock(LlsdXml.Value body, string name, out LlsdXml.Map block)
        {
            if (body is LlsdXml.Map map
                && map.Entries.GetValueOrDefault(name) is LlsdXml.Array { Items.Count: > 0 } rows
                && rows.Items[0] is LlsdXml.Map first)
            {
                block = first;
                return true;
            }

            block = default!;
            return false;
        }

        private static IReadOnlyList<LlsdXml.Map>? Blocks(LlsdXml.Value body, string name)
        {
            if (body is not LlsdXml.Map map || map.Entries.GetValueOrDefault(name) is not LlsdXml.Array rows)
            {
                return null;
            }

            return Array.AsReadOnly(rows.Items.OfType<LlsdXml.Map>().ToArray());
        }

        private static string Text(LlsdXml.Map map, string key, string fallback = "")
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<string> text => text.Data,
                LlsdXml.Undefined or null => fallback,
                { } value => value.ToString() ?? fallback,
            };
        }

        private static int Int(LlsdXml.Map map, string key, int fallback = 0)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<uint> { Data: <= int.MaxValue } number => (int)number.Data,
                LlsdXml.Scalar<double> number when number.Data is >= int.MinValue and <= int.MaxValue => (int)number.Data,
                LlsdXml.Scalar<bool> flag => flag.Data ? 1 : 0,
                _ => fallback,
            };
        }

        /// <summary>
        /// A U32 message field. The simulator's LLSD messages carry U32 as 4-byte big-endian binary
        /// (<c>ll_U32_from_sd</c>, llsdutil.cpp; read by <c>LLSDMessageReader::getU32</c>, llsdmessagereader.cpp:169).
        /// </summary>
        private static uint UInt(LlsdXml.Map map, string key, uint fallback = 0)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<ReadOnlyMemory<byte>> { Data.Length: >= 4 } binary => BinaryPrimitives.ReadUInt32BigEndian(binary.Data.Span[..4]),
                LlsdXml.Scalar<uint> number => number.Data,
                LlsdXml.Scalar<int> { Data: >= 0 } number => (uint)number.Data,
                LlsdXml.Scalar<double> number when number.Data is >= 0 and <= uint.MaxValue => (uint)number.Data,
                _ => fallback,
            };
        }

        private static float Float(LlsdXml.Map map, string key, float fallback = 0)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<double> number => (float)number.Data,
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<uint> number => number.Data,
                _ => fallback,
            };
        }

        private static bool Bool(LlsdXml.Map map, string key, bool fallback = false)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<bool> flag => flag.Data,
                LlsdXml.Scalar<int> number => number.Data != 0,
                LlsdXml.Scalar<uint> number => number.Data != 0,
                _ => fallback,
            };
        }

        private static Guid Uuid(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) => parsed,
                _ => Guid.Empty,
            };
        }

        private static byte[] Bytes(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<ReadOnlyMemory<byte>> binary => binary.Data.ToArray(),
                _ => [],
            };
        }

        private static ulong U64(LlsdXml.Map map, string key)
        {
            switch (map.Entries.GetValueOrDefault(key))
            {
                case LlsdXml.Scalar<ReadOnlyMemory<byte>> { Data.Length: >= 8 } binary:
                    return BinaryPrimitives.ReadUInt64BigEndian(binary.Data.Span[..8]);
                case LlsdXml.Scalar<int> number when number.Data >= 0:
                    return (ulong)number.Data;
                case LlsdXml.Scalar<uint> number:
                    return number.Data;
                default:
                    return 0;
            }
        }

        private static Vector3 Vector(LlsdXml.Map map, string key)
        {
            if (map.Entries.GetValueOrDefault(key) is not LlsdXml.Array { Items.Count: >= 3 } values)
            {
                return Vector3.Zero;
            }

            return new Vector3(Real(values.Items[0]), Real(values.Items[1]), Real(values.Items[2]));
        }

        private static float Real(LlsdXml.Value value)
        {
            return value switch
            {
                LlsdXml.Scalar<double> number => (float)number.Data,
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<uint> number => number.Data,
                _ => 0,
            };
        }
    }
}
