using System.Globalization;
using System.Numerics;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// "Create landmark here" (<c>LLLandmarkActions::createLandmarkHere</c>, lllandmarkactions.cpp:305-341): an
    /// AT_LANDMARK / IT_LANDMARK item with a full next-owner mask in the Landmarks folder, named with
    /// <c>LOCATION_FORMAT_LANDMARK</c> and described with <c>LOCATION_FORMAT_FULL</c> (llagentui.cpp). The official
    /// floater creates the item on open and then lets the user edit it; here the item is created directly and is
    /// edited from inventory like any other item.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const byte LandmarkAssetType = 3;
        private const byte LandmarkInventoryType = 3;
        private const sbyte LandmarkFolderType = 3;
        private const uint PermissionAll = 0x7FFFFFFF;
        private bool _landmarkCreateInFlight;

        /// <summary>LOCATION_FORMAT_LANDMARK: the parcel name, or the region name when the parcel has none (100 characters at most).</summary>
        public static string LandmarkLocationName(string? parcelName, string regionName)
        {
            var name = string.IsNullOrEmpty(parcelName) ? regionName : parcelName;
            return name.Length > 100 ? name[..100] : name;
        }

        /// <summary>
        /// LOCATION_FORMAT_FULL: "Parcel, Region (x, y, z) - Access" with the agent position rounded to whole metres,
        /// then down to even metres above walking speed and to multiples of 4 above flying speed.
        /// </summary>
        public static string LandmarkLocationDescription(string? parcelName, string regionName, Vector3 position, Vector3 velocity, byte simAccess)
        {
            var x = (int)(position.X + 0.5f);
            var y = (int)(position.Y + 0.5f);
            var z = (int)(position.Z + 0.5f);
            var speedSquared = velocity.LengthSquared();
            if (speedSquared > 6f * 6f)
            {
                x -= x % 4;
                y -= y % 4;
            }
            else if (speedSquared > 1.5f * 1.5f)
            {
                x -= x % 2;
                y -= y % 2;
            }

            var access = SimAccessName(simAccess);
            var place = string.IsNullOrEmpty(parcelName) ? regionName : $"{parcelName}, {regionName}";
            return string.Create(CultureInfo.InvariantCulture, $"{place} ({x}, {y}, {z}){(access.Length == 0 ? string.Empty : " - " + access)}");
        }

        /// <summary>LLViewerRegion::accessToString (strings.xml SIM_ACCESS_*).</summary>
        public static string SimAccessName(byte simAccess) => simAccess switch
        {
            13 => "General",
            21 => "Moderate",
            42 => "Adult",
            254 => "Offline",
            _ => string.Empty,
        };

        /// <summary>
        /// Creates a landmark for the agent's current position, in the Landmarks folder unless another is given; returns
        /// the new item, or null when it could not be created.
        /// </summary>
        public async Task<LibFopSLop.Client.InventoryItem?> CreateLandmarkHereAsync(Guid? targetFolderId = null)
        {
            // A landmark would name the place (LLViewerMenu World.EnableCreateLandmark under @showloc)
            if (RlvPermits(RlvViewerFeature.LocationDetails) == false)
            {
                return null;
            }

            if (_landmarkCreateInFlight || _session.Client is not { } client || client.Avatar.Location is not { } location)
            {
                return null;
            }

            var folderId = targetFolderId ?? client.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == LandmarkFolderType)?.Id;
            if (folderId is not { } landmarks)
            {
                StatusDetail = "Landmark not created: the Landmarks folder is not loaded yet.";
                return null;
            }

            var parcelName = CurrentParcel?.Name;
            var region = client.Regions.Current;
            var regionName = region?.Name ?? RegionName;
            var velocity = client.Avatar.Motion?.Velocity ?? Vector3.Zero;
            var name = LandmarkLocationName(parcelName, regionName);
            var description = LandmarkLocationDescription(parcelName, regionName, location.Position, velocity, region?.SimAccess ?? 0);
            _landmarkCreateInFlight = true;
            try
            {
                var item = await client.Inventory.CreateItemAsync(
                    landmarks, name, description, LandmarkAssetType, LandmarkInventoryType,
                    nextOwnerMask: PermissionAll, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                StatusDetail = $"Landmark created: {item.Name}";
                DiagnosticsHub.Record("landmark", "Landmark created.", new
                {
                    itemId = item.Id,
                    item.Name,
                    description,
                    folderId = landmarks,
                });
                return item;
            }
            catch (Exception error) when (error is not OperationCanceledException || _sessionLifetime.IsCancellationRequested == false)
            {
                StatusDetail = $"Landmark not created: {ErrorText.Describe(error)}";
                DiagnosticsHub.Record("landmark", "Landmark creation failed.", new { error = error.GetType().Name, error.Message });
                return null;
            }
            finally
            {
                _landmarkCreateInFlight = false;
            }
        }
    }
}
