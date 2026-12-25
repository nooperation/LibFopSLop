using System.Numerics;
using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        // roles_constants.h: GP_LAND_MANAGE_BANNED, GP_LAND_MANAGE_ALLOWED, GP_LAND_OPTIONS and GP_LAND_ADMIN.
        private const ulong GroupPowerLandDeed = 1UL << 12;
        private const ulong GroupPowerLandRelease = 1UL << 13;
        private const ulong GroupPowerLandSetSaleInfo = 1UL << 14;
        private const ulong GroupPowerLandDivideJoin = 1UL << 15;
        private const ulong GroupPowerLandFindPlaces = 1UL << 17;
        private const ulong GroupPowerLandChangeIdentity = 1UL << 18;
        private const ulong GroupPowerLandSetLandingPoint = 1UL << 19;
        private const ulong GroupPowerLandChangeMedia = 1UL << 20;
        private const ulong GroupPowerLandOptions = 1UL << 22;
        private const ulong GroupPowerLandAllowEditLand = 1UL << 23;
        private const ulong GroupPowerLandAllowFly = 1UL << 24;
        private const ulong RegionFlagBlockFly = 1UL << 19;
        private const ulong GroupPowerLandManageAllowed = 1UL << 29;
        private const ulong GroupPowerLandManageBanned = 1UL << 30;
        private const ulong GroupPowerLandManagePasses = 1UL << 31;
        private const ulong GroupPowerLandAdmin = 1UL << 32;
        private const int ParcelMaxAccessList = 300;
        private const int ParcelMaxExperienceList = 24;
        private const ulong RegionFlagBlockTerraform = 1UL << 6;
        private const ulong RegionFlagBlockLandResell = 1UL << 7;
        private const ulong RegionFlagAllowParcelChanges = 1UL << 26;
        private const ulong GroupPowerLandReturnGroupSet = 1UL << 33;
        private const ulong GroupPowerLandReturnNonGroup = 1UL << 34;
        private const ulong GroupPowerLandReturnGroupOwned = 1UL << 48;
        private const int ParcelReturnListMaximum = 255;

        // llparcelflags.h: the About Land power that governs each parcel flag. Every settable bit belongs to exactly
        // one mask; PF_ALLOW_DEED_TO_GROUP/PF_CONTRIBUTE_WITH_DEED are owner-only.
        private const uint ParcelFlagOptions = (1u << 0) | (1u << 1) | (1u << 3) | (1u << 4) | (1u << 5) | (1u << 6)
            | (1u << 21) | (1u << 25) | (1u << 26) | (1u << 27) | (1u << 28);
        private const uint ParcelFlagIdentity = (1u << 17) | (1u << 18);
        private const uint ParcelFlagFindPlaces = 1u << 12;
        private const uint ParcelFlagSale = (1u << 2) | (1u << 7) | (1u << 16);
        private const uint ParcelFlagMedia = (1u << 15) | (1u << 19) | (1u << 20) | (1u << 29) | (1u << 30);
        private const uint ParcelFlagAccess = (1u << 8) | (1u << 9) | (1u << 10) | (1u << 11) | (1u << 22)
            | (1u << 23) | (1u << 24) | (1u << 31);
        private const uint ParcelFlagOwnerOnly = (1u << 13) | (1u << 14);

        /// <summary>
        /// LLViewerParcelMgr::isParcelOwnedByAgent (llviewerparcelmgr.cpp:2638-2666): the agent owns the parcel
        /// directly, or the parcel's owner id is a group where the agent's cached membership holds the power.
        /// Public land is never owned; the viewer's god branch has no headless equivalent.
        /// </summary>
        /// <summary>
        /// <c>LLAgent::canFly</c> (llagent.cpp:865-882): false in a block-fly region; otherwise the agent parcel's
        /// allow-fly flag, which owners (and groups with GP_LAND_ALLOW_FLY) bypass. Unknown parcel: false, as upstream.
        /// </summary>
        internal bool CanFly()
        {
            if ((_regionFlags & RegionFlagBlockFly) != 0)
            {
                return false;
            }

            if (CurrentParcel is not { } parcel)
            {
                return false;
            }

            return IsParcelOwnedByAgent(parcel, GroupPowerLandAllowFly) || parcel.AllowsFly;
        }

        private bool IsParcelOwnedByAgent(SimParcelProperties parcel, ulong groupPower)
        {
            if (_login is not { } login)
            {
                return false;
            }

            if (parcel.OwnerId == login.Agent)
            {
                return true;
            }

            if (parcel.OwnerId == Guid.Empty)
            {
                return false;
            }

            return HasGroupPower(parcel.OwnerId, groupPower);
        }

        private bool HasGroupPower(Guid group, ulong power)
        {
            return group != Guid.Empty && _groupMemberships.TryGetValue(group, out var membership)
                && (membership.GroupPowers & power) != 0;
        }

        /// <summary>
        /// LLViewerParcelMgr::isParcelModifiableByAgent (llviewerparcelmgr.cpp:2670-2689): ownership through
        /// the power, except that an agent-owned parcel whose status is not OS_LEASED (0) is not modifiable.
        /// </summary>
        private bool IsParcelModifiableByAgent(SimParcelProperties parcel, ulong groupPower)
        {
            if (IsParcelOwnedByAgent(parcel, groupPower) == false)
            {
                return false;
            }

            return parcel.OwnerId != _login?.Agent || parcel.Status == 0;
        }

        /// <summary>
        /// The first half of the viewer's Avatar.EnableFreezeEject check (llviewermenu.cpp:4078-4109): the target
        /// region's overlay cell must be owned by this agent and not by the active group.
        /// </summary>
        private bool OverlayGrantsModeration(ulong regionHandle, Vector3 position)
        {
            var overlay = GetParcelOverlay(regionHandle);
            return overlay is not null && overlay.IsOwnedSelf(position) == true && overlay.IsOwnedGroup(position) == false;
        }

        private Task<SimParcelProperties> RequestModerationParcelAsync(ulong regionHandle, Vector3 position, CancellationToken token)
        {
            var west = MathF.Floor(position.X / 4) * 4;
            var south = MathF.Floor(position.Y / 4) * 4;
            return RequestParcelAsync(regionHandle, west, south, west + 4, south + 4, SelectedParcelSequenceId, snapSelection: true, token);
        }

        /// <summary>Resolves an observed other avatar to the position and region the viewer's action uses.</summary>
        private (ulong RegionHandle, Vector3 Position) ResolveModerationTarget(Guid avatarId)
        {
            var login = _login;
            if (login is null)
            {
                throw new InvalidOperationException("Moderating an avatar requires a ready session.");
            }

            if (avatarId == login.Agent)
            {
                throw new ParcelException("ParcelModerationSelf");
            }

            if (_scene.TryGetAvatar(avatarId, out var target) == false)
            {
                throw new ParcelException("ParcelModerationTargetNotObserved");
            }

            if (target.Position is not { } position)
            {
                throw new ParcelException("ParcelModerationTargetPositionUnknown");
            }

            return (target.RegionHandle, position);
        }

        /// <summary>
        /// Avatar.EnableFreezeEject (llviewermenu.cpp:4078-4109) from cached data only, for menu enablement: the
        /// target's overlay cell is the agent's, or the target stands in the agent's current parcel (packed
        /// bitmap) and that parcel is owned by the agent or grants GP_LAND_ADMIN. A target on another parcel
        /// reports false; Freeze/Eject still re-check against a fresh parcel request.
        /// </summary>
        internal bool CanModerateAvatar(Guid avatarId)
        {
            if (_login is not { } login || avatarId == login.Agent
                || _scene.TryGetAvatar(avatarId, out var target) == false
                || target.Position is not { } position)
            {
                return false;
            }

            if (OverlayGrantsModeration(target.RegionHandle, position))
            {
                return true;
            }

            return IsInAgentParcel(target.RegionHandle, position)
                && IsParcelOwnedByAgent(CurrentParcel!, GroupPowerLandAdmin);
        }

        /// <summary>
        /// FreezeUser (llviewermenu.cpp:3889-3926,4078-4109): the overlay self-cell or GP_LAND_ADMIN on the
        /// parcel under the target grants control; sends the viewer's reliable body to the target's region circuit.
        /// </summary>
        internal async Task FreezeAvatarAsync(Guid avatarId, bool unfreeze, CancellationToken token)
        {
            var (regionHandle, position) = ResolveModerationTarget(avatarId);
            if (OverlayGrantsModeration(regionHandle, position) == false)
            {
                var parcel = await RequestModerationParcelAsync(regionHandle, position, token).ConfigureAwait(false);
                if (IsParcelOwnedByAgent(parcel, GroupPowerLandAdmin) == false)
                {
                    throw new ParcelException("ParcelPermissionRequired");
                }
            }

            var login = _login!;
            await SendRawToRegionAsync(
                regionHandle,
                MessageId.FreezeUser,
                SimMessages.FreezeUser(login.Agent, login.Session, avatarId, unfreeze ? 1u : 0u),
                reliable: true,
                zeroCode: false,
                token).ConfigureAwait(false);
        }

        /// <summary>
        /// EjectUser (llviewermenu.cpp:4012-4109): the overlay self-cell or GP_LAND_ADMIN grants eject; the ban
        /// form additionally requires GP_LAND_MANAGE_BANNED on the parcel, which the viewer reads even when the
        /// overlay already grants control.
        /// </summary>
        internal async Task EjectAvatarAsync(Guid avatarId, bool ban, CancellationToken token)
        {
            var (regionHandle, position) = ResolveModerationTarget(avatarId);
            var overlayGrants = OverlayGrantsModeration(regionHandle, position);
            SimParcelProperties? parcel = null;
            if (overlayGrants == false || ban == true)
            {
                parcel = await RequestModerationParcelAsync(regionHandle, position, token).ConfigureAwait(false);
            }

            if (overlayGrants == false && IsParcelOwnedByAgent(parcel!, GroupPowerLandAdmin) == false)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }

            if (ban == true && IsParcelOwnedByAgent(parcel!, GroupPowerLandManageBanned) == false)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }

            var login = _login!;
            await SendRawToRegionAsync(
                regionHandle,
                MessageId.EjectUser,
                SimMessages.EjectUser(login.Agent, login.Session, avatarId, ban ? 1u : 0u),
                reliable: true,
                zeroCode: false,
                token).ConfigureAwait(false);
        }

        /// <summary>
        /// ParcelAccessListUpdate (llviewerparcelmgr.cpp:2153-2246): replaces one section after the same
        /// modifiability gate the land access panel uses. Access needs GP_LAND_MANAGE_ALLOWED and the region
        /// access override; ban needs GP_LAND_MANAGE_BANNED; experience lists need GP_LAND_OPTIONS. The
        /// complete section is resent in viewer-sized chunks with one transaction id; an empty section sends
        /// the viewer's null placeholder row.
        /// </summary>
        internal async Task UpdateParcelAccessListAsync(int localId, ulong regionHandle, ParcelAccessListKind kind, IReadOnlyList<ParcelAccessEntry> entries, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(entries);
            var power = kind switch
            {
                ParcelAccessListKind.Access => GroupPowerLandManageAllowed,
                ParcelAccessListKind.Ban => GroupPowerLandManageBanned,
                ParcelAccessListKind.AllowExperience or ParcelAccessListKind.BlockExperience => GroupPowerLandOptions,
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Select exactly one access-list section."),
            };
            var maximum = kind is ParcelAccessListKind.Access or ParcelAccessListKind.Ban
                ? ParcelMaxAccessList
                : ParcelMaxExperienceList;
            if (entries.Count > maximum)
            {
                throw new ParcelException("ParcelAccessListFull");
            }

            var seen = new HashSet<Guid>();
            foreach (var entry in entries)
            {
                if (entry.Id == Guid.Empty)
                {
                    throw new ParcelException("ParcelAccessListNullEntry");
                }

                if (seen.Add(entry.Id) == false)
                {
                    throw new ParcelException("ParcelAccessListDuplicateEntry");
                }
            }

            var parcel = await RequestParcelByIdAsync(localId, regionHandle, token).ConfigureAwait(false);
            if (IsParcelModifiableByAgent(parcel, power) == false)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }

            if (kind == ParcelAccessListKind.Access && parcel.AllowAccessOverride == false)
            {
                throw new ParcelException("ParcelAccessListOverrideDisabled");
            }

            if (kind is ParcelAccessListKind.Access or ParcelAccessListKind.Ban
                && entries.Any(entry => entry.Id == parcel.OwnerId))
            {
                throw new ParcelException("ParcelAccessListOwnerDisallowed");
            }

            var login = _login!;
            var rows = entries.Select(entry => (entry.Id, entry.Time, entry.Flags)).ToArray();
            var packets = SimMessages.ParcelAccessListUpdate(login.Agent, login.Session, Guid.NewGuid(), (uint)kind, localId, rows);
            foreach (var packet in packets)
            {
                await SendRawToRegionAsync(regionHandle, MessageId.ParcelAccessListUpdate, packet, reliable: true, zeroCode: true, token).ConfigureAwait(false);
            }
        }

        private static ulong ParcelReturnPower(ParcelReturnType type)
        {
            return type switch
            {
                ParcelReturnType.Owner => GroupPowerLandReturnGroupOwned,
                ParcelReturnType.Group => GroupPowerLandReturnGroupSet,
                ParcelReturnType.Other => GroupPowerLandReturnNonGroup,
                _ => 0,
            };
        }

        internal bool CanReturnParcelObjects(SimParcelProperties parcel, ParcelReturnType type)
        {
            if (type == ParcelReturnType.List)
            {
                return IsParcelModifiableByAgent(parcel, GroupPowerLandReturnGroupOwned)
                    || IsParcelModifiableByAgent(parcel, GroupPowerLandReturnGroupSet)
                    || IsParcelModifiableByAgent(parcel, GroupPowerLandReturnNonGroup);
            }

            return IsParcelModifiableByAgent(parcel, ParcelReturnPower(type));
        }

        /// <summary>
        /// The sell-land floater's can_be_sold gate (llfloaterland.cpp:649-658): no auction, and either the
        /// region allows resale and the agent can set sale info on the parcel, or an estate manager owns the
        /// region and the parcel is the region owner's. The viewer's god branch has no headless equivalent.
        /// </summary>
        private bool CanSellParcelObjects(SimParcelProperties parcel, ulong regionHandle)
        {
            if (parcel.AuctionId != 0)
            {
                return false;
            }

            var estate = RegionEstateState(regionHandle);
            var ownerSellable = estate is { } region
                && (region.Flags & RegionFlagBlockLandResell) == 0
                && IsParcelModifiableByAgent(parcel, GroupPowerLandSetSaleInfo);
            var managerSellable = estate is { } state
                && (state.IsEstateManager || _login?.Agent == state.SimOwner)
                && parcel.OwnerId == state.SimOwner;
            return ownerSellable || managerSellable;
        }

        private static void ValidateParcelReturnList(ParcelReturnType type, IReadOnlyList<Guid>? ids)
        {
            if (type == ParcelReturnType.List)
            {
                if (ids is not { Count: > 0 })
                {
                    throw new ParcelException("ParcelReturnListRequired");
                }

                if (ids.Count > ParcelReturnListMaximum)
                {
                    throw new ParcelException("ParcelReturnListFull");
                }

                if (ids.Any(id => id == Guid.Empty))
                {
                    throw new ParcelException("ParcelReturnListNullEntry");
                }
            }
            else if (ids is { Count: > 0 })
            {
                throw new ParcelException("ParcelReturnListNotAllowed");
            }
        }

        /// <summary>
        /// ParcelReturnObjects (llfloaterland.cpp:1383-1421,1444-1518): owner/group/other returns need the
        /// matching GP_LAND_RETURN_* power and the list form needs any of them. The viewer highlights the
        /// set with ParcelSelectObjects and confirms before this packet; the wire body always carries the
        /// null TaskID row and either the owner list or a null OwnerID row.
        /// </summary>
        internal async Task ReturnParcelObjectsAsync(int localId, ulong regionHandle, ParcelReturnType type, IReadOnlyList<Guid>? ownerIds, CancellationToken token)
        {
            ValidateParcelReturnList(type, ownerIds);
            var parcel = await RequestParcelByIdAsync(localId, regionHandle, token).ConfigureAwait(false);
            if (CanReturnParcelObjects(parcel, type) == false)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }

            var login = _login!;
            await SendRawToRegionAsync(
                regionHandle,
                MessageId.ParcelReturnObjects,
                SimMessages.ParcelReturnObjects(login.Agent, login.Session, localId, (uint)type, ownerIds),
                reliable: true,
                zeroCode: true,
                token).ConfigureAwait(false);
        }

        /// <summary>
        /// ParcelSelectObjects (llfloaterland.cpp:173-214,1762-1811): highlights the Objects panel's
        /// owner/group/other set or an owner list under the same return powers. Owner/group/other send the
        /// viewer's null ReturnID row.
        /// </summary>
        internal async Task SelectParcelObjectsAsync(int localId, ulong regionHandle, ParcelReturnType type, IReadOnlyList<Guid>? ownerIds, CancellationToken token)
        {
            ValidateParcelReturnList(type, ownerIds);
            var parcel = await RequestParcelByIdAsync(localId, regionHandle, token).ConfigureAwait(false);
            var allowed = type == ParcelReturnType.Sell
                ? CanSellParcelObjects(parcel, regionHandle)
                : CanReturnParcelObjects(parcel, type);
            if (allowed == false)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }

            var login = _login!;
            await SendRawToRegionAsync(
                regionHandle,
                MessageId.ParcelSelectObjects,
                SimMessages.ParcelSelectObjects(login.Agent, login.Session, localId, (uint)type, ownerIds),
                reliable: true,
                zeroCode: true,
                token).ConfigureAwait(false);
        }

        /// <summary>
        /// ParcelSetOtherCleanTime (llfloaterland.cpp:1365-1381,1850-1861): the Objects panel enables the
        /// control when any return power is modifiable and its commit only sends a changed value.
        /// </summary>
        internal async Task SetParcelOtherCleanTimeAsync(int localId, ulong regionHandle, int otherCleanTime, CancellationToken token)
        {
            var parcel = await RequestParcelByIdAsync(localId, regionHandle, token).ConfigureAwait(false);
            if (CanReturnParcelObjects(parcel, ParcelReturnType.List) == false)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }

            if (parcel.OtherCleanTime == otherCleanTime)
            {
                return;
            }

            var login = _login!;
            await SendRawToRegionAsync(
                regionHandle,
                MessageId.ParcelSetOtherCleanTime,
                SimMessages.ParcelSetOtherCleanTime(login.Agent, login.Session, localId, otherCleanTime),
                reliable: true,
                zeroCode: true,
                token).ConfigureAwait(false);
        }

        /// <summary>
        /// ParcelRelease (llviewerparcelmgr.cpp:1099-1135): the Abandon Land button is enabled by
        /// isParcelOwnedByAgent(GP_LAND_RELEASE) (llpanelland.cpp:161-171); the whole parcel's local id is
        /// required, matching startReleaseLand's whole-parcel-selected rule. The estate-manager and god
        /// branches have no headless equivalent.
        /// </summary>
        internal async Task ReleaseParcelAsync(int localId, ulong regionHandle, CancellationToken token)
        {
            var parcel = await RequestParcelByIdAsync(localId, regionHandle, token).ConfigureAwait(false);
            if (IsParcelOwnedByAgent(parcel, GroupPowerLandRelease) == false)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }

            var login = _login!;
            await SendRawToRegionAsync(
                regionHandle,
                MessageId.ParcelRelease,
                SimMessages.ParcelRelease(login.Agent, login.Session, localId),
                reliable: true,
                zeroCode: false,
                token).ConfigureAwait(false);
        }

        /// <summary>
        /// ParcelDeedToGroup (llviewerparcelmgr.cpp:1268-1298): the Deed button requires the parcel's
        /// PF_ALLOW_DEED_TO_GROUP flag, a non-null parcel group, no existing group ownership and
        /// GP_LAND_DEED in that group (llfloaterland.cpp:740-755). The group is the parcel's own group,
        /// exactly as deedAlertCB reads it. The estate-manager and god branches are not reproduced.
        /// </summary>
        internal async Task DeedParcelToGroupAsync(int localId, ulong regionHandle, CancellationToken token)
        {
            var parcel = await RequestParcelByIdAsync(localId, regionHandle, token).ConfigureAwait(false);
            if (parcel.AllowsDeedToGroup == false
                || parcel.GroupId == Guid.Empty
                || parcel.IsGroupOwned == true
                || HasGroupPower(parcel.GroupId, GroupPowerLandDeed) == false)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }

            var login = _login!;
            await SendRawToRegionAsync(
                regionHandle,
                MessageId.ParcelDeedToGroup,
                SimMessages.ParcelDeedToGroup(login.Agent, login.Session, parcel.GroupId, localId),
                reliable: true,
                zeroCode: false,
                token).ConfigureAwait(false);
        }

        /// <summary>The active or neighbour handshake fields the estate-manager land gates read.</summary>
        private (Guid SimOwner, bool IsEstateManager, ulong Flags)? RegionEstateState(ulong regionHandle)
        {
            if (regionHandle == 0 || regionHandle == _login?.RegionHandle)
            {
                return _regionHandshake is { } handshake
                    ? (handshake.SimOwner, handshake.IsEstateManager, handshake.RegionFlagsExtended ?? handshake.RegionFlags)
                    : null;
            }

            return _neighbors.TryGetValue(regionHandle, out var link) && link.HandshakeReceived
                ? (link.SimOwner, link.IsEstateManager, link.RegionFlags)
                : null;
        }

        /// <summary>
        /// ParcelDivide (llviewerparcelmgr.cpp:2414-2466): the Subdivide button enables on
        /// isParcelOwnedByAgent(GP_LAND_DIVIDE_JOIN) for mainland parcels with REGION_FLAGS_ALLOW_PARCEL_CHANGES,
        /// or for estate managers when the parcel is the region owner's or the agent also has the power
        /// (llpanelland.cpp:161-186). The selection request must resolve to one parcel and marks the rectangle
        /// as a partial selection, matching startDivideLand's whole-parcel refusal.
        /// </summary>
        internal async Task DivideParcelAsync(ulong regionHandle, float west, float south, float east, float north, CancellationToken token)
        {
            var parcel = await RequestParcelAsync(regionHandle, west, south, east, north, SelectedParcelSequenceId, snapSelection: false, token).ConfigureAwait(false);
            if (parcel.RequestResult == 1)
            {
                throw new ParcelException("ParcelDivideRequiresSingleParcel");
            }

            var estate = RegionEstateState(regionHandle);
            var ownerDivide = IsParcelOwnedByAgent(parcel, GroupPowerLandDivideJoin);
            var managerDivide = estate is { } region
                && (region.IsEstateManager || _login?.Agent == region.SimOwner)
                && (parcel.OwnerId == region.SimOwner || ownerDivide);
            var allowChanges = estate is { } state && (state.Flags & RegionFlagAllowParcelChanges) != 0;
            if ((allowChanges ? ownerDivide || managerDivide : managerDivide) == false)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }

            var login = _login!;
            await SendRawToRegionAsync(
                regionHandle,
                MessageId.ParcelDivide,
                SimMessages.ParcelDivide(login.Agent, login.Session, west, south, east, north),
                reliable: true,
                zeroCode: false,
                token).ConfigureAwait(false);
        }

        /// <summary>
        /// ParcelJoin (llviewerparcelmgr.cpp:2471-2529): the Join button needs a selection larger than
        /// PARCEL_UNIT_AREA (16 m²) and startJoinLand needs a multiple-parcel selection; the owner requirement
        /// is enforced by the simulator and the viewer's button does not pre-check it.
        /// </summary>
        internal async Task JoinParcelsAsync(ulong regionHandle, float west, float south, float east, float north, CancellationToken token)
        {
            var parcel = await RequestParcelAsync(regionHandle, west, south, east, north, SelectedParcelSequenceId, snapSelection: false, token).ConfigureAwait(false);
            if (parcel.RequestResult != 1)
            {
                throw new ParcelException("ParcelJoinRequiresMultipleOwners");
            }

            var login = _login!;
            await SendRawToRegionAsync(
                regionHandle,
                MessageId.ParcelJoin,
                SimMessages.ParcelJoin(login.Agent, login.Session, west, south, east, north),
                reliable: true,
                zeroCode: false,
                token).ConfigureAwait(false);
        }

        /// <summary>
        /// The personal Buy Land button or the group button's canAgentBuyParcel gate
        /// (llpanelland.cpp:146-161; llviewerparcelmgr.cpp:2342-2401): the parcel must be for sale, not
        /// already owned by the buyer, authorized to this agent or open, and a group purchase also needs
        /// GP_LAND_DEED in the active group.
        /// </summary>
        private bool CanBuyParcel(SimParcelProperties parcel, bool forGroup)
        {
            var login = _login!;
            var isForSale = parcel.ForSale && (parcel.SalePrice > 0 || parcel.AuthBuyerId != Guid.Empty);
            if (isForSale == false)
            {
                return false;
            }

            if (forGroup == false)
            {
                return parcel.OwnerId != login.Agent
                    && (parcel.AuthBuyerId == Guid.Empty || login.Agent == parcel.AuthBuyerId);
            }

            var activeGroup = _activeGroup?.GroupId ?? Guid.Empty;
            var isEmpowered = HasGroupPower(activeGroup, GroupPowerLandDeed);
            var isOwner = parcel.OwnerId == activeGroup;
            var isAuthorized = parcel.AuthBuyerId == Guid.Empty
                || login.Agent == parcel.AuthBuyerId
                || (HasGroupPower(parcel.AuthBuyerId, GroupPowerLandDeed)
                    && HasGroupPower(parcel.AuthBuyerId, GroupPowerLandSetSaleInfo));
            return isOwner == false && isAuthorized && isEmpowered;
        }

        /// <summary>
        /// ParcelClaim (llviewerparcelmgr.cpp:1227-1258; llfloaterbuyland.cpp:382): claiming is the public-land
        /// branch of the buy floater. The Buy Land button needs a public, non-multiple selection, and a group
        /// claim needs GP_LAND_DEED in the active group (llfloaterbuyland.cpp:213-217). The rectangle is the
        /// selection the claim covers; the simulator charges the claim price.
        /// </summary>
        internal async Task ClaimParcelAsync(ulong regionHandle, float west, float south, float east, float north, bool forGroup, CancellationToken token)
        {
            var parcel = await RequestParcelAsync(regionHandle, west, south, east, north, SelectedParcelSequenceId, snapSelection: false, token).ConfigureAwait(false);
            if (parcel.OwnerId != Guid.Empty || parcel.RequestResult == 1)
            {
                throw new ParcelException("ParcelClaimRequiresPublicLand");
            }

            var activeGroup = _activeGroup?.GroupId ?? Guid.Empty;
            if (forGroup && HasGroupPower(activeGroup, GroupPowerLandDeed) == false)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }

            var login = _login!;
            await SendRawToRegionAsync(
                regionHandle,
                MessageId.ParcelClaim,
                SimMessages.ParcelClaim(login.Agent, login.Session, activeGroup, forGroup, west, south, east, north),
                reliable: true,
                zeroCode: true,
                token).ConfigureAwait(false);
        }

        /// <summary>
        /// ParcelBuy (llviewerparcelmgr.cpp:1227-1258): the private-sale branch of the buy floater, sending
        /// the parcel's sale price and area with the active group and the remove-contribution choice. The
        /// simulator charges the price, so this is offline-only in the audit.
        /// </summary>
        internal async Task BuyParcelAsync(int localId, ulong regionHandle, bool forGroup, bool removeContribution, CancellationToken token)
        {
            var parcel = await RequestParcelByIdAsync(localId, regionHandle, token).ConfigureAwait(false);
            if (CanBuyParcel(parcel, forGroup) == false)
            {
                throw new ParcelException("ParcelPurchaseNotAllowed");
            }

            var login = _login!;
            var activeGroup = _activeGroup?.GroupId ?? Guid.Empty;
            await SendRawToRegionAsync(
                regionHandle,
                MessageId.ParcelBuy,
                SimMessages.ParcelBuy(login.Agent, login.Session, activeGroup, forGroup, removeContribution, localId, parcel.SalePrice, parcel.Area),
                reliable: true,
                zeroCode: true,
                token).ConfigureAwait(false);
        }

        /// <summary>
        /// ParcelBuyPass (llviewerparcelmgr.cpp:2609-2625): the Buy Pass button requires a parcel the agent does
        /// not own, with PF_USE_PASS_LIST, that the last collision reply did not mark banned
        /// (llfloaterland.cpp:856-857; isCollisionBanned). The simulator charges the pass price, so this is
        /// offline-only in the audit.
        /// </summary>
        internal async Task BuyParcelPassAsync(int localId, ulong regionHandle, CancellationToken token)
        {
            var parcel = await RequestParcelByIdAsync(localId, regionHandle, token).ConfigureAwait(false);
            if (parcel.OwnerId == _login?.Agent || parcel.UsesPassList == false || _collisionBanned)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }

            var login = _login!;
            await SendRawToRegionAsync(
                regionHandle,
                MessageId.ParcelBuyPass,
                SimMessages.ParcelBuyPass(login.Agent, login.Session, localId),
                reliable: true,
                zeroCode: false,
                token).ConfigureAwait(false);
        }

        /// <summary>
        /// ParcelReclaim (llviewerparcelmgr.cpp:2576-2596): only the region owner may reclaim, and only a
        /// non-public parcel owned by someone else; the viewer's god branch has no headless equivalent.
        /// </summary>
        internal async Task ReclaimParcelAsync(int localId, ulong regionHandle, CancellationToken token)
        {
            var parcel = await RequestParcelByIdAsync(localId, regionHandle, token).ConfigureAwait(false);
            var estate = RegionEstateState(regionHandle);
            if (estate is not { } region
                || region.SimOwner != _login?.Agent
                || parcel.OwnerId == Guid.Empty
                || parcel.OwnerId == _login?.Agent)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }

            var login = _login!;
            await SendRawToRegionAsync(
                regionHandle,
                MessageId.ParcelReclaim,
                SimMessages.ParcelReclaim(login.Agent, login.Session, localId),
                reliable: true,
                zeroCode: false,
                token).ConfigureAwait(false);
        }

        /// <summary>The deprecated ModifyBlock.BrushSize index from lltoolbrush.cpp:97-112.</summary>
        private static byte ParcelBrushIndex(float brushSize)
        {
            ReadOnlySpan<float> sizes = [1f, 2f, 4f];
            byte index = 0;
            for (var candidate = 0; candidate < sizes.Length; candidate++)
            {
                if (brushSize > sizes[candidate])
                {
                    index = (byte)candidate;
                }
            }

            return index;
        }

        /// <summary>
        /// ModifyLand (lltoolbrush.cpp:114-348): the viewer checks canTerraformRegion (estate manager or a
        /// region without REGION_FLAGS_BLOCK_TERRAFORM) and canTerraformParcel (estate manager, region owner's
        /// parcel, GP_LAND_ALLOW_EDIT_LAND, or PF_ALLOW_TERRAFORM) before a stroke. The hover path probes the
        /// 4 m cell under the point; a selection probes its rectangle. The packet is sent unreliably.
        /// </summary>
        internal async Task ModifyLandAsync(
            ulong regionHandle,
            ParcelTerrainAction action,
            float brushSize,
            float seconds,
            float height,
            float west,
            float south,
            float east,
            float north,
            int parcelLocalId,
            CancellationToken token)
        {
            var estate = RegionEstateState(regionHandle);
            if (estate is not { } region)
            {
                throw new ParcelException("ParcelRegionUnavailable");
            }

            var canManage = region.IsEstateManager || _login?.Agent == region.SimOwner;
            if ((region.Flags & RegionFlagBlockTerraform) != 0 && canManage == false)
            {
                throw new ParcelException("ParcelTerraformBlocked");
            }

            var pointMode = west == east || south == north;
            var probeWest = pointMode ? Math.Clamp(MathF.Floor(west / 4) * 4, 0, 252) : west;
            var probeSouth = pointMode ? Math.Clamp(MathF.Floor(south / 4) * 4, 0, 252) : south;
            var probeEast = pointMode ? probeWest + 4 : east;
            var probeNorth = pointMode ? probeSouth + 4 : north;
            var parcel = await RequestParcelAsync(regionHandle, probeWest, probeSouth, probeEast, probeNorth, SelectedParcelSequenceId, snapSelection: false, token).ConfigureAwait(false);

            var allowed = canManage
                || parcel.OwnerId == region.SimOwner
                || IsParcelOwnedByAgent(parcel, GroupPowerLandAllowEditLand)
                || parcel.AllowsTerraform;
            if (allowed == false)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }

            var login = _login!;
            await SendRawToRegionAsync(
                regionHandle,
                MessageId.ModifyLand,
                SimMessages.ModifyLand(login.Agent, login.Session, (byte)action, ParcelBrushIndex(brushSize), seconds, height, parcelLocalId, west, south, east, north, brushSize),
                reliable: false,
                zeroCode: true,
                token).ConfigureAwait(false);
        }

        /// <summary>UndoLand (lltoolbrush.cpp:641-654): the AgentData-only unencoded packet, sent unreliably.</summary>
        internal Task UndoLandAsync(ulong regionHandle, CancellationToken token)
        {
            var login = _login ?? throw new InvalidOperationException("Undo land requires a ready session.");
            return SendRawToRegionAsync(regionHandle, MessageId.UndoLand, SimMessages.UndoLand(login.Agent, login.Session), reliable: false, zeroCode: false, token);
        }

        /// <summary>
        /// ParcelPropertiesUpdate (llviewerparcelmgr.cpp:1350-1390; LLParcel::packMessage): posts the LLSD body
        /// to the ParcelPropertiesUpdate capability when granted, otherwise sends the UDP message. Estate managers
        /// and region owners bypass the local checks; a direct parcel owner may edit everything the viewer exposes
        /// to an owner (sale changes still require a resale-enabled region and no auction); any other agent gets the
        /// viewer's per-field About Land power matrix, diffed against the freshly fetched parcel, so group members
        /// with narrower powers are no longer over-gated. The simulator still enforces the real permissions.
        /// </summary>
        internal async Task UpdateParcelPropertiesAsync(SimParcelProperties parcel, ulong regionHandle, CancellationToken token)
        {
            var login = _login ?? throw new InvalidOperationException("Updating a parcel requires a ready session.");
            var current = await RequestParcelByIdAsync(parcel.LocalId, regionHandle, token).ConfigureAwait(false);
            var estate = RegionEstateState(regionHandle);
            var canManage = estate is { } region
                && (region.IsEstateManager || login.Agent == region.SimOwner);
            if (canManage == false)
            {
                if (current.OwnerId == login.Agent)
                {
                    if (ParcelSaleChanged(current, parcel) == true)
                    {
                        RequireParcelSaleAllowed(current, regionHandle);
                    }
                }
                else
                {
                    RequireParcelUpdatePowers(current, parcel, regionHandle);
                }
            }

            if (_capabilities?.Contains("ParcelPropertiesUpdate") == true)
            {
                var bytes = Encoding.UTF8.GetBytes(LlsdXml.Write(ParcelPropertiesUpdateLlsd(parcel)));
                var response = await SendCapabilityAsync("ParcelPropertiesUpdate", HttpMethod.Post, token, bytes, LlsdXml.MediaType, null).ConfigureAwait(false);
                if (response.Status is < 200 or >= 300)
                {
                    throw new ParcelException("ParcelPropertiesUpdateRejected");
                }

                return;
            }

            await SendRawToRegionAsync(
                regionHandle,
                MessageId.ParcelPropertiesUpdate,
                SimMessages.ParcelPropertiesUpdate(login.Agent, login.Session, parcel),
                reliable: true,
                zeroCode: true,
                token).ConfigureAwait(false);
        }

        /// <summary>
        /// The About Land field groups a non-owner may change, each with the group power the viewer's panel checks.
        /// A changed field group without that power is refused locally; unchanged fields are not gated.
        /// </summary>
        private void RequireParcelUpdatePowers(SimParcelProperties current, SimParcelProperties requested, ulong regionHandle)
        {
            // A non-owner still needs at least one About Land power: the viewer only reaches the send path from a
            // panel whose controls are enabled by one of these powers (llfloaterland.cpp:726,2051,2094,2100,2669).
            var hasAnyPower = IsParcelModifiableByAgent(current, GroupPowerLandChangeIdentity)
                || IsParcelModifiableByAgent(current, GroupPowerLandOptions)
                || IsParcelModifiableByAgent(current, GroupPowerLandFindPlaces)
                || IsParcelModifiableByAgent(current, GroupPowerLandChangeMedia)
                || IsParcelModifiableByAgent(current, GroupPowerLandSetLandingPoint)
                || IsParcelModifiableByAgent(current, GroupPowerLandSetSaleInfo)
                || IsParcelModifiableByAgent(current, GroupPowerLandManageAllowed)
                || IsParcelModifiableByAgent(current, GroupPowerLandManagePasses);
            if (hasAnyPower == false)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }

            if (ParcelOwnerOnlyChanged(current, requested) == true)
            {
                // The Set Group button and the deed flags are owner-only in llfloaterland.cpp:740-750,1058-1095.
                throw new ParcelException("ParcelPermissionRequired");
            }

            if (ParcelIdentityChanged(current, requested) == true)
            {
                RequireParcelModifiable(current, GroupPowerLandChangeIdentity);
            }

            if (ParcelOptionsChanged(current, requested) == true)
            {
                RequireParcelModifiable(current, GroupPowerLandOptions);
            }

            if (ParcelFindPlacesChanged(current, requested) == true)
            {
                RequireParcelModifiable(current, GroupPowerLandFindPlaces);
            }

            if (ParcelMediaChanged(current, requested) == true)
            {
                RequireParcelModifiable(current, GroupPowerLandChangeMedia);
            }

            if (ParcelLandingChanged(current, requested) == true)
            {
                RequireParcelModifiable(current, GroupPowerLandSetLandingPoint);
            }

            if (ParcelSaleChanged(current, requested) == true)
            {
                RequireParcelSaleAllowed(current, regionHandle);
                RequireParcelModifiable(current, GroupPowerLandSetSaleInfo);
            }

            if (ParcelAccessChanged(current, requested) == true)
            {
                RequireParcelAccessOverride(current);
                RequireParcelModifiable(current, GroupPowerLandManageAllowed);
            }

            if (ParcelPassChanged(current, requested) == true)
            {
                RequireParcelAccessOverride(current);
                if (IsParcelModifiableByAgent(current, GroupPowerLandManageAllowed) == false
                    && IsParcelModifiableByAgent(current, GroupPowerLandManagePasses) == false)
                {
                    throw new ParcelException("ParcelPermissionRequired");
                }
            }
        }

        private void RequireParcelModifiable(SimParcelProperties parcel, ulong power)
        {
            if (IsParcelModifiableByAgent(parcel, power) == false)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }
        }

        /// <summary>
        /// The estate owner can disable parcel access management, which disables the whole access/pass panel
        /// (llfloaterland.cpp:2668-2674). An absent override defaults to true in the parser.
        /// </summary>
        private static void RequireParcelAccessOverride(SimParcelProperties current)
        {
            if (current.AllowAccessOverride == false)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }
        }

        /// <summary>
        /// The viewer's For Sale controls require no active auction and a region that permits land resale
        /// (llfloaterland.cpp:640-656).
        /// </summary>
        private void RequireParcelSaleAllowed(SimParcelProperties current, ulong regionHandle)
        {
            var estate = RegionEstateState(regionHandle);
            if (current.AuctionId != 0
                || estate is not { } region
                || (region.Flags & RegionFlagBlockLandResell) != 0)
            {
                throw new ParcelException("ParcelPermissionRequired");
            }
        }

        private static bool ParcelOwnerOnlyChanged(SimParcelProperties current, SimParcelProperties requested)
        {
            return (requested.ParcelFlags & ParcelFlagOwnerOnly) != (current.ParcelFlags & ParcelFlagOwnerOnly)
                || requested.GroupId != current.GroupId;
        }

        private static bool ParcelIdentityChanged(SimParcelProperties current, SimParcelProperties requested)
        {
            return (requested.ParcelFlags & ParcelFlagIdentity) != (current.ParcelFlags & ParcelFlagIdentity)
                || string.Equals(requested.Name, current.Name, StringComparison.Ordinal) == false
                || string.Equals(requested.Description, current.Description, StringComparison.Ordinal) == false
                || requested.SnapshotId != current.SnapshotId;
        }

        private static bool ParcelOptionsChanged(SimParcelProperties current, SimParcelProperties requested)
        {
            return (requested.ParcelFlags & ParcelFlagOptions) != (current.ParcelFlags & ParcelFlagOptions)
                || requested.SeeAvs != current.SeeAvs
                || requested.AllowAnyAvSounds != current.AllowAnyAvSounds
                || requested.AllowGroupAvSounds != current.AllowGroupAvSounds;
        }

        private static bool ParcelFindPlacesChanged(SimParcelProperties current, SimParcelProperties requested)
        {
            return (requested.ParcelFlags & ParcelFlagFindPlaces) != (current.ParcelFlags & ParcelFlagFindPlaces)
                || requested.Category != current.Category;
        }

        private static bool ParcelMediaChanged(SimParcelProperties current, SimParcelProperties requested)
        {
            return (requested.ParcelFlags & ParcelFlagMedia) != (current.ParcelFlags & ParcelFlagMedia)
                || string.Equals(requested.MusicUrl, current.MusicUrl, StringComparison.Ordinal) == false
                || string.Equals(requested.MediaUrl, current.MediaUrl, StringComparison.Ordinal) == false
                || requested.MediaId != current.MediaId
                || string.Equals(requested.MediaDescription, current.MediaDescription, StringComparison.Ordinal) == false
                || string.Equals(requested.MediaType, current.MediaType, StringComparison.Ordinal) == false
                || requested.MediaWidth != current.MediaWidth
                || requested.MediaHeight != current.MediaHeight
                || requested.MediaAutoScale != current.MediaAutoScale
                || requested.MediaLoop != current.MediaLoop
                || string.Equals(requested.MediaCurrentUrl ?? string.Empty, current.MediaCurrentUrl ?? string.Empty, StringComparison.Ordinal) == false
                || requested.MediaAllowNavigate != current.MediaAllowNavigate
                || requested.MediaPreventCameraZoom != current.MediaPreventCameraZoom
                || requested.MediaUrlTimeout != current.MediaUrlTimeout;
        }

        private static bool ParcelLandingChanged(SimParcelProperties current, SimParcelProperties requested)
        {
            return requested.LandingType != current.LandingType
                || requested.UserLocation != current.UserLocation
                || requested.UserLookAt != current.UserLookAt;
        }

        private static bool ParcelSaleChanged(SimParcelProperties current, SimParcelProperties requested)
        {
            return (requested.ParcelFlags & ParcelFlagSale) != (current.ParcelFlags & ParcelFlagSale)
                || requested.SalePrice != current.SalePrice
                || requested.AuthBuyerId != current.AuthBuyerId;
        }

        private static bool ParcelAccessChanged(SimParcelProperties current, SimParcelProperties requested)
        {
            return (requested.ParcelFlags & ParcelFlagAccess) != (current.ParcelFlags & ParcelFlagAccess);
        }

        private static bool ParcelPassChanged(SimParcelProperties current, SimParcelProperties requested)
        {
            return requested.PassPrice != current.PassPrice || requested.PassHours != current.PassHours;
        }

        private static LlsdXml.Map ParcelPropertiesUpdateLlsd(SimParcelProperties parcel)
        {
            static LlsdXml.Value U32Binary(uint value)
            {
                return new LlsdXml.Scalar<ReadOnlyMemory<byte>>(new ReadOnlyMemory<byte>([
                    (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]));
            }

            static LlsdXml.Value VectorValue(Vector3 value)
            {
                return new LlsdXml.Array([
                    new LlsdXml.Scalar<double>(value.X),
                    new LlsdXml.Scalar<double>(value.Y),
                    new LlsdXml.Scalar<double>(value.Z)]);
            }

            return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["flags"] = U32Binary(1),
                ["local_id"] = new LlsdXml.Scalar<int>(parcel.LocalId),
                ["parcel_flags"] = U32Binary(parcel.ParcelFlags),
                ["sale_price"] = new LlsdXml.Scalar<int>(parcel.SalePrice),
                ["name"] = new LlsdXml.Scalar<string>(parcel.Name),
                ["description"] = new LlsdXml.Scalar<string>(parcel.Description),
                ["music_url"] = new LlsdXml.Scalar<string>(parcel.MusicUrl),
                ["media_url"] = new LlsdXml.Scalar<string>(parcel.MediaUrl),
                ["media_desc"] = new LlsdXml.Scalar<string>(parcel.MediaDescription),
                ["media_type"] = new LlsdXml.Scalar<string>(parcel.MediaType),
                ["media_width"] = new LlsdXml.Scalar<int>(parcel.MediaWidth),
                ["media_height"] = new LlsdXml.Scalar<int>(parcel.MediaHeight),
                ["auto_scale"] = new LlsdXml.Scalar<int>(parcel.MediaAutoScale),
                ["media_loop"] = new LlsdXml.Scalar<int>(parcel.MediaLoop),
                ["media_current_url"] = new LlsdXml.Scalar<string>(parcel.MediaCurrentUrl ?? string.Empty),
                ["obscure_media"] = new LlsdXml.Scalar<bool>(false),
                ["obscure_music"] = new LlsdXml.Scalar<bool>(false),
                ["media_id"] = new LlsdXml.Scalar<Guid>(parcel.MediaId),
                ["media_allow_navigate"] = new LlsdXml.Scalar<bool>(parcel.MediaAllowNavigate ?? true),
                ["media_prevent_camera_zoom"] = new LlsdXml.Scalar<bool>(parcel.MediaPreventCameraZoom ?? false),
                ["media_url_timeout"] = new LlsdXml.Scalar<double>(parcel.MediaUrlTimeout ?? 0f),
                ["group_id"] = new LlsdXml.Scalar<Guid>(parcel.GroupId),
                ["pass_price"] = new LlsdXml.Scalar<int>(parcel.PassPrice),
                ["pass_hours"] = new LlsdXml.Scalar<double>(parcel.PassHours),
                ["category"] = new LlsdXml.Scalar<int>(parcel.Category),
                ["auth_buyer_id"] = new LlsdXml.Scalar<Guid>(parcel.AuthBuyerId),
                ["snapshot_id"] = new LlsdXml.Scalar<Guid>(parcel.SnapshotId),
                ["user_location"] = VectorValue(parcel.UserLocation),
                ["user_look_at"] = VectorValue(parcel.UserLookAt),
                ["landing_type"] = new LlsdXml.Scalar<int>(parcel.LandingType),
                ["see_avs"] = new LlsdXml.Scalar<bool>(parcel.SeeAvs ?? true),
                ["group_av_sounds"] = new LlsdXml.Scalar<bool>(parcel.AllowGroupAvSounds ?? true),
                ["any_av_sounds"] = new LlsdXml.Scalar<bool>(parcel.AllowAnyAvSounds ?? true),
                ["obscure_moap"] = new LlsdXml.Scalar<bool>(parcel.ObscureMoap),
            });
        }
    }
}
