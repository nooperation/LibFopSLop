using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ParcelPropertiesReceivedEvent(SimParcelProperties Parcel) : ClientEvent;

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

    /// <summary>One access/ban entry, or one experience key for the experience sections.</summary>
    public sealed record ParcelAccessEntry(Guid Id, int Time, uint Flags);

    /// <summary>Published for every accepted ParcelAccessListReply; Flags is the section flag.</summary>
    public sealed record ParcelAccessListReceivedEvent(int ParcelLocalId, uint Flags,
        IReadOnlyList<ParcelAccessEntry> Entries) : ClientEvent;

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
    public sealed record ParcelMediaState(string Url, Guid MediaId, byte AutoScale, string MediaType, string Description,
        int Width, int Height, byte Loop);

    /// <summary>Published for the hovered-parcel reply (HOVERED_PARCEL_SEQ_ID), which does not replace the agent parcel.</summary>
    public sealed record ParcelHoveredEvent(SimParcelProperties Parcel) : ClientEvent;

    /// <summary>Published for a collision parcel reply (-20000 not in group, -30000 banned, -40000 not on list).</summary>
    public sealed record ParcelCollisionReceivedEvent(SimParcelProperties Parcel) : ClientEvent;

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

    /// <summary>Published for every ParcelObjectOwnersReply page.</summary>
    public sealed record ParcelObjectOwnersReceivedEvent(int ParcelLocalId,
        IReadOnlyList<ParcelObjectOwner> Owners) : ClientEvent;

    /// <summary>A region's decoded 64x64 parcel overlay, one byte per 4 m cell.</summary>
    public sealed class ParcelOverlaySnapshot
    {
        private const int Edge = 64;
        private readonly byte[] _cells;

        internal ParcelOverlaySnapshot(ulong regionHandle, byte[] cells, int chunksReceived)
        {
            RegionHandle = regionHandle;
            _cells = cells;
            ChunksReceived = chunksReceived;
        }

        public ulong RegionHandle { get; }
        public int ChunksReceived { get; }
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
        /// Sends the legacy PlacesQuery and resolves with the first reply for the query id. The viewer uses a null
        /// query id for the agent's land holdings and the group id for group-owned land. Every reply is also
        /// published as <see cref="PlacesReplyReceivedEvent"/> because the dataserver may answer in multiple packets.
        /// </summary>
        public Task<IReadOnlyList<SimPlaceRow>> QueryPlacesAsync(Guid queryId, Guid transactionId, string queryText,
            uint queryFlags, sbyte category, string simName, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(queryText);
            ArgumentNullException.ThrowIfNull(simName);
            return _client.GetConnectedSession().QueryPlacesAsync(queryId, transactionId, queryText, queryFlags, category,
                simName, cancellationToken);
        }

        /// <summary>The viewer's startup land-holdings query: owned parcels, no text, any category, null ids.</summary>
        public Task<IReadOnlyList<SimPlaceRow>> QueryOwnedPlacesAsync(CancellationToken cancellationToken = default)
        {
            return QueryPlacesAsync(Guid.Empty, Guid.Empty, string.Empty, DirFindFlags.AgentOwned, -1, string.Empty,
                cancellationToken);
        }

        /// <summary>
        /// Sends the viewer's LandStatRequest (top scripts or top colliders) and resolves with the next reply. The
        /// simulator filters by the report type and the ByParcel/ByOwner/ByObject/ByParcelName flags.
        /// </summary>
        public Task<SimLandStatReport> GetLandStatsAsync(uint reportType, uint requestFlags, string filter,
            CancellationToken cancellationToken = default)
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
        public Task<SimParcelProperties> GetParcelAtAsync(Vector3 regionLocalPosition, ulong regionHandle,
            CancellationToken cancellationToken = default)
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
            return _client.GetConnectedSession().RequestParcelAsync(regionHandle, west, south, west + 4, south + 4,
                -10000, snapSelection: true, cancellationToken);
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
        public Task<SimParcelProperties> GetParcelByIdAsync(int parcelLocalId, ulong regionHandle = 0,
            CancellationToken cancellationToken = default)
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
        public Task<IReadOnlyList<ParcelAccessEntry>> GetAccessListAsync(int parcelLocalId, ParcelAccessListKind kind,
            ulong regionHandle = 0, CancellationToken cancellationToken = default)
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

            return _client.GetConnectedSession().RequestParcelAccessListAsync(parcelLocalId, (uint)kind, regionHandle,
                cancellationToken);
        }

        /// <summary>
        /// Requests object owners for a parcel local id from the region that owns it. Replies have no local id, so the
        /// first page completes the call; later pages publish ParcelObjectOwnersReceivedEvent.
        /// </summary>
        public Task<IReadOnlyList<ParcelObjectOwner>> GetObjectOwnersAsync(int parcelLocalId, ulong regionHandle = 0,
            CancellationToken cancellationToken = default)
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
    }

    internal sealed partial class ClientSession
    {
        private const int SelectedParcelSequenceId = -10000;
        private const int CollisionNotInGroupParcelSequenceId = -20000;
        private const int CollisionBannedParcelSequenceId = -30000;
        private const int CollisionNotOnListParcelSequenceId = -40000;
        private const int HoveredParcelSequenceId = -50000;
        private const uint AllParcelAccessListSections = 1 | 2 | 8 | 16;
        private TaskCompletionSource<SimParcelProperties>? _parcelRequest;
        private ulong _parcelRequestRegion;
        private ParcelDwellRead? _parcelDwell;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(int LocalId, uint Kind),
            TaskCompletionSource<IReadOnlyList<ParcelAccessEntry>>> _parcelAccessLists = new();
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

        internal SimParcelProperties? CurrentParcel => Volatile.Read(ref _currentParcel);
        internal SimParcelProperties? SelectedParcel => Volatile.Read(ref _selectedParcel);

        public Task<SimParcelProperties> RequestParcelAsync(float west, float south, float east, float north, CancellationToken token)
        {
            return RequestParcelAsync(0, west, south, east, north, SelectedParcelSequenceId, snapSelection: true, token);
        }

        internal async Task<SimParcelProperties> RequestParcelAsync(ulong regionHandle, float west, float south, float east, float north,
            int sequenceId, bool snapSelection, CancellationToken token)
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
                await QueuePacketToRegionAsync(regionHandle, MessageId.ParcelPropertiesRequest,
                    SimMessages.ParcelPropertiesRequest(login.Agent, login.Session, sequenceId, west, south, east, north, snapSelection),
                    reliable: true, token: stop.Token).ConfigureAwait(false);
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
            await QueuePacketToRegionAsync(0, MessageId.ParcelPropertiesRequest,
                SimMessages.ParcelPropertiesRequest(login.Agent, login.Session, HoveredParcelSequenceId, west, south, east, north,
                    snapSelection: false), reliable: true, token: stop.Token).ConfigureAwait(false);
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
                    await QueuePacketToRegionAsync(regionHandle, MessageId.ParcelPropertiesRequestByID,
                        SimMessages.ParcelPropertiesRequestById(login.Agent, login.Session, SelectedParcelSequenceId, localId),
                        true, stop.Token).ConfigureAwait(false);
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

        internal async Task<IReadOnlyList<SimPlaceRow>> QueryPlacesAsync(Guid queryId, Guid transactionId, string queryText,
            uint queryFlags, sbyte category, string simName, CancellationToken token)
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
                await QueuePacketToRegionAsync(0, MessageId.PlacesQuery,
                    SimMessages.PlacesQuery(login.Agent, login.Session, queryId, transactionId, queryText, queryFlags,
                        category, simName), true, stop.Token).ConfigureAwait(false);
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

        internal async Task<SimLandStatReport> RequestLandStatsAsync(uint reportType, uint requestFlags, string filter,
            CancellationToken token)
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
                await QueuePacketToRegionAsync(0, MessageId.LandStatRequest,
                    SimMessages.LandStatRequest(login.Agent, login.Session, reportType, requestFlags, filter), true,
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
            var received = new ParcelDwellRead(localId,
                new TaskCompletionSource<SimParcelDwell>(TaskCreationOptions.RunContinuationsAsynchronously));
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
                    await QueuePacketToRegionAsync(regionHandle, MessageId.ParcelDwellRequest,
                        SimMessages.ParcelDwellRequest(login.Agent, login.Session, localId), true, stop.Token).ConfigureAwait(false);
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

        public async Task<IReadOnlyList<ParcelAccessEntry>> RequestParcelAccessListAsync(int localId, uint kind,
            ulong regionHandle, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var received = new TaskCompletionSource<IReadOnlyList<ParcelAccessEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var key = (localId, kind);
            if (_parcelAccessLists.TryAdd(key, received) == false)
            {
                throw new ParcelException("ParcelAccessListRequestInProgress");
            }

            try
            {
                var login = _login!;
                try
                {
                    await QueuePacketToRegionAsync(regionHandle, MessageId.ParcelAccessListRequest,
                        SimMessages.ParcelAccessListRequest(login.Agent, login.Session, kind, localId), true, stop.Token)
                        .ConfigureAwait(false);
                }
                catch (ObjectException)
                {
                    throw new ParcelException("ParcelRegionUnavailable");
                }

                return await received.Task.WaitAsync(stop.Token).ConfigureAwait(false);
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

        public async Task<IReadOnlyList<ParcelObjectOwner>> RequestParcelObjectOwnersAsync(int localId,
            ulong regionHandle, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var read = new ParcelObjectOwnerRead(localId,
                new TaskCompletionSource<IReadOnlyList<ParcelObjectOwner>>(TaskCreationOptions.RunContinuationsAsynchronously));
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
                    await QueuePacketToRegionAsync(regionHandle, MessageId.ParcelObjectOwnersRequest,
                        SimMessages.ParcelObjectOwnersRequest(login.Agent, login.Session, localId), true, stop.Token)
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
                    await Objects.SendAsync(MessageId.ParcelInfoRequest,
                        SimMessages.ParcelInfoRequest(login.Agent, login.Session, parcelId), stop.Token).ConfigureAwait(false);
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

        private sealed record ParcelObjectOwnerRead(int LocalId,
            TaskCompletionSource<IReadOnlyList<ParcelObjectOwner>> Completion);

        private sealed class ParcelOverlayState
        {
            private readonly object _gate = new();
            private readonly byte[] _cells = new byte[64 * 64];
            private readonly bool[] _chunks = new bool[4];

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
                    return true;
                }
            }

            public ParcelOverlaySnapshot? Snapshot(ulong regionHandle)
            {
                lock (_gate)
                {
                    var received = _chunks.Count(chunk => chunk == true);
                    return received == 0
                        ? null
                        : new ParcelOverlaySnapshot(regionHandle, (byte[])_cells.Clone(), received);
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
                await QueuePacketToRegionAsync(regionHandle, MessageId.ParcelAccessListRequest,
                    SimMessages.ParcelAccessListRequest(login.Agent, login.Session, AllParcelAccessListSections, localId),
                    true, token).ConfigureAwait(false);
                if (localId != 0)
                {
                    await QueuePacketToRegionAsync(regionHandle, MessageId.ParcelDwellRequest,
                        SimMessages.ParcelDwellRequest(login.Agent, login.Session, localId), true, token)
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
                _events.TryWrite(new ParcelCollisionReceivedEvent(parcel));
                return;
            }

            if (parcel.SequenceId == SelectedParcelSequenceId)
            {
                Volatile.Write(ref _selectedParcel, parcel);
                _events.TryWrite(new ParcelPropertiesReceivedEvent(parcel));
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
                _events.TryWrite(new ParcelPropertiesReceivedEvent(parcel));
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
                        var state = new ParcelMediaState(mediaUpdate.Url, mediaUpdate.MediaId, mediaUpdate.AutoScale,
                            mediaUpdate.MediaType, mediaUpdate.Description, mediaUpdate.Width, mediaUpdate.Height,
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
                    when SimMessages.TryReadParcelAccessListReply(packet.Body, out var accessAgent, out var accessFlags,
                        out var accessLocalId, out var accessRows) && accessAgent == AgentId:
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
                            pendingAccess.TrySetResult(accessResult);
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
