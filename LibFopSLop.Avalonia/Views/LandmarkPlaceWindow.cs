using Avalonia.Controls;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The place profile a landmark opens (About Landmark, llinventorybridge.cpp:6491-6500; an embedded notecard landmark,
    /// LLEmbeddedLandmarkCopied, llviewertexteditor.cpp:60-120): the landmark's parcel through RemoteParcelRequest and
    /// ParcelInfoRequest, shown with its snapshot.
    /// </summary>
    public static class LandmarkPlaceWindow
    {
        public static async Task ShowAsync(MainViewModel owner, Window parent, string name, Guid itemId, Func<Task<LandmarkTarget>> resolve)
        {
            if (owner.Client is not { } client)
            {
                return;
            }

            var viewer = new ImageViewerWindow($"Place — {name}", string.Empty, $"Landmark: {name}", itemId: itemId)
            {
                OpenResidentProfile = owner.RequestResidentProfile,
                BuildResidentMenu = (id, residentName) => ResidentMenu.Build(owner, parent, id, residentName),
            };
            LandmarkTarget? target = null;
            PickPlace? pick = null;
            viewer.Show(parent);
            await viewer.LoadAsync(async () =>
            {
                Guid parcelId;
                LibFopSLop.Protocol.Wire.ParcelInfo info;
                var stage = "landmark";
                try
                {
                    target = await resolve().ConfigureAwait(true);
                    stage = "parcel";
                    parcelId = await client.Parcels
                        .GetRemoteParcelIdAsync(target.RegionId, target.RegionHandle, new System.Numerics.Vector3(target.LocalX, target.LocalY, target.LocalZ), owner.SessionToken)
                        .ConfigureAwait(true);
                    stage = "parcelInfo";
                    info = await client.Parcels.RequestParcelInfoAsync(parcelId, owner.SessionToken).ConfigureAwait(true);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    DiagnosticsHub.Record("inventory-item-action", "Landmark place failed.", new { action = "about", itemId, stage, region = target?.CoordinatesText, regionId = target?.RegionId, regionHandle = target?.RegionHandle, error = ErrorText.Describe(exception), type = exception.GetType().Name, exception.Message });
                    throw;
                }

                pick = PickPlace.From(target, info.Name, info.Description, info.SnapshotId, parcelId);
                var ownerName = info.OwnerId == Guid.Empty
                    ? "Unknown"
                    : (await owner.ResolveResidentNamesAsync([info.OwnerId], owner.SessionToken).ConfigureAwait(true)).GetValueOrDefault(info.OwnerId) ?? info.OwnerId.ToString("D");
                var metadata = string.Join(Environment.NewLine,
                    $"Parcel: {info.Name}",
                    $"Region: {info.SimName} ({target.CoordinatesText})",
                    $"Owner: {ownerName}",
                    $"Area: {info.ActualArea:N0} square meters",
                    $"Traffic: {info.Dwell:N0}",
                    $"SLurl: {InventoryViewModel.LandmarkSlurl(target)}");
                DiagnosticsHub.Record("inventory-item-action", "Landmark place shown.", new { action = "about", itemId, parcelId, info.Name, info.SimName, info.SnapshotId });
                var snapshot = info.SnapshotId == Guid.Empty
                    ? null
                    : await owner.Textures.GetTextureAsync(client, info.SnapshotId, owner.SessionToken, maximumDimension: 0).ConfigureAwait(true);
                return new ImageViewerLoadResult(snapshot, info.SnapshotId, HasPicture: info.SnapshotId != Guid.Empty, Metadata: info.Description.Length > 0 ? info.Description + Environment.NewLine + Environment.NewLine + metadata : metadata);
            });

            if (target is not null)
            {
                RemotePlaceWindow.AddPlaceActions(owner, viewer, target, pick);
            }
        }
    }
}
