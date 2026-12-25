using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <param name="Parcel">The decoded parcel properties.</param>
    /// <param name="RegionHandle">The simulator the properties came from; 0 when the caller did not record it.</param>
    public sealed record ParcelPropertiesReceivedEvent(SimParcelProperties Parcel, ulong RegionHandle = 0) : ClientEvent;

    public sealed record ParcelDwellReceivedEvent(SimParcelDwell Dwell) : ClientEvent;
    public sealed record ParcelInfoReceivedEvent(ParcelInfo Parcel) : ClientEvent;

    /// <summary>Parcel access-list section flags from llparcelflags.h.</summary>
    [Flags]
    public enum ParcelAccessListKind : uint
    {
        Access = 1 << 0,
        Ban = 1 << 1,
        AllowExperience = 1 << 3,
        BlockExperience = 1 << 4,
    }

    /// <summary>ParcelReturnObjects/ParcelSelectObjects ReturnType values from llparcel.h:97-102.</summary>
    public enum ParcelReturnType : uint
    {
        Owner = 1u << 1,
        Group = 1u << 2,
        Other = 1u << 3,
        List = 1u << 4,
        Sell = 1u << 5,
    }

    /// <summary>ModifyLand ModifyBlock.Action values from lltoolbrush.cpp:69-78.</summary>
    public enum ParcelTerrainAction : byte
    {
        Level = 0,
        Raise = 1,
        Lower = 2,
        Smooth = 3,
        Noise = 4,
        Revert = 5,
    }

    /// <summary>One access/ban entry, or one experience key for the experience sections.</summary>
    public sealed record ParcelAccessEntry(Guid Id, int Time, uint Flags);

    /// <summary>Published for every accepted ParcelAccessListReply; Flags is the section flag.</summary>
    public sealed record ParcelAccessListReceivedEvent(int ParcelLocalId, uint Flags, IReadOnlyList<ParcelAccessEntry> Entries) : ClientEvent;

    /// <summary>Low-three-bit parcel ownership values from llparcel.h.</summary>
    public enum ParcelOwnershipCell : byte
    {
        Available = 0,
        Owned = 1,
        Group = 2,
        Self = 3,
        ForSale = 4,
        Auction = 5,
    }

    /// <summary>Published for each accepted 1 KiB ParcelOverlay chunk.</summary>
    public sealed record ParcelOverlayUpdatedEvent(ulong RegionHandle, int SequenceId, byte[] Data) : ClientEvent;

    /// <summary>Decoded ParcelMediaUpdate fields.</summary>
    public sealed record ParcelMediaState(string Url, Guid MediaId, byte AutoScale, string MediaType, string Description, int Width, int Height, byte Loop);

    /// <summary>Published for the hovered-parcel reply (HOVERED_PARCEL_SEQ_ID), which does not replace the agent parcel.</summary>
    public sealed record ParcelHoveredEvent(SimParcelProperties Parcel) : ClientEvent;

    /// <summary>
    /// Published for a collision parcel reply (-20000 not in group, -30000 banned, -40000 not on list).
    /// The parcel carries the simulator's 64x64 blocked-cell bitmap that the ban-line renderer needs;
    /// <paramref name="RegionHandle"/> locates that bitmap in scene space.
    /// </summary>
    public sealed record ParcelCollisionReceivedEvent(SimParcelProperties Parcel, ulong RegionHandle = 0) : ClientEvent;

    /// <summary>Parcel collision reply sequence ids (llviewerparcelmgr.cpp's COLLISION_*_PARCEL_SEQ_ID).</summary>
    public static class ParcelCollisionSequenceIds
    {
        public const int NotInGroup = -20000;
        public const int Banned = -30000;
        public const int NotOnList = -40000;
    }

    public static class ParcelSelection
    {
        /// <summary>The sequence id of a parcel that was asked for, in contrast to the one the agent is on (SELECTED_PARCEL_SEQ_ID).</summary>
        public const int SequenceId = -10000;
    }

    /// <summary>Published for every accepted PlacesReply, including packets after a query await has completed.</summary>
    public sealed record PlacesReplyReceivedEvent(Guid QueryId, Guid TransactionId, IReadOnlyList<SimPlaceRow> Rows) : ClientEvent;

    /// <summary>Published for every accepted LandStatReply (top scripts or top colliders).</summary>
    public sealed record LandStatReportReceivedEvent(SimLandStatReport Report) : ClientEvent;

    /// <summary>Published for ParcelMediaUpdate; Changed is false when every field already matched the agent parcel.</summary>
    public sealed record ParcelMediaUpdatedEvent(int LocalId, ParcelMediaState Media, bool Changed) : ClientEvent;

    /// <summary>Published for ParcelMediaCommandMessage with the viewer's raw command bits and agent parcel id.</summary>
    public sealed record ParcelMediaCommandEvent(uint Flags, uint Command, float Time, int LocalId) : ClientEvent;

    public enum ParcelMediaPlaybackMode { Stopped, Paused, Playing }

    /// <summary>
    /// The headless equivalent of the viewer parcel-media player state after applying a ParcelMediaCommandMessage.
    /// Position is the last TIME seek, and Url/Loop come from the agent parcel media update.
    /// </summary>
    public sealed record ParcelMediaPlaybackState(ParcelMediaPlaybackMode Mode, string Url, int LocalId, float Position, byte Loop);

    /// <summary>Published when a media command changed the tracked playback state.</summary>
    public sealed record ParcelMediaPlaybackUpdatedEvent(ParcelMediaPlaybackState State) : ClientEvent;

    /// <summary>One object owner row from ParcelObjectOwnersReply.</summary>
    public sealed record ParcelObjectOwner(Guid OwnerId, bool IsGroupOwned, int Count, bool Online);

    /// <summary>
    /// The objects the simulator wants outlined, its answer to <see cref="ParcelClient.SelectObjectsAsync"/>
    /// (ForceObjectSelect, llselectmgr.cpp:6230). <see cref="Replace"/> is false for a further page of the same answer.
    /// </summary>
    public sealed record ObjectsOutlinedEvent(IReadOnlyList<Guid> ObjectIds, bool Replace) : ClientEvent;

    /// <summary>Published for every ParcelObjectOwnersReply page.</summary>
    public sealed record ParcelObjectOwnersReceivedEvent(int ParcelLocalId, IReadOnlyList<ParcelObjectOwner> Owners) : ClientEvent;

    /// <summary>A region's decoded 64x64 parcel overlay, one byte per 4 m cell.</summary>
    public sealed class ParcelOverlaySnapshot
    {
        private const int Edge = 64;
        private readonly byte[] _cells;

        internal ParcelOverlaySnapshot(ulong regionHandle, byte[] cells, int chunksReceived, long revision)
        {
            RegionHandle = regionHandle;
            _cells = cells;
            ChunksReceived = chunksReceived;
            Revision = revision;
        }

        public ulong RegionHandle { get; }
        public int ChunksReceived { get; }

        /// <summary>
        /// Builds a snapshot from a raw 64x64 cell array (for tests, fixtures and diagnostics seeds).
        /// Production snapshots come from the simulator's ParcelOverlay chunks.
        /// </summary>
        public static ParcelOverlaySnapshot FromCells(
            ulong regionHandle,
            ReadOnlySpan<byte> cells,
            long revision = 0,
            int chunksReceived = 4)
        {
            if (cells.Length != Edge * Edge)
            {
                throw new ArgumentException($"Expected {Edge * Edge} overlay cells, got {cells.Length}.", nameof(cells));
            }

            return new ParcelOverlaySnapshot(regionHandle, cells.ToArray(), chunksReceived, revision);
        }

        /// <summary>Advances with every applied ParcelOverlay chunk; use it to skip unchanged snapshots.</summary>
        public long Revision { get; }

        /// <summary>Cells per overlay edge (64; one cell covers 4 m).</summary>
        public const int CellsPerEdge = Edge;

        /// <summary>Raw overlay bytes in row-major order (row 0 = south edge), ownership in the low 3 bits.</summary>
        public ReadOnlySpan<byte> Cells => _cells;

        public bool IsComplete => ChunksReceived == 4;

        /// <summary>Raw overlay byte: ownership in the low three bits, west/south line flags above.</summary>
        public byte FlagsAt(Vector3 position)
        {
            var column = Math.Clamp((int)(position.X / 4f), 0, Edge - 1);
            var row = Math.Clamp((int)(position.Y / 4f), 0, Edge - 1);
            return _cells[row * Edge + column];
        }

        public ParcelOwnershipCell OwnershipAt(Vector3 position)
        {
            return (ParcelOwnershipCell)(FlagsAt(position) & 0x07);
        }

        public bool IsOwnedSelf(Vector3 position) => OwnershipAt(position) == ParcelOwnershipCell.Self;
        public bool IsOwnedGroup(Vector3 position) => OwnershipAt(position) == ParcelOwnershipCell.Group;
        public bool IsOwnedOther(Vector3 position)
            => OwnershipAt(position) is ParcelOwnershipCell.Owned or ParcelOwnershipCell.ForSale;

        /// <summary>True when the cell is not public land, matching LLViewerParcelOverlay::isOwned.</summary>
        public bool IsOwned(Vector3 position) => OwnershipAt(position) != ParcelOwnershipCell.Available;

        /// <summary>The cell's PARCEL_SOUND_LOCAL bit (0x20).</summary>
        public bool IsSoundLocal(Vector3 position) => (FlagsAt(position) & 0x20) != 0;

        /// <summary>Fraction of the 64x64 grid that is not public land, matching getOwnedRatio.</summary>
        public float OwnedRatio
        {
            get
            {
                var owned = 0;
                foreach (var cell in _cells)
                {
                    if ((cell & 0x07) != (byte)ParcelOwnershipCell.Available)
                    {
                        owned++;
                    }
                }

                return (float)owned / _cells.Length;
            }
        }

        /// <summary>True when any cell under the axis-aligned boxes is owned by this agent or its active group.</summary>
        public bool EncroachesOwned(IReadOnlyList<(Vector3 Min, Vector3 Max)> boxes)
        {
            foreach (var (min, max) in ValidateBoxes(boxes))
            {
                var (left, right, top, bottom) = CellRange(min, max);
                for (var row = top; row <= bottom; row++)
                {
                    for (var column = left; column <= right; column++)
                    {
                        var cell = (ParcelOwnershipCell)(_cells[row * Edge + column] & 0x07);
                        if (cell is ParcelOwnershipCell.Self or ParcelOwnershipCell.Group)
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        /// <summary>True when any cell under the boxes is not owned by this agent, matching encroachesOnUnowned.</summary>
        public bool EncroachesOnUnowned(IReadOnlyList<(Vector3 Min, Vector3 Max)> boxes)
        {
            foreach (var (min, max) in ValidateBoxes(boxes))
            {
                var (left, right, top, bottom) = CellRange(min, max);
                for (var row = top; row <= bottom; row++)
                {
                    for (var column = left; column <= right; column++)
                    {
                        if ((ParcelOwnershipCell)(_cells[row * Edge + column] & 0x07) != ParcelOwnershipCell.Self)
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// True when the boxes cross a parcel border or the region edge, using the west/south line flags exactly as
        /// LLViewerParcelOverlay::encroachesOnNearbyParcel does.
        /// </summary>
        public bool EncroachesOnNearbyParcel(IReadOnlyList<(Vector3 Min, Vector3 Max)> boxes)
        {
            foreach (var (min, max) in ValidateBoxes(boxes))
            {
                if (min.X < 0 || min.Y < 0 || max.X > 256 || max.Y > 256)
                {
                    return true;
                }

                var (left, right, top, bottom) = CellRange(min, max);
                // The viewer iterates from the south edge (min Y) upward here.
                for (var row = top; row <= bottom; row++)
                {
                    for (var column = left; column <= right; column++)
                    {
                        if (column < Edge - 1)
                        {
                            var east = _cells[row * Edge + column + 1];
                            if ((east & 0x40) != 0 && column < right)
                            {
                                return true;
                            }
                        }

                        if (row < Edge - 1)
                        {
                            var north = _cells[(row + 1) * Edge + column];
                            if ((north & 0x80) != 0 && row < bottom)
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            return false;
        }

        private static IReadOnlyList<(Vector3 Min, Vector3 Max)> ValidateBoxes(IReadOnlyList<(Vector3 Min, Vector3 Max)> boxes)
        {
            ArgumentNullException.ThrowIfNull(boxes);
            foreach (var (min, max) in boxes)
            {
                if (float.IsFinite(min.X) == false || float.IsFinite(min.Y) == false
                    || float.IsFinite(max.X) == false || float.IsFinite(max.Y) == false)
                {
                    throw new ArgumentOutOfRangeException(nameof(boxes), "Box corners must be finite.");
                }
            }

            return boxes;
        }

        private static (int Left, int Right, int Top, int Bottom) CellRange(Vector3 min, Vector3 max)
        {
            var left = Math.Clamp((int)(min.X / 4f), 0, Edge - 1);
            var right = Math.Clamp((int)(max.X / 4f), 0, Edge - 1);
            var top = Math.Clamp((int)(min.Y / 4f), 0, Edge - 1);
            var bottom = Math.Clamp((int)(max.Y / 4f), 0, Edge - 1);
            return (left, right, top, bottom);
        }
    }

    /// <summary>Read-only parcel information: rules, prims, media and access, plus the dwell counter.</summary>
    public sealed class ParcelClient
    {
        private readonly SecondLifeClient _client;

        internal ParcelClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Latest parcel the simulator reported, or null until one arrives.</summary>
        /// <summary>The most recent accepted agent-parcel reply; selected, hover and collision replies do not replace it.</summary>
        public SimParcelProperties? Current => _client.GetConnectedSession().CurrentParcel;

        /// <summary>The most recent selected-parcel reply (SELECTED_PARCEL_SEQ_ID), including one from a neighbour region.</summary>
        public SimParcelProperties? Selected => _client.GetConnectedSession().SelectedParcel;

        /// <summary>
        /// True when the current region handshake marks this agent as an estate manager or sim
        /// owner, the two roles the viewer lets bypass ordinary parcel ownership checks.
        /// </summary>
        public bool IsEstateManager
        {
            get
            {
                return _client.GetConnectedSession().Handshake is { } handshake
                    && (handshake.IsEstateManager == true
                        || (handshake.SimOwner != Guid.Empty && handshake.SimOwner == _client.Avatar.Id));
            }
        }

        /// <summary>
        /// Sends the legacy PlacesQuery and resolves with the first reply for the query id. The viewer uses a null
        /// query id for the agent's land holdings and the group id for group-owned land. Every reply is also
        /// published as <see cref="PlacesReplyReceivedEvent"/> because the dataserver may answer in multiple packets.
        /// </summary>
        public Task<IReadOnlyList<SimPlaceRow>> QueryPlacesAsync(
            Guid queryId,
            Guid transactionId,
            string queryText,
            uint queryFlags,
            sbyte category,
            string simName,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(queryText);
            ArgumentNullException.ThrowIfNull(simName);
            return _client.GetConnectedSession().QueryPlacesAsync(queryId, transactionId, queryText, queryFlags, category, simName, cancellationToken);
        }

        /// <summary>The viewer's startup land-holdings query: owned parcels, no text, any category, null ids.</summary>
        public Task<IReadOnlyList<SimPlaceRow>> QueryOwnedPlacesAsync(CancellationToken cancellationToken = default)
        {
            return QueryPlacesAsync(Guid.Empty, Guid.Empty, string.Empty, DirFindFlags.AgentOwned, -1, string.Empty, cancellationToken);
        }

        /// <summary>
        /// The land a group owns (LLPanelGroupLandMoney::impl::requestGroupLandInfo, llpanelgrouplandmoney.cpp:264). A row without
        /// an owner carries what the members contribute in <see cref="SimPlaceRow.ActualArea"/>. Members only.
        /// </summary>
        public Task<IReadOnlyList<SimPlaceRow>> QueryGroupPlacesAsync(Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return QueryPlacesAsync(groupId, Guid.NewGuid(), string.Empty, DirFindFlags.GroupOwned, -1, string.Empty, cancellationToken);
        }

        /// <summary>
        /// Sends the viewer's LandStatRequest (top scripts or top colliders) and resolves with the next reply. The
        /// simulator filters by the report type and the ByParcel/ByOwner/ByObject/ByParcelName flags.
        /// </summary>
        public Task<SimLandStatReport> GetLandStatsAsync(uint reportType, uint requestFlags, string filter, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(filter);
            return _client.GetConnectedSession().RequestLandStatsAsync(reportType, requestFlags, filter, cancellationToken);
        }

        /// <summary>Requests a parcel by id with ParcelInfoRequest and waits for the matching ParcelInfoReply.</summary>
        public Task<ParcelInfo> RequestParcelInfoAsync(Guid parcelId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(parcelId, Guid.Empty);
            return _client.GetConnectedSession().RequestParcelInfoAsync(parcelId, cancellationToken);
        }
        /// <summary>Requests the parcel containing a region-local point and waits for the matching reply.</summary>
        public Task<SimParcelProperties> GetParcelAtAsync(Vector3 regionLocalPosition, CancellationToken cancellationToken = default)
        {
            return GetParcelAtAsync(regionLocalPosition, 0, cancellationToken);
        }

        /// <summary>
        /// Requests the parcel containing a point from an explicit region circuit. A non-zero handle addresses that
        /// object region; the reply does not replace the agent parcel unless it came from the active region.
        /// </summary>
        public Task<SimParcelProperties> GetParcelAtAsync(Vector3 regionLocalPosition, ulong regionHandle, CancellationToken cancellationToken = default)
        {
            if (float.IsFinite(regionLocalPosition.X) == false || float.IsFinite(regionLocalPosition.Y) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(regionLocalPosition), regionLocalPosition, "The position must be finite.");
            }

            if (regionLocalPosition.X is < 0 or >= 256 || regionLocalPosition.Y is < 0 or >= 256)
            {
                throw new ArgumentOutOfRangeException(nameof(regionLocalPosition), regionLocalPosition, "The position must be inside the region.");
            }

            var west = MathF.Floor(regionLocalPosition.X / 4) * 4;
            var south = MathF.Floor(regionLocalPosition.Y / 4) * 4;
            return _client.GetConnectedSession().RequestParcelAsync(regionHandle, west, south, west + 4, south + 4, -10000, snapSelection: true, cancellationToken);
        }

        /// <summary>
        /// Freezes or unfreezes an observed other avatar on the parcel containing it, mirroring the viewer's
        /// Avatar.Freeze (llviewermenu.cpp:3889-3926,4078-4109): the target's overlay cell must be this agent's,
        /// or the parcel under the target must be owned by the agent or grant GP_LAND_ADMIN through its group.
        /// Completion means the reliable FreezeUser packet was queued, not that the simulator applied it.
        /// </summary>
        public Task FreezeAvatarAsync(Guid avatarId, bool unfreeze = false, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(avatarId, Guid.Empty);
            return _client.GetConnectedSession().FreezeAvatarAsync(avatarId, unfreeze, cancellationToken);
        }

        /// <summary>
        /// Menu enablement for Freeze/Eject (Avatar.EnableFreezeEject, llviewermenu.cpp:4078-4109) from cached
        /// overlay and agent-parcel data; no request is sent. False when disconnected.
        /// </summary>
        public bool CanModerateAvatar(Guid avatarId)
        {
            return _client.GetConnectedSessionOrNull()?.CanModerateAvatar(avatarId) == true;
        }

        /// <summary>
        /// Ejects an observed other avatar from the parcel containing it, mirroring the viewer's Avatar.Eject
        /// (llviewermenu.cpp:4012-4109): control is the target overlay cell or GP_LAND_ADMIN on the parcel, and
        /// ban additionally requires GP_LAND_MANAGE_BANNED. Completion means the reliable EjectUser packet was
        /// queued, not that the simulator applied it.
        /// </summary>
        public Task EjectAvatarAsync(Guid avatarId, bool ban = false, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(avatarId, Guid.Empty);
            return _client.GetConnectedSession().EjectAvatarAsync(avatarId, ban, cancellationToken);
        }

        /// <summary>
        /// Sends the viewer hover request (HOVERED_PARCEL_SEQ_ID -50000, SnapSelection false) for the point. The reply is
        /// published as ParcelHoveredEvent because it must not replace the agent parcel.
        /// </summary>
        public async Task GetHoveredParcelAsync(Vector3 regionLocalPosition, CancellationToken cancellationToken = default)
        {
            if (float.IsFinite(regionLocalPosition.X) == false || float.IsFinite(regionLocalPosition.Y) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(regionLocalPosition), "The position must be finite.");
            }
            if (regionLocalPosition.X is < 0 or >= 256 || regionLocalPosition.Y is < 0 or >= 256)
            {
                throw new ArgumentOutOfRangeException(nameof(regionLocalPosition), "The position must be inside the region.");
            }

            var west = MathF.Floor(regionLocalPosition.X / 4) * 4;
            var south = MathF.Floor(regionLocalPosition.Y / 4) * 4;
            await _client.GetConnectedSession().RequestHoveredParcelAsync(west, south, west + 4, south + 4, cancellationToken)
                .ConfigureAwait(false);
        }

        /// <summary>Requests the parcel dwell counter by parcel local id and waits for the reply.</summary>
        /// <summary>Requests the region estate covenant (EstateCovenantRequest) and reads EstateCovenantReply.</summary>
        /// <summary>Resolves the parcel id at a region position through the RemoteParcelRequest capability.</summary>
        public Task<Guid> GetParcelIdAsync(System.Numerics.Vector3 regionLocalPosition, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetParcelIdAsync(regionLocalPosition, cancellationToken);
        }

        /// <summary>Resolves the parcel id at a position in another region (by id and/or handle) through RemoteParcelRequest.</summary>
        public Task<Guid> GetRemoteParcelIdAsync(Guid regionId, ulong regionHandle, System.Numerics.Vector3 regionLocalPosition, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetRemoteParcelIdAsync(regionId, regionHandle, regionLocalPosition, cancellationToken);
        }

        /// <summary>
        /// Reads a parcel's script memory/URL totals and per-object rows (LandResources, then its summary and details
        /// documents), the data behind the official Script info floater.
        /// </summary>
        public Task<LandScriptResources> GetLandScriptResourcesAsync(Guid parcelId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(parcelId, Guid.Empty);
            return _client.GetConnectedSession().GetLandScriptResourcesAsync(parcelId, cancellationToken);
        }

        /// <summary>Reads the LandResources answer (script resource summary/details URLs) for a parcel.</summary>
        public Task<Protocol.Http.LandResourceDocuments> GetLandResourcesAsync(Guid parcelId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(parcelId, Guid.Empty);
            return _client.GetConnectedSession().GetLandResourcesAsync(parcelId, cancellationToken);
        }

        /// <summary>Fetches an absolute HTTPS document URL a capability returned, such as a script resource summary.</summary>
        public Task<Protocol.LlsdXml.Value> GetDocumentAsync(Uri endpoint, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            return _client.GetConnectedSession().GetAbsoluteDocumentAsync(endpoint, cancellationToken);
        }
        public Task<EstateCovenant> GetCovenantAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetEstateCovenantAsync(cancellationToken);
        }

        /// <summary>
        /// Downloads and decodes the estate covenant notecard through the viewer's estate transfer source. Returns null
        /// when the region reports no covenant id; the text comes from the Linden text notecard asset.
        /// </summary>
        public Task<string?> GetCovenantTextAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetEstateCovenantTextAsync(cancellationToken);
        }

        /// <summary>
        /// Reads a parcel by local id with ParcelPropertiesRequestByID, the viewer collision-parcel path. Use zero or
        /// the active region handle when the parcel is in the current region.
        /// </summary>
        public Task<SimParcelProperties> GetParcelByIdAsync(int parcelLocalId, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }

            return _client.GetConnectedSession().RequestParcelByIdAsync(parcelLocalId, regionHandle, cancellationToken);
        }

        public Task<SimParcelDwell> GetDwellAsync(int parcelLocalId, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }

            return _client.GetConnectedSession().RequestParcelDwellAsync(parcelLocalId, cancellationToken);
        }

        /// <summary>
        /// Reads dwell for a parcel in the region that owns it, matching the viewer's selected-parcel region host.
        /// Use zero or the active region handle to stay on the current circuit.
        /// </summary>
        public Task<SimParcelDwell> GetDwellAsync(int parcelLocalId, ulong regionHandle, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }

            return _client.GetConnectedSession().RequestParcelDwellAsync(parcelLocalId, regionHandle, cancellationToken);
        }

        /// <summary>
        /// Reads one parcel access section (access, ban, allowed experiences or blocked experiences) from the region
        /// that owns the selected parcel. Entry ids are resident ids except for experience sections.
        /// </summary>
        public Task<IReadOnlyList<ParcelAccessEntry>> GetAccessListAsync(int parcelLocalId, ParcelAccessListKind kind, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }
            if (kind is not (ParcelAccessListKind.Access or ParcelAccessListKind.Ban
                or ParcelAccessListKind.AllowExperience or ParcelAccessListKind.BlockExperience))
            {
                throw new ArgumentOutOfRangeException(nameof(kind), "Select exactly one access-list section.");
            }

            return _client.GetConnectedSession().RequestParcelAccessListAsync(parcelLocalId, (uint)kind, regionHandle, cancellationToken);
        }

        /// <summary>
        /// Replaces one parcel access section with the viewer's ParcelAccessListUpdate, resending the complete
        /// list in its chunks (up to 48 rows per packet; an empty section sends the null placeholder row).
        /// Access requires the land access panel's GP_LAND_MANAGE_ALLOWED and the region access override, ban
        /// requires GP_LAND_MANAGE_BANNED, and experience sections require GP_LAND_OPTIONS. The parcel owner id
        /// cannot appear in an access or ban list. Completion means every chunk was queued, not that the
        /// simulator applied the list.
        /// </summary>
        public Task UpdateAccessListAsync(int parcelLocalId, ParcelAccessListKind kind, IReadOnlyList<ParcelAccessEntry> entries, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }
            if (kind is not (ParcelAccessListKind.Access or ParcelAccessListKind.Ban
                or ParcelAccessListKind.AllowExperience or ParcelAccessListKind.BlockExperience))
            {
                throw new ArgumentOutOfRangeException(nameof(kind), "Select exactly one access-list section.");
            }

            ArgumentNullException.ThrowIfNull(entries);
            return _client.GetConnectedSession().UpdateParcelAccessListAsync(parcelLocalId, regionHandle, kind, entries, cancellationToken);
        }

        /// <summary>Whether the agent may return, outline and automatically return these objects of the parcel.</summary>
        public bool CanReturnObjects(SimParcelProperties parcel, ParcelReturnType type) => _client.GetConnectedSession().CanReturnParcelObjects(parcel, type);

        /// <summary>
        /// Returns the parcel's owner, group-set, other or owner-list objects with ParcelReturnObjects
        /// (llfloaterland.cpp:1383-1421,1444-1518). The viewer highlights the affected set with
        /// ParcelSelectObjects and asks for confirmation first; callers can mirror that with
        /// <see cref="SelectObjectsAsync"/>. Owner/group/other need the matching GP_LAND_RETURN_* power,
        /// the list form needs any of the three, and a list must name at least one owner. Completion means
        /// the reliable packet was queued, not that the simulator returned the objects.
        /// </summary>
        public Task ReturnObjectsAsync(int parcelLocalId, ParcelReturnType type, IReadOnlyList<Guid>? ownerIds = null, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }
            if (type is not (ParcelReturnType.Owner or ParcelReturnType.Group or ParcelReturnType.Other
                or ParcelReturnType.List))
            {
                throw new ArgumentOutOfRangeException(nameof(type), type, "Select owner, group, other or list objects.");
            }

            return _client.GetConnectedSession().ReturnParcelObjectsAsync(parcelLocalId, regionHandle, type, ownerIds, cancellationToken);
        }

        /// <summary>
        /// Highlights parcel objects with ParcelSelectObjects, using the Objects panel's owner/group/other/list
        /// filters and their return powers, or the sell-land RT_SELL filter (llfloaterland.cpp:173,1762-1811;
        /// llfloatersellland.cpp:433-443). RT_SELL requires no auction id and either a resale-enabled region
        /// where the agent has GP_LAND_SET_SALE_INFO modifiability, or estate-manager rights on the region
        /// owner's parcel. The list form carries owner ids; the other filters send the viewer's null
        /// placeholder row. This is a selection request only; it mutates no parcel state.
        /// </summary>
        public Task SelectObjectsAsync(int parcelLocalId, ParcelReturnType type, IReadOnlyList<Guid>? ownerIds = null, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }
            if (type is not (ParcelReturnType.Owner or ParcelReturnType.Group or ParcelReturnType.Other
                or ParcelReturnType.List or ParcelReturnType.Sell))
            {
                throw new ArgumentOutOfRangeException(nameof(type), type, "Select owner, group, other, list or sell objects.");
            }

            return _client.GetConnectedSession().SelectParcelObjectsAsync(parcelLocalId, regionHandle, type, ownerIds, cancellationToken);
        }

        /// <summary>
        /// Sets the parcel's auto-return time for other objects with ParcelSetOtherCleanTime
        /// (llfloaterland.cpp:1365-1381,1850-1861). The Objects panel enables the control when any of the
        /// three return powers is modifiable, and its commit only sends when the value changed from the
        /// parcel's current clean time, which this call mirrors. Completion means a change was queued or
        /// the parcel already held the value.
        /// </summary>
        public Task SetOtherCleanTimeAsync(int parcelLocalId, int otherCleanTime, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }

            return _client.GetConnectedSession().SetParcelOtherCleanTimeAsync(parcelLocalId, regionHandle, otherCleanTime, cancellationToken);
        }

        /// <summary>
        /// Abandons the whole parcel to public land with ParcelRelease (llviewerparcelmgr.cpp:1099-1135;
        /// Low 212 Unencoded). The Abandon Land button requires isParcelOwnedByAgent with GP_LAND_RELEASE
        /// (llpanelland.cpp:161-171), and the local id identifies the whole parcel that selection would
        /// release. Completion means the reliable packet was queued, not that the simulator released it.
        /// </summary>
        public Task ReleaseParcelAsync(int parcelLocalId, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }

            return _client.GetConnectedSession().ReleaseParcelAsync(parcelLocalId, regionHandle, cancellationToken);
        }

        /// <summary>
        /// Deeds the parcel to its own group with ParcelDeedToGroup (llviewerparcelmgr.cpp:1268-1298;
        /// Low 207 Unencoded). The Deed button requires the parcel's PF_ALLOW_DEED_TO_GROUP flag, a
        /// non-null parcel group, no existing group ownership and GP_LAND_DEED in that group
        /// (llfloaterland.cpp:740-755); the group sent is the parcel's group, as deedAlertCB does.
        /// Completion means the reliable packet was queued.
        /// </summary>
        public Task DeedParcelToGroupAsync(int parcelLocalId, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }

            return _client.GetConnectedSession().DeedParcelToGroupAsync(parcelLocalId, regionHandle, cancellationToken);
        }

        /// <summary>
        /// Subdivides the region-local rectangle out of one parcel with ParcelDivide (llviewerparcelmgr.cpp:2414-2466;
        /// Low 211 Unencoded). The Subdivide button needs GP_LAND_DIVIDE_JOIN, and for mainland parcels that
        /// allow parcel changes is enough; otherwise only an estate manager on the region owner's parcel, or
        /// one who also holds the power, may divide (llpanelland.cpp:161-186). The selection request marks
        /// the rectangle as partial, matching startDivideLand's whole-parcel refusal.
        /// </summary>
        public Task DivideParcelAsync(float west, float south, float east, float north, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            ValidateParcelBounds(west, south, east, north);
            return _client.GetConnectedSession().DivideParcelAsync(regionHandle, west, south, east, north, cancellationToken);
        }

        /// <summary>
        /// Joins the parcels covered by the region-local rectangle with ParcelJoin (llviewerparcelmgr.cpp:2471-2529;
        /// Low 210 Unencoded). The rectangle must be larger than PARCEL_UNIT_AREA (16 m²) and the selection
        /// request must report multiple parcels, matching the Join button and startJoinLand; parcel ownership
        /// is enforced by the simulator, as in the viewer.
        /// </summary>
        public Task JoinParcelsAsync(float west, float south, float east, float north, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            ValidateParcelBounds(west, south, east, north);
            if ((east - west) * (north - south) <= 16f)
            {
                throw new ParcelException("ParcelJoinAreaTooSmall");
            }

            return _client.GetConnectedSession().JoinParcelsAsync(regionHandle, west, south, east, north, cancellationToken);
        }

        /// <summary>
        /// Claims the region-local rectangle of public land with ParcelClaim (llviewerparcelmgr.cpp:1227-1258;
        /// llfloaterbuyland.cpp:382; Low 209 Zerocoded). The selection request must resolve to public land and
        /// not span multiple parcels, matching the Buy Land button; a group claim needs GP_LAND_DEED in the
        /// active group. The simulator charges the grid's claim price, so this is never run live by the audit.
        /// Completion means the reliable packet was queued, not that the claim was granted.
        /// </summary>
        public Task ClaimParcelAsync(float west, float south, float east, float north, bool forGroup = false, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            ValidateParcelBounds(west, south, east, north);
            return _client.GetConnectedSession().ClaimParcelAsync(regionHandle, west, south, east, north, forGroup, cancellationToken);
        }

        /// <summary>
        /// Buys a for-sale parcel with ParcelBuy (llviewerparcelmgr.cpp:1227-1258; Low 213 Zerocoded), sending
        /// the parcel's sale price and area, the active group, and the remove-contribution choice. The gates
        /// match the personal Buy Land button or the group button's canAgentBuyParcel: for sale, not already
        /// owned by the buyer, authorized to this agent or open, and GP_LAND_DEED for a group purchase. The
        /// simulator charges the price, so this is never run live by the audit.
        /// </summary>
        public Task BuyParcelAsync(int parcelLocalId, bool forGroup = false, bool removeContribution = false, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }

            return _client.GetConnectedSession().BuyParcelAsync(parcelLocalId, regionHandle, forGroup, removeContribution, cancellationToken);
        }

        /// <summary>
        /// Buys a temporary pass for a parcel with ParcelBuyPass (llviewerparcelmgr.cpp:2609-2625; Low 206
        /// Unencoded). The Buy Pass button requires a parcel the agent does not own, with PF_USE_PASS_LIST
        /// and not marked banned by the last collision reply (llfloaterland.cpp:856-857). The simulator
        /// charges the pass price, so this is never run live by the audit.
        /// </summary>
        public Task BuyPassAsync(int parcelLocalId, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }

            return _client.GetConnectedSession().BuyParcelPassAsync(parcelLocalId, regionHandle, cancellationToken);
        }

        /// <summary>
        /// Reclaims a parcel to the region owner with ParcelReclaim (llviewerparcelmgr.cpp:2576-2596; Low 208
        /// Unencoded). Only the region owner may reclaim, and only a non-public parcel owned by someone else.
        /// </summary>
        public Task ReclaimParcelAsync(int parcelLocalId, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }

            return _client.GetConnectedSession().ReclaimParcelAsync(parcelLocalId, regionHandle, cancellationToken);
        }

        /// <summary>
        /// Modifies terrain with one ModifyLand packet (lltoolbrush.cpp:114-348; Low 124 Zerocoded, sent
        /// unreliably). Point mode uses a degenerate rectangle and parcelLocalId -1, while a selection uses
        /// its rectangle and may pass the selected parcel id. The viewer's gates are applied: a region with
        /// REGION_FLAGS_BLOCK_TERRAFORM needs estate-manager/region-owner rights, and the parcel under the
        /// tool must allow terraforming through estate ownership, GP_LAND_ALLOW_EDIT_LAND, the region owner,
        /// or PF_ALLOW_TERRAFORM. The deprecated brush index is derived from the 1/2/4 m table and the exact
        /// size travels in ModifyBlockExtended.
        /// </summary>
        public Task ModifyLandAsync(
            ParcelTerrainAction action,
            float brushSize,
            float seconds,
            float height,
            float west,
            float south,
            float east,
            float north,
            int parcelLocalId = -1,
            ulong regionHandle = 0,
            CancellationToken cancellationToken = default)
        {
            if (Enum.IsDefined(action) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown terrain action.");
            }
            if (float.IsFinite(brushSize) == false || brushSize <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(brushSize), brushSize, "The brush size must be finite and positive.");
            }
            if (float.IsFinite(seconds) == false || float.IsFinite(height) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(seconds), "Seconds and height must be finite.");
            }
            if (west < 0 || south < 0 || east > 256 || north > 256 || west > east || south > north)
            {
                throw new ArgumentOutOfRangeException(nameof(west), "The terrain rectangle must be inside the region.");
            }
            if (parcelLocalId == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "Use -1 or a positive parcel id.");
            }

            return _client.GetConnectedSession().ModifyLandAsync(regionHandle, action, brushSize, seconds, height, west, south, east, north, parcelLocalId, cancellationToken);
        }

        /// <summary>
        /// Undoes the last terrain edit on a region with UndoLand (lltoolbrush.cpp:641-654; Low 77 Unencoded,
        /// sent unreliably). The viewer only offers this for the regions its last brush stroke touched.
        /// </summary>
        public Task UndoLandAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().UndoLandAsync(regionHandle, cancellationToken);
        }

        /// <summary>
        /// Writes the parcel's editable state with ParcelPropertiesUpdate (llviewerparcelmgr.cpp:1350-1390):
        /// the ParcelPropertiesUpdate capability when granted, otherwise the UDP message. Pass the fetched
        /// record with edits, for example <c>parcel with { Name = "New name" }</c>. The gate allows the direct
        /// owner, an estate manager/region owner, or a member with GP_LAND_OPTIONS; narrower group powers are
        /// enforced by the simulator. The capability body mirrors LLParcel::packMessage(LLSD), including the
        /// media and SeeAVs fields; the UDP fallback mirrors packMessage(LLMessageSystem).
        /// </summary>
        public Task UpdateParcelPropertiesAsync(SimParcelProperties parcel, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(parcel);
            if (parcel.LocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcel), parcel.LocalId, "A positive parcel local id is required.");
            }

            return _client.GetConnectedSession().UpdateParcelPropertiesAsync(parcel, regionHandle, cancellationToken);
        }

        private static void ValidateParcelBounds(float west, float south, float east, float north)
        {
            if (float.IsFinite(west) == false || float.IsFinite(south) == false
                || float.IsFinite(east) == false || float.IsFinite(north) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(west), "The parcel rectangle must be finite.");
            }

            if (west is < 0 or >= 256 || south is < 0 or >= 256 || east is <= 0 or > 256 || north is <= 0 or > 256
                || west >= east || south >= north)
            {
                throw new ArgumentOutOfRangeException(nameof(west), "The parcel rectangle must be inside the region.");
            }
        }

        /// <summary>
        /// Requests object owners for a parcel local id from the region that owns it. Replies have no local id, so the
        /// first page completes the call; later pages publish ParcelObjectOwnersReceivedEvent.
        /// </summary>
        public Task<IReadOnlyList<ParcelObjectOwner>> GetObjectOwnersAsync(int parcelLocalId, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }

            return _client.GetConnectedSession().RequestParcelObjectOwnersAsync(parcelLocalId, regionHandle, cancellationToken);
        }

        /// <summary>The current region's decoded parcel overlay, or null before the first chunk.</summary>
        /// <summary>Playback state after the last enacted ParcelMediaCommandMessage, or null before one arrives.</summary>
        public ParcelMediaPlaybackState? MediaPlayback => _client.GetConnectedSession().ParcelMediaPlayback;

        public ParcelOverlaySnapshot? CurrentOverlay
        {
            get
            {
                var session = _client.GetConnectedSession();
                return session.CurrentRegion is { } region ? session.GetParcelOverlay(region.Handle) : null;
            }
        }

        /// <summary>Returns a decoded overlay for a region handle, or null before its first chunk.</summary>
        public ParcelOverlaySnapshot? GetOverlay(ulong regionHandle)
        {
            return _client.GetConnectedSession().GetParcelOverlay(regionHandle);
        }

        /// <summary>
        /// <c>LLViewerParcelMgr::canHearSound</c> for a sound at a region-local position (the viewer's attached-sound
        /// mute, <c>LLAudioSourceVO::updateMute</c>). Does not allocate; true when not connected.
        /// </summary>
        public bool CanHearSound(ulong regionHandle, Vector3 position)
        {
            return _client.GetConnectedSessionOrNull()?.CanHearSound(regionHandle, position) ?? true;
        }

        /// <summary>
        /// <c>LLAgent::canFly</c>: whether the agent may start flying here (not in a block-fly region, and the agent
        /// parcel allows flight or is owned by the agent or a group granting the fly bypass). Already flying is allowed
        /// by the caller, as upstream.
        /// </summary>
        public bool CanFly => _client.GetConnectedSessionOrNull()?.CanFly() ?? false;
    }

    internal sealed partial class ClientSession
    {
        private const int SelectedParcelSequenceId = ParcelSelection.SequenceId;
        // Collision sequence ids live on the public ParcelCollisionSequenceIds for consumers.
        public const int CollisionNotInGroupParcelSequenceId = ParcelCollisionSequenceIds.NotInGroup;

        public const int CollisionBannedParcelSequenceId = ParcelCollisionSequenceIds.Banned;

        public const int CollisionNotOnListParcelSequenceId = ParcelCollisionSequenceIds.NotOnList;
        private const int HoveredParcelSequenceId = -50000;
        private const uint AllParcelAccessListSections = 1 | 2 | 8 | 16;
        private TaskCompletionSource<SimParcelProperties>? _parcelRequest;
        private ulong _parcelRequestRegion;
        private ParcelDwellRead? _parcelDwell;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(int LocalId, uint Kind),
            ParcelAccessListRead> _parcelAccessLists = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, ParcelOverlayState> _parcelOverlays = new();
        private ParcelMediaPlaybackState? _parcelMediaPlayback;

        internal ParcelMediaPlaybackState? ParcelMediaPlayback => Volatile.Read(ref _parcelMediaPlayback);
        private ParcelObjectOwnerRead? _parcelObjectOwners;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, ParcelInfoRead> _parcelInfoReads = new();
        private readonly QuietReplyAccumulator<Guid, SimPlaceRow> _placesQueries;
        private TaskCompletionSource<SimLandStatReport>? _landStatRequest;
        private SimParcelProperties? _currentParcel;
        private SimParcelProperties? _selectedParcel;
        private int _agentParcelSequenceId = -1;
        private bool _collisionBanned;

        internal SimParcelProperties? CurrentParcel => Volatile.Read(ref _currentParcel);
        internal SimParcelProperties? SelectedParcel => Volatile.Read(ref _selectedParcel);

        public Task<SimParcelProperties> RequestParcelAsync(float west, float south, float east, float north, CancellationToken token)
        {
            return RequestParcelAsync(0, west, south, east, north, SelectedParcelSequenceId, snapSelection: true, token);
        }

        internal async Task<SimParcelProperties> RequestParcelAsync(ulong regionHandle, float west, float south, float east, float north, int sequenceId, bool snapSelection, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var received = new TaskCompletionSource<SimParcelProperties>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_diagnosticsGate)
            {
                if (_parcelRequest is not null)
                {
                    throw new ParcelException("ParcelRequestInProgress");
                }

                _parcelRequest = received;
                _parcelRequestRegion = regionHandle;
            }

            try
            {
                var login = _login!;
                await QueuePacketToRegionAsync(
                    regionHandle,
                    MessageId.ParcelPropertiesRequest,
                    SimMessages.ParcelPropertiesRequest(login.Agent, login.Session, sequenceId, west, south, east, north, snapSelection),
                    reliable: true,
                    token: stop.Token).ConfigureAwait(false);
                return await received.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new ParcelException("ParcelRequestTimeout");
            }
            finally
            {
                lock (_diagnosticsGate)
                {
                    _parcelRequest = null;
                    _parcelRequestRegion = 0;
                }
            }
        }

        internal async Task RequestHoveredParcelAsync(float west, float south, float east, float north, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var login = _login!;
            await QueuePacketToRegionAsync(
                0,
                MessageId.ParcelPropertiesRequest,
                SimMessages.ParcelPropertiesRequest(
                    login.Agent,
                    login.Session,
                    HoveredParcelSequenceId,
                    west,
                    south,
                    east,
                    north,
                    snapSelection: false),
                reliable: true,
                token: stop.Token).ConfigureAwait(false);
        }

        public async Task<SimParcelProperties> RequestParcelByIdAsync(int localId, ulong regionHandle, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var received = new TaskCompletionSource<SimParcelProperties>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_diagnosticsGate)
            {
                if (_parcelRequest is not null)
                {
                    throw new ParcelException("ParcelRequestInProgress");
                }

                _parcelRequest = received;
            }

            try
            {
                var login = _login!;
                try
                {
                    await QueuePacketToRegionAsync(
                        regionHandle,
                        MessageId.ParcelPropertiesRequestByID,
                        SimMessages.ParcelPropertiesRequestById(login.Agent, login.Session, SelectedParcelSequenceId, localId),
                        true,
                        stop.Token).ConfigureAwait(false);
                }
                catch (ObjectException)
                {
                    throw new ParcelException("ParcelRegionUnavailable");
                }

                return await received.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new ParcelException("ParcelRequestTimeout");
            }
            finally
            {
                lock (_diagnosticsGate)
                {
                    _parcelRequest = null;
                }
            }
        }

        internal async Task<IReadOnlyList<SimPlaceRow>> QueryPlacesAsync(Guid queryId, Guid transactionId, string queryText, uint queryFlags, sbyte category, string simName, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var received = new TaskCompletionSource<IReadOnlyList<SimPlaceRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_placesQueries.Count >= 64 && _placesQueries.Contains(queryId) == false)
            {
                throw new ParcelException("PlacesQueryLimitReached");
            }
            if (_placesQueries.Begin(queryId, received) == false)
            {
                throw new ParcelException("PlacesQueryInProgress");
            }

            try
            {
                var login = _login!;
                await QueuePacketToRegionAsync(
                    0,
                    MessageId.PlacesQuery,
                    SimMessages.PlacesQuery(login.Agent, login.Session, queryId, transactionId, queryText, queryFlags, category, simName),
                    true,
                    stop.Token).ConfigureAwait(false);
                return await received.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new ParcelException("PlacesQueryTimeout");
            }
            catch (ObjectException)
            {
                throw new ParcelException("ParcelRegionUnavailable");
            }
            finally
            {
                _placesQueries.Cancel(queryId);
            }
        }

        internal async Task<SimLandStatReport> RequestLandStatsAsync(uint reportType, uint requestFlags, string filter, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var received = new TaskCompletionSource<SimLandStatReport>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_diagnosticsGate)
            {
                if (_landStatRequest is not null)
                {
                    throw new ParcelException("LandStatRequestInProgress");
                }

                _landStatRequest = received;
            }

            try
            {
                var login = _login!;
                await QueuePacketToRegionAsync(
                    0,
                    MessageId.LandStatRequest,
                    SimMessages.LandStatRequest(login.Agent, login.Session, reportType, requestFlags, filter),
                    true,
                    stop.Token).ConfigureAwait(false);
                return await received.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new ParcelException("LandStatTimeout");
            }
            catch (ObjectException)
            {
                throw new ParcelException("ParcelRegionUnavailable");
            }
            finally
            {
                lock (_diagnosticsGate)
                {
                    _landStatRequest = null;
                }
            }
        }

        public Task<SimParcelDwell> RequestParcelDwellAsync(int localId, CancellationToken token)
        {
            return RequestParcelDwellAsync(localId, 0, token);
        }

        public async Task<SimParcelDwell> RequestParcelDwellAsync(int localId, ulong regionHandle, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var received = new ParcelDwellRead(localId, new TaskCompletionSource<SimParcelDwell>(TaskCreationOptions.RunContinuationsAsynchronously));
            lock (_diagnosticsGate)
            {
                if (_parcelDwell is not null)
                {
                    throw new ParcelException("ParcelDwellRequestInProgress");
                }

                _parcelDwell = received;
            }

            try
            {
                var login = _login!;
                try
                {
                    await QueuePacketToRegionAsync(
                        regionHandle,
                        MessageId.ParcelDwellRequest,
                        SimMessages.ParcelDwellRequest(login.Agent, login.Session, localId),
                        true,
                        stop.Token).ConfigureAwait(false);
                }
                catch (ObjectException)
                {
                    throw new ParcelException("ParcelRegionUnavailable");
                }

                return await received.Completion.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new ParcelException("ParcelDwellTimeout");
            }
            finally
            {
                lock (_diagnosticsGate)
                {
                    _parcelDwell = null;
                }
            }
        }

        private static readonly TimeSpan ParcelAccessListQuiet = TimeSpan.FromMilliseconds(500);

        private sealed class ParcelAccessListRead
        {
            private readonly TaskCompletionSource _first = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly Dictionary<Guid, ParcelAccessEntry> _entries = [];
            private readonly Lock _gate = new();
            private int _packets;

            public Task First => _first.Task;
            public int Packets => Volatile.Read(ref _packets);

            public int Count
            {
                get
                {
                    lock (_gate)
                    {
                        return _entries.Count;
                    }
                }
            }

            public void Add(IReadOnlyList<ParcelAccessEntry> entries)
            {
                lock (_gate)
                {
                    foreach (var entry in entries)
                    {
                        _entries[entry.Id] = entry;
                    }

                    _packets++;
                }

                _first.TrySetResult();
            }

            public IReadOnlyList<ParcelAccessEntry> Entries()
            {
                lock (_gate)
                {
                    return _entries.Values.ToArray();
                }
            }
        }

        public async Task<IReadOnlyList<ParcelAccessEntry>> RequestParcelAccessListAsync(int localId, uint kind, ulong regionHandle, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var read = new ParcelAccessListRead();
            var key = (localId, kind);
            if (_parcelAccessLists.TryAdd(key, read) == false)
            {
                throw new ParcelException("ParcelAccessListRequestInProgress");
            }

            try
            {
                var login = _login!;
                try
                {
                    await QueuePacketToRegionAsync(regionHandle, MessageId.ParcelAccessListRequest, SimMessages.ParcelAccessListRequest(login.Agent, login.Session, kind, localId), true, stop.Token)
                        .ConfigureAwait(false);
                }
                catch (ObjectException)
                {
                    throw new ParcelException("ParcelRegionUnavailable");
                }

                await read.First.WaitAsync(stop.Token).ConfigureAwait(false);
                // A long list comes in several packets with no count (the viewer adds them up, llparcel.cpp:662-687), so it
                // is complete when no more has come for a while
                while (read.Count > 0)
                {
                    var before = read.Packets;
                    await Task.Delay(ParcelAccessListQuiet, _services.Time, stop.Token).ConfigureAwait(false);
                    if (read.Packets == before)
                    {
                        break;
                    }
                }

                return read.Entries();
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new ParcelException("ParcelAccessListTimeout");
            }
            finally
            {
                _parcelAccessLists.TryRemove(key, out _);
            }
        }

        public async Task<IReadOnlyList<ParcelObjectOwner>> RequestParcelObjectOwnersAsync(int localId, ulong regionHandle, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var read = new ParcelObjectOwnerRead(localId, new TaskCompletionSource<IReadOnlyList<ParcelObjectOwner>>(TaskCreationOptions.RunContinuationsAsynchronously));
            lock (_diagnosticsGate)
            {
                if (_parcelObjectOwners is not null)
                {
                    throw new ParcelException("ParcelObjectOwnersRequestInProgress");
                }

                _parcelObjectOwners = read;
            }

            try
            {
                var login = _login!;
                try
                {
                    await QueuePacketToRegionAsync(regionHandle, MessageId.ParcelObjectOwnersRequest, SimMessages.ParcelObjectOwnersRequest(login.Agent, login.Session, localId), true, stop.Token)
                        .ConfigureAwait(false);
                }
                catch (ObjectException)
                {
                    throw new ParcelException("ParcelRegionUnavailable");
                }

                return await read.Completion.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new ParcelException("ParcelObjectOwnersTimeout");
            }
            finally
            {
                lock (_diagnosticsGate)
                {
                    _parcelObjectOwners = null;
                }
            }
        }

        /// <summary>
        /// Reads a parcel with ParcelInfoRequest/ParcelInfoReply, the current parcel lookup the viewer uses for the world
        /// map, place info and script limits (ParcelProperties is UDPDeprecated). Resolves the parcel id with
        /// <see cref="GetParcelIdAsync"/> when only a position is known.
        /// </summary>
        public async Task<ParcelInfo> RequestParcelInfoAsync(Guid parcelId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(parcelId, Guid.Empty);
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var read = _parcelInfoReads.GetOrAdd(parcelId, static _ => new ParcelInfoRead());
            if (read.TryBeginRequest(Now, TimeSpan.FromMilliseconds(500)) == true)
            {
                try
                {
                    var login = _login!;
                    await Objects.SendAsync(MessageId.ParcelInfoRequest, SimMessages.ParcelInfoRequest(login.Agent, login.Session, parcelId), stop.Token).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    _parcelInfoReads.TryRemove(parcelId, out _);
                    read.Completion.TrySetException(error);
                    throw;
                }
            }

            try
            {
                return await read.Completion.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new ParcelException("ParcelInfoTimeout");
            }
        }

        private sealed class ParcelInfoRead
        {
            private readonly object _gate = new();
            private TimeSpan? _lastSent;

            public TaskCompletionSource<ParcelInfo> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public bool TryBeginRequest(TimeSpan now, TimeSpan duplicateWindow)
            {
                lock (_gate)
                {
                    if (_lastSent is { } last && now - last < duplicateWindow)
                    {
                        return false;
                    }

                    _lastSent = now;
                    return true;
                }
            }
        }
        /// <summary>The overlay cell's PF_SOUND_LOCAL bit without copying the overlay; null before its first chunk.</summary>
        internal bool? IsParcelSoundLocal(ulong regionHandle, Vector3 position)
        {
            return _parcelOverlays.TryGetValue(regionHandle, out var overlay) ? overlay.IsSoundLocal(position) : null;
        }

        internal ParcelOverlaySnapshot? GetParcelOverlay(ulong regionHandle)
        {
            return _parcelOverlays.TryGetValue(regionHandle, out var overlay) ? overlay.Snapshot(regionHandle) : null;
        }

        /// <summary>
        /// Applies LLViewerParcelMedia::processParcelMediaCommandMessage: only commands whose flag bit is set act;
        /// PLAY/LOOP resume a paused player and TIME seeks without changing the mode.
        /// </summary>
        private void ApplyParcelMediaCommand(uint flags, uint command, float time, SimParcelProperties? parcel)
        {
            var previous = Volatile.Read(ref _parcelMediaPlayback);
            var mode = previous?.Mode ?? ParcelMediaPlaybackMode.Stopped;
            var position = previous?.Position ?? 0f;
            var url = parcel?.MediaUrl ?? previous?.Url ?? string.Empty;
            var loop = parcel?.MediaLoop ?? previous?.Loop ?? 0;
            var localId = parcel?.LocalId ?? previous?.LocalId ?? 0;
            const uint Stop = 0, Pause = 1, Play = 2, Loop = 3, Time = 6, Unload = 8;
            if ((flags & (1u << (int)Stop)) != 0 && command == Stop)
            {
                mode = ParcelMediaPlaybackMode.Stopped;
            }
            else if ((flags & (1u << (int)Pause)) != 0 && command == Pause)
            {
                mode = ParcelMediaPlaybackMode.Paused;
            }
            else if (((flags & (1u << (int)Play)) != 0 && command == Play)
                || ((flags & (1u << (int)Loop)) != 0 && command == Loop))
            {
                mode = ParcelMediaPlaybackMode.Playing;
            }
            else if ((flags & (1u << (int)Unload)) != 0 && command == Unload)
            {
                mode = ParcelMediaPlaybackMode.Stopped;
            }

            if ((flags & (1u << (int)Time)) != 0)
            {
                position = time;
            }

            var state = new ParcelMediaPlaybackState(mode, url, localId, position, loop);
            if (state == previous)
            {
                return;
            }

            Volatile.Write(ref _parcelMediaPlayback, state);
            _events.TryWrite(new ParcelMediaPlaybackUpdatedEvent(state));
        }

        private void ObserveParcelOverlay(Packet packet, ulong regionHandle)
        {
            if (SimMessages.TryReadParcelOverlay(packet.Body, out var sequenceId, out var data) == false
                || sequenceId is < 0 or >= 4
                || data.Length != 1024)
            {
                return;
            }

            var overlay = _parcelOverlays.GetOrAdd(regionHandle, static _ => new ParcelOverlayState());
            if (overlay.Apply(sequenceId, data) == false)
            {
                return;
            }

            _events.TryWrite(new ParcelOverlayUpdatedEvent(regionHandle, sequenceId, data));
        }

        private sealed record ParcelDwellRead(int LocalId, TaskCompletionSource<SimParcelDwell> Completion);

        private sealed record ParcelObjectOwnerRead(int LocalId, TaskCompletionSource<IReadOnlyList<ParcelObjectOwner>> Completion);

        private sealed class ParcelOverlayState
        {
            private readonly object _gate = new();
            private readonly byte[] _cells = new byte[64 * 64];
            private readonly bool[] _chunks = new bool[4];
            private long _revision;

            public bool Apply(int sequenceId, ReadOnlySpan<byte> data)
            {
                lock (_gate)
                {
                    if (sequenceId is < 0 or >= 4 || data.Length != 1024)
                    {
                        return false;
                    }

                    data.CopyTo(_cells.AsSpan(sequenceId * 1024));
                    _chunks[sequenceId] = true;
                    _revision++;
                    return true;
                }
            }

            public bool? IsSoundLocal(Vector3 position)
            {
                lock (_gate)
                {
                    if (_chunks[0] == false && _chunks[1] == false && _chunks[2] == false && _chunks[3] == false)
                    {
                        return null;
                    }

                    var column = Math.Clamp((int)(position.X / 4f), 0, 63);
                    var row = Math.Clamp((int)(position.Y / 4f), 0, 63);
                    return (_cells[row * 64 + column] & 0x20) != 0;
                }
            }

            public ParcelOverlaySnapshot? Snapshot(ulong regionHandle)
            {
                lock (_gate)
                {
                    var received = _chunks.Count(chunk => chunk == true);
                    return received == 0
                        ? null
                        : new ParcelOverlaySnapshot(regionHandle, (byte[])_cells.Clone(), received, _revision);
                }
            }
        }

        /// <summary>
        /// Mirrors LLViewerParcelMgr's selected-parcel follow-ups: ask for every access-list section against the
        /// selection region, then the parcel dwell when the selection has a local id. The replies arrive as events and
        /// also satisfy any caller-started read.
        /// </summary>
        private void TriggerSelectedParcelReads(ulong regionHandle, int localId)
        {
            if (_login is null)
            {
                return;
            }

            RegionContext context;
            try
            {
                context = GetRegionContext();
            }
            catch (InvalidOperationException)
            {
                return;
            }

            _ = SendSelectedParcelReadsAsync(regionHandle, localId, context.Token);
        }

        private async Task SendSelectedParcelReadsAsync(ulong regionHandle, int localId, CancellationToken token)
        {
            try
            {
                var login = _login!;
                await QueuePacketToRegionAsync(
                    regionHandle,
                    MessageId.ParcelAccessListRequest,
                    SimMessages.ParcelAccessListRequest(login.Agent, login.Session, AllParcelAccessListSections, localId),
                    true,
                    token).ConfigureAwait(false);
                if (localId != 0)
                {
                    await QueuePacketToRegionAsync(regionHandle, MessageId.ParcelDwellRequest, SimMessages.ParcelDwellRequest(login.Agent, login.Session, localId), true, token)
                        .ConfigureAwait(false);
                }
            }
            catch (ObjectException)
            {
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void ObserveLandStatReply(Packet packet)
        {
            if (SimMessages.TryReadLandStatReply(packet.Body, out var report) == false)
            {
                return;
            }

            ObserveLandStatLlsd(report);
        }

        private void ObservePlacesReply(Packet packet)
        {
            if (SimMessages.TryReadPlacesReply(packet.Body, out var reply) == false)
            {
                return;
            }

            ObservePlacesLlsd(reply);
        }

        /// <summary>Applies a LandStatReply from either the UDP form or its EventQueueGet LLSD form.</summary>
        internal void ObserveLandStatLlsd(SimLandStatReport report)
        {
            _events.TryWrite(new LandStatReportReceivedEvent(report));
            lock (_diagnosticsGate)
            {
                _landStatRequest?.TrySetResult(report);
            }
        }

        /// <summary>Applies a PlacesReply from either the UDP form or its EventQueueGet LLSD form.</summary>
        internal void ObservePlacesLlsd(SimPlacesReply reply)
        {
            _events.TryWrite(new PlacesReplyReceivedEvent(reply.QueryId, reply.TransactionId, reply.Rows));
            _placesQueries.Add(reply.QueryId, reply.Rows);
        }

        /// <summary>Applies ParcelProperties from either the UDP form or its EventQueueGet LLSD form.</summary>
        internal void ObserveParcelPropertiesLlsd(SimParcelProperties parcel, ulong regionHandle)
        {
            // LLViewerParcelMgr::processParcelProperties drops PARCEL_RESULT_NO_DATA before touching any parcel.
            if (parcel.RequestResult == -1)
            {
                lock (_diagnosticsGate)
                {
                    if (parcel.SequenceId == SelectedParcelSequenceId
                        && (_parcelRequestRegion == 0 || regionHandle == 0 || regionHandle == _parcelRequestRegion))
                    {
                        _parcelRequest?.TrySetException(new ParcelException("ParcelNoData"));
                    }
                }

                return;
            }

            if (parcel.SequenceId == HoveredParcelSequenceId)
            {
                _events.TryWrite(new ParcelHoveredEvent(parcel));
                return;
            }

            if (parcel.SequenceId is CollisionNotInGroupParcelSequenceId or CollisionBannedParcelSequenceId
                or CollisionNotOnListParcelSequenceId)
            {
                // LLViewerParcelMgr::processParcelProperties keeps BA_BANNED only for the banned sequence;
                // the other collision replies are counted as not banned by isCollisionBanned.
                _collisionBanned = parcel.SequenceId == CollisionBannedParcelSequenceId;
                _events.TryWrite(new ParcelCollisionReceivedEvent(parcel, regionHandle));
                return;
            }

            if (parcel.SequenceId == SelectedParcelSequenceId)
            {
                Volatile.Write(ref _selectedParcel, parcel);
                _events.TryWrite(new ParcelPropertiesReceivedEvent(parcel, regionHandle));
                lock (_diagnosticsGate)
                {
                    if (_parcelRequestRegion == 0 || regionHandle == 0 || regionHandle == _parcelRequestRegion)
                    {
                        _parcelRequest?.TrySetResult(parcel);
                    }
                }

                // The viewer follows a successful selection with the full access-list set and parcel dwell.
                TriggerSelectedParcelReads(regionHandle, parcel.LocalId);
                return;
            }

            // Agent parcel sequence ids increment on every parcel transit; stale replies are dropped.
            if (parcel.SequenceId == 0 || parcel.SequenceId > _agentParcelSequenceId)
            {
                _agentParcelSequenceId = parcel.SequenceId;
                var activeRegion = _login?.RegionHandle ?? 0;
                if (regionHandle == 0 || regionHandle == activeRegion)
                {
                    Volatile.Write(ref _currentParcel, parcel);
                }
                _events.TryWrite(new ParcelPropertiesReceivedEvent(parcel, regionHandle));
            }
        }

        /// <summary>Applies ParcelObjectOwnersReply rows from either transport.</summary>
        internal void ObserveParcelObjectOwnersLlsd(IReadOnlyList<SimParcelObjectOwner> ownerRows)
        {
            var owners = ownerRows.Where(row => row.OwnerId != Guid.Empty)
                .Select(row => new ParcelObjectOwner(row.OwnerId, row.IsGroupOwned, row.Count, row.Online))
                .ToArray();
            lock (_diagnosticsGate)
            {
                var localId = _parcelObjectOwners?.LocalId ?? 0;
                _events.TryWrite(new ParcelObjectOwnersReceivedEvent(localId, Array.AsReadOnly(owners)));
                _parcelObjectOwners?.Completion.TrySetResult(Array.AsReadOnly(owners));
            }
        }

        private void ObserveParcels(Packet packet, ulong regionHandle)
        {
            switch (packet.Message)
            {
                case MessageId.ParcelProperties when SimMessages.TryReadParcelProperties(packet.Body, out var parcel):
                    ObserveParcelPropertiesLlsd(parcel, regionHandle);
                    break;
                case MessageId.ParcelInfoReply when SimMessages.TryReadParcelInfo(packet.Body, out var info):
                    _events.TryWrite(new ParcelInfoReceivedEvent(info));
                    if (_parcelInfoReads.TryRemove(info.ParcelId, out var pendingInfo))
                    {
                        pendingInfo.Completion.TrySetResult(info);
                    }

                    break;
                case MessageId.ParcelDwellReply when SimMessages.TryReadParcelDwell(packet.Body, out var dwell):
                    NoteParcelId(dwell.LocalId, dwell.ParcelId);
                    lock (_diagnosticsGate)
                    {
                        if (_parcelDwell is { } pendingDwell && pendingDwell.LocalId != dwell.LocalId && pendingDwell.LocalId != 0)
                        {
                            break;
                        }

                        _events.TryWrite(new ParcelDwellReceivedEvent(dwell));
                        _parcelDwell?.Completion.TrySetResult(dwell);
                    }

                    break;
                case MessageId.ParcelMediaUpdate when SimMessages.TryReadParcelMediaUpdate(packet.Body, out var mediaUpdate):
                    if (Volatile.Read(ref _currentParcel) is { } mediaParcel)
                    {
                        var state = new ParcelMediaState(
                            mediaUpdate.Url,
                            mediaUpdate.MediaId,
                            mediaUpdate.AutoScale,
                            mediaUpdate.MediaType,
                            mediaUpdate.Description,
                            mediaUpdate.Width,
                            mediaUpdate.Height,
                            mediaUpdate.Loop);
                        var changed = mediaParcel.MediaUrl != state.Url
                            || mediaParcel.MediaId != state.MediaId
                            || mediaParcel.MediaAutoScale != state.AutoScale
                            || mediaParcel.MediaType != state.MediaType
                            || mediaParcel.MediaDescription != state.Description
                            || mediaParcel.MediaWidth != state.Width
                            || mediaParcel.MediaHeight != state.Height
                            || mediaParcel.MediaLoop != state.Loop;
                        if (changed == true)
                        {
                            Volatile.Write(ref _currentParcel, mediaParcel with
                            {
                                MediaUrl = state.Url,
                                MediaId = state.MediaId,
                                MediaAutoScale = state.AutoScale,
                                MediaType = state.MediaType,
                                MediaDescription = state.Description,
                                MediaWidth = state.Width,
                                MediaHeight = state.Height,
                                MediaLoop = state.Loop,
                            });
                        }

                        _events.TryWrite(new ParcelMediaUpdatedEvent(mediaParcel.LocalId, state, changed));
                    }

                    break;
                case MessageId.ForceObjectSelect when SimMessages.TryReadForceObjectSelect(packet.Body, out var resetList, out var localIds):
                    var outlined = localIds.Select(localId => Objects.TryGetObjectByLocalId(regionHandle, localId, out var found) ? found.Id : Guid.Empty)
                        .Where(static id => id != Guid.Empty)
                        .ToArray();
                    _events.TryWrite(new ObjectsOutlinedEvent(outlined, resetList));
                    break;
                case MessageId.ParcelObjectOwnersReply when SimMessages.TryReadParcelObjectOwnersReply(packet.Body, out var ownerRows):
                    ObserveParcelObjectOwnersLlsd(ownerRows);
                    break;
                case MessageId.ParcelMediaCommandMessage when SimMessages.TryReadParcelMediaCommand(packet.Body, out var command):
                    var commandParcel = Volatile.Read(ref _currentParcel);
                    var commandLocalId = commandParcel?.LocalId ?? 0;
                    _events.TryWrite(new ParcelMediaCommandEvent(command.Flags, command.Command, command.Time, commandLocalId));
                    ApplyParcelMediaCommand(command.Flags, command.Command, command.Time, commandParcel);
                    break;
                case MessageId.ParcelAccessListReply
                    when SimMessages.TryReadParcelAccessListReply(packet.Body, out var accessAgent, out var accessFlags, out var accessLocalId, out var accessRows) && accessAgent == AgentId:
                    var accessEntries = accessRows.Where(row => row.Id != Guid.Empty)
                        .GroupBy(row => row.Id)
                        .Select(group => new ParcelAccessEntry(group.Key, group.Last().Time, group.Last().Flags))
                        .ToArray();
                    var accessResult = Array.AsReadOnly(accessEntries);
                    _events.TryWrite(new ParcelAccessListReceivedEvent(accessLocalId, accessFlags, accessResult));
                    foreach (var section in new uint[] { 1, 2, 8, 16 })
                    {
                        if ((accessFlags & section) != 0
                            && _parcelAccessLists.TryGetValue((accessLocalId, section), out var pendingAccess))
                        {
                            pendingAccess.Add(accessResult);
                        }
                    }

                    break;
            }
        }
    }

    public sealed class ParcelException : Exception
    {
        public ParcelException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }
}
