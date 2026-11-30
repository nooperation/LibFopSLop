using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        // roles_constants.h: GP_LAND_MANAGE_BANNED and GP_LAND_ADMIN.
        private const ulong GroupPowerLandManageBanned = 1UL << 30;
        private const ulong GroupPowerLandAdmin = 1UL << 32;

        /// <summary>
        /// LLViewerParcelMgr::isParcelOwnedByAgent (llviewerparcelmgr.cpp:2638-2666): the agent owns the parcel
        /// directly, or the parcel's owner id is a group where the agent's cached membership holds the power.
        /// Public land is never owned; the viewer's god branch has no headless equivalent.
        /// </summary>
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

            return _groupMemberships.TryGetValue(parcel.OwnerId, out var membership)
                && (membership.GroupPowers & groupPower) != 0;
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
            return RequestParcelAsync(regionHandle, west, south, west + 4, south + 4, SelectedParcelSequenceId,
                snapSelection: true, token);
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
            await SendRawToRegionAsync(regionHandle, MessageId.FreezeUser,
                SimMessages.FreezeUser(login.Agent, login.Session, avatarId, unfreeze ? 1u : 0u),
                reliable: true, zeroCode: false, token).ConfigureAwait(false);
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
            await SendRawToRegionAsync(regionHandle, MessageId.EjectUser,
                SimMessages.EjectUser(login.Agent, login.Session, avatarId, ban ? 1u : 0u),
                reliable: true, zeroCode: false, token).ConfigureAwait(false);
        }
    }
}
