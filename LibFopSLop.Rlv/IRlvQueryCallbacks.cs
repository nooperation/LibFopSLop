using System;
using System.Threading;
using System.Threading.Tasks;

namespace LibFopSLop.Rlv
{
    public interface IRlvQueryCallbacks
    {
        /// <summary>
        /// Checks if an object exists in the world
        /// </summary>
        /// <param name="objectId">Object ID to check</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>True if the object exists</returns>
        Task<bool> ObjectExistsAsync(Guid objectId, CancellationToken cancellationToken);

        /// <summary>
        /// Checks if the user is currently sitting
        /// </summary>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>True if sitting</returns>
        Task<bool> IsSittingAsync(CancellationToken cancellationToken);

        /// <summary>
        /// The avatar's position in global coordinates (metres from the grid origin). <c>@tpto</c> uses it to tell a
        /// local teleport (under 256 m on the ground plane, subject to <c>@tplocal</c> and <c>@sittp</c>) from a
        /// location teleport (subject to <c>@tploc</c>). Without it every <c>@tpto</c> counts as a location teleport.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>The position, when known</returns>
        Task<(bool Success, double X, double Y, double Z)> TryGetGlobalPositionAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult((false, 0.0, 0.0, 0.0));
        }

        /// <summary>
        /// A region's south-west corner in global coordinates, looked up by name. <c>@tpto:&lt;region&gt;/x/y/z</c> uses it
        /// to apply the local teleport rules to a destination under 256 m away, as it does for global coordinates.
        /// Without it a region destination always counts as a location teleport.
        /// </summary>
        /// <param name="regionName">The region name the script gave</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>The corner, when the region was found</returns>
        Task<(bool Success, double X, double Y)> TryGetRegionOriginAsync(string regionName, CancellationToken cancellationToken)
        {
            return Task.FromResult((false, 0.0, 0.0));
        }

        /// <summary>The avatar's hover offset in metres, for <c>@getheightoffset</c>.</summary>
        Task<(bool Success, double Offset)> TryGetHeightOffsetAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult((false, 0.0));
        }

        /// <summary>
        /// Gets environment info for a setting
        /// </summary>
        /// <param name="settingName">Setting name</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Success flag and environment info if successful</returns>
        Task<(bool Success, string EnvironmentSettingValue)> TryGetEnvironmentSettingValueAsync(string settingName, CancellationToken cancellationToken);

        /// <summary>
        /// Gets debug info for a setting
        /// </summary>
        /// <param name="settingName">Setting name</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Success flag and debug info if successful</returns>
        Task<(bool Success, string DebugSettingValue)> TryGetDebugSettingValueAsync(string settingName, CancellationToken cancellationToken);

        /// <summary>
        /// Gets the ID of the object the user is sitting on
        /// </summary>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Success flag and sit ID if successful</returns>
        Task<(bool Success, Guid SitId)> TryGetSitIdAsync(CancellationToken cancellationToken);

        /// <summary>
        /// Gets current camera settings
        /// </summary>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Success flag and camera settings if successful</returns>
        Task<(bool Success, CameraSettings? CameraSettings)> TryGetCameraSettingsAsync(CancellationToken cancellationToken);

        /// <summary>
        /// Gets the current user's active group name
        /// </summary>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Success flag and active group name if successful</returns>
        Task<(bool Success, string ActiveGroupName)> TryGetActiveGroupNameAsync(CancellationToken cancellationToken);

        /// <summary>
        /// Gets the complete RLV inventory map including shared folder structure, current outfit, and externally worn/attached items
        /// </summary>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Success flag and inventory map if successful</returns>
        Task<(bool Success, InventoryMap? InventoryMap)> TryGetInventoryMapAsync(CancellationToken cancellationToken);
    }
}
