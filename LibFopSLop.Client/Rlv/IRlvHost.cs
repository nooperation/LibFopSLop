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

        /// <summary>Turns the avatar for <c>@setrot</c>; the angle is in radians, clockwise from north.</summary>
        Task<bool> SetRotationAsync(float angleRadians, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        Task<bool> SetCameraFieldOfViewAsync(float fieldOfViewRadians, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        /// <summary><c>@adjustheight:distance;factor;delta=force</c>, the legacy avatar height correction.</summary>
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
    }
}
