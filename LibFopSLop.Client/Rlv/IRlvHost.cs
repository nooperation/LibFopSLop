using System.Numerics;
using LibFopSLop.Rlv;

namespace LibFopSLop.Client
{
    /// <summary>
    /// The parts of RestrainedLove support only the application around the client can supply: its camera, its
    /// environment and debug settings, and its own way of moving the avatar. Every member has a default, so a host
    /// implements what it has. A method that returns false (or a property that returns null) falls back to what the
    /// client can do by itself, or to no action when the client has nothing to act on.
    /// </summary>
    public interface IRlvHost
    {
        /// <summary>Whether the avatar is sitting, when the host tracks it (ground sits included).</summary>
        bool? IsSitting => null;

        /// <summary>Camera limits and field of view for the <c>@getcam_*</c> queries, or null when unknown.</summary>
        CameraSettings? CameraSettings => null;

        /// <summary>
        /// Teleports for <c>@tpto</c>. <paramref name="position"/> is local to the region with this handle;
        /// <paramref name="lookAtRadians"/> is the optional heading from north.
        /// </summary>
        Task<bool> TeleportAsync(ulong regionHandle, Vector3 position, float? lookAtRadians, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        Task<bool> SitAsync(Guid objectId, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        Task<bool> StandAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        Task<bool> SitOnGroundAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        /// <summary>Starts or stops flying for <c>@fly[:true|false]=force</c>.</summary>
        Task<bool> SetFlyingAsync(bool flying, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        /// <summary>Turns the avatar for <c>@setrot</c>; the angle is in radians, clockwise from north.</summary>
        Task<bool> SetRotationAsync(float angleRadians, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        Task<bool> SetCameraFieldOfViewAsync(float fieldOfViewRadians, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        /// <summary>A force command changed the camera offsets in <c>Permissions.GetCameraRestrictions()</c>.</summary>
        void CameraOffsetsChanged()
        {
        }

        /// <summary>
        /// <c>@setcam_focus</c>: look at an object, an avatar's head or a region-local place. Without a distance it is the
        /// target's size; without a direction (from the focus to the camera) the present one stays.
        /// </summary>
        Task<bool> SetCameraFocusAsync(Guid? target, Vector3? position, float? distance, Vector3? direction, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        /// <summary><c>@setcam_mode</c>.</summary>
        Task<bool> SetCameraModeAsync(RlvCameraMode mode, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        /// <summary>
        /// <c>@adjustheight</c>: set the hover offset to <c>(distance - pelvis to foot) * factor + delta</c>, clamped to
        /// the hover range, when the region allows hover offsets. Without a host only a plain offset (factor 0) is set.
        /// </summary>
        Task<bool> AdjustHeightAsync(float distance, float factor, float delta, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        bool TryGetEnvironmentSetting(string name, out string value)
        {
            value = string.Empty;
            return false;
        }

        Task<bool> SetEnvironmentSettingAsync(string name, string value, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        bool TryGetDebugSetting(string name, out string value)
        {
            value = string.Empty;
            return false;
        }

        Task<bool> SetDebugSettingAsync(string name, string value, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        /// <summary>
        /// Called after the client changed the outfit for a force command, with the Current Outfit Folder as it now
        /// stands, so the host can refresh what it shows.
        /// </summary>
        void OutfitChanged(OutfitChangeResult result)
        {
        }

        /// <summary>
        /// A resident sent <c>@list</c> or <c>@except</c> by instant message: whether the user agrees to send them the
        /// restriction list (the reference's RLVaListRequested prompt). Without a host, or answering false, the
        /// sender is told no.
        /// </summary>
        Task<bool> ConfirmRestrictionListAsync(Guid requester, string requesterName, string command, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        /// <summary>
        /// A resident closed the conversation with <c>@stopim</c> because <c>@startim</c> forbids it: the host should
        /// close it and tell the user.
        /// </summary>
        void InstantMessageSessionEnded(Guid agentId)
        {
        }
    }
}
