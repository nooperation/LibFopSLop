using System.Globalization;
using System.Numerics;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The place profile a location link opens. A secondlife://Region/x/y/z or map address shows the "remote_place" panel
    /// because SLURLTeleportDirectly is off by default (LLURLDispatcherImpl::dispatchRegion and regionHandleCallback,
    /// llurldispatcher.cpp:202-283); secondlife:///app/parcel/id/about shows the same panel for a parcel id
    /// (LLParcelHandler, llpanelplaces.cpp:90-130). Both read the parcel through ParcelInfoRequest and offer Teleport and
    /// Show on Map, as the official panel does.
    /// </summary>
    public static class RemotePlaceWindow
    {
        public static async Task ShowLocationAsync(MainViewModel owner, Window parent, string regionName, Vector3 position)
        {
            if (owner.Client is not { } client)
            {
                return;
            }

            var label = string.Create(CultureInfo.InvariantCulture, $"{regionName} ({position.X:0}, {position.Y:0}, {position.Z:0})");
            LandmarkTarget? target = null;
            PickPlace? pick = null;
            var viewer = Create(owner, parent, label);
            viewer.Show(parent);
            await viewer.LoadAsync(async () =>
            {
                target = await owner.ResolveChatLinkLocationAsync(regionName, position, label).ConfigureAwait(true)
                    ?? throw new InvalidOperationException($"The region {regionName} was not found.");
                var parcelId = await client.Parcels
                    .GetRemoteParcelIdAsync(target.RegionId, target.RegionHandle, new Vector3(target.LocalX, target.LocalY, target.LocalZ), owner.SessionToken)
                    .ConfigureAwait(true);
                var info = await client.Parcels.RequestParcelInfoAsync(parcelId, owner.SessionToken).ConfigureAwait(true);
                DiagnosticsHub.Record("chat-link", "Place shown.", new { regionName, parcelId, info.Name });
                pick = PickPlace.From(target, info.Name, info.Description, info.SnapshotId, parcelId);
                return await BuildResultAsync(owner, client, info, target).ConfigureAwait(true);
            });

            if (target is not null)
            {
                AddPlaceActions(owner, viewer, target, pick);
            }
        }

        public static async Task ShowParcelAsync(MainViewModel owner, Window parent, Guid parcelId, string label)
        {
            if (owner.Client is not { } client)
            {
                return;
            }

            LandmarkTarget? target = null;
            PickPlace? pick = null;
            var viewer = Create(owner, parent, label);
            viewer.Show(parent);
            await viewer.LoadAsync(async () =>
            {
                var info = await client.Parcels.RequestParcelInfoAsync(parcelId, owner.SessionToken).ConfigureAwait(true);
                var gridX = (int)MathF.Floor(info.GlobalPosition.X / 256f);
                var gridY = (int)MathF.Floor(info.GlobalPosition.Y / 256f);
                target = new LandmarkTarget(
                    info.Name.Length > 0 ? info.Name : info.SimName,
                    info.SimName,
                    RegionsClient.HandleFromGlobal(gridX * 256.0, gridY * 256.0),
                    gridX,
                    gridY,
                    info.GlobalPosition.X - (gridX * 256f),
                    info.GlobalPosition.Y - (gridY * 256f),
                    info.GlobalPosition.Z)
                {
                    MarkerLabel = info.Name.Length > 0 ? info.Name : info.SimName,
                };
                DiagnosticsHub.Record("chat-link", "Parcel shown.", new { parcelId, info.Name, info.SimName });
                pick = PickPlace.From(target, info.Name, info.Description, info.SnapshotId, parcelId);

                // The label may be the bare link
                return await BuildResultAsync(owner, client, info, target).ConfigureAwait(true) with { Heading = $"Place — {target.Name}" };
            });

            if (target is not null)
            {
                AddPlaceActions(owner, viewer, target, pick);
            }
        }

        private static ImageViewerWindow Create(MainViewModel owner, Window parent, string label)
        {
            return new ImageViewerWindow($"Place — {label}", string.Empty, $"Place: {label}")
            {
                OpenResidentProfile = owner.RequestResidentProfile,
                BuildResidentMenu = (id, residentName) => ResidentMenu.Build(owner, parent, id, residentName),
            };
        }

        private static async Task<ImageViewerLoadResult> BuildResultAsync(MainViewModel owner, SecondLifeClient client, ParcelInfo info, LandmarkTarget target)
        {
            var ownerName = info.OwnerId == Guid.Empty
                ? "Unknown"
                : (await owner.ResolveResidentNamesAsync([info.OwnerId], owner.SessionToken).ConfigureAwait(true)).GetValueOrDefault(info.OwnerId) ?? info.OwnerId.ToString("D");
            var metadata = string.Join(Environment.NewLine,
                $"Parcel: {info.Name}",
                $"Region: {target.CoordinatesText}",
                $"Owner: {ownerName}",
                $"Area: {info.ActualArea:N0} square meters",
                $"Traffic: {info.Dwell:N0}",
                // No sale line: the reply keeps the price of a sale that is over (llpanelplaceprofile.cpp:543-546 shows
                // one only for a parcel it has the full record of).
                $"SLurl: {SlUrl.MapUrl(target.RegionName, new Vector3(target.LocalX, target.LocalY, target.LocalZ))}");
            Bitmap? snapshot = null;
            string? error = null;
            if (info.SnapshotId != Guid.Empty)
            {
                try
                {
                    snapshot = await owner.Textures.GetTextureAsync(client, info.SnapshotId, owner.SessionToken, maximumDimension: 0).ConfigureAwait(true);
                }
                catch (Exception exception)
                {
                    // The place's details are worth showing without its picture.
                    error = ErrorText.Describe(exception);
                }
            }

            return new ImageViewerLoadResult(
                snapshot,
                info.SnapshotId,
                Error: error,
                HasPicture: info.SnapshotId != Guid.Empty,
                Metadata: info.Description.Length > 0 ? info.Description + Environment.NewLine + Environment.NewLine + metadata : metadata,
                MetadataLinks: true);
        }

        internal static void AddPlaceActions(MainViewModel owner, ImageViewerWindow viewer, LandmarkTarget target, PickPlace? pick)
        {
            if (pick is not null)
            {
                viewer.AddAction("Add to my picks…", () => owner.AddPickAsync(pick));
            }

            viewer.AddAction("Show on Map", () =>
            {
                owner.RequestMapFocus(target);
                return Task.CompletedTask;
            });
            viewer.AddAction("Teleport", () => owner.TeleportToRegionPointAsync(target.RegionName, target.LocalX, target.LocalY, target.LocalZ));
        }
    }
}
