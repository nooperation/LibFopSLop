using Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Opens the window an inventory item has, from the inventory or for an item that was just accepted.</summary>
    internal static class InventoryItemOpener
    {
        private const int NotecardAsset = 7;
        private const int ScriptAsset = 10;

        public static async Task OpenAsync(Window owner, MainViewModel viewer, InventoryItemOpenRequest request, Action<string>? renamed = null)
        {
            var holder = request.InObject?.ObjectId ?? Guid.Empty;
            if (request.AssetType is NotecardAsset or ScriptAsset)
            {
                var script = request.AssetType == ScriptAsset;
                if (viewer.RlvPermits(script == true ? RlvViewerFeature.Script : RlvViewerFeature.Notecard) == true)
                {
                    OpenItemWindows.Show(owner, request.ItemId, () =>
                        new EditorWindow(viewer, request.ItemId, request.Name, script == true ? EditorKind.Script : EditorKind.Notecard, request.Source));
                }

                return;
            }

            if (request.AssetType is { } assetType)
            {
                switch (assetType)
                {
                    case 0:
                        await OpenTextureAsync(owner, viewer, request);
                        return;
                    case 1:
                        OpenItemWindows.Show(owner, request.ItemId, () => new SoundWindow(viewer, request.ItemId, request.Name, request.Source, inObject: request.InObject), holder);
                        return;
                    case 20:
                        OpenItemWindows.Show(owner, request.ItemId, () => new AnimationWindow(viewer, request.ItemId, request.Name, request.Source, inObject: request.InObject), holder);
                        return;
                    case 21:
                        OpenItemWindows.Show(owner, request.ItemId, () => new GestureWindow(viewer, request.ItemId, request.Name, request.Source, inObject: request.InObject), holder);
                        return;
                    case 3:
                        await OpenLandmarkAsync(viewer, request);
                        return;
                    case 56:
                        await OpenSettingsAsync(viewer, request);
                        return;
                    case 57:
                        OpenItemWindows.Show(owner, request.ItemId, () => new MaterialItemWindow(viewer, request.ItemId, request.Name, request.Source, inObject: request.InObject), holder);
                        return;
                }
            }
            else
            {
                switch (request.InventoryType)
                {
                    case 0 or 15:
                        await OpenTextureAsync(owner, viewer, request);
                        return;
                    case 1:
                        OpenItemWindows.Show(owner, request.ItemId, () => new SoundWindow(viewer, request.ItemId, request.Name, request.Source, inObject: request.InObject), holder);
                        return;
                    case 19:
                        OpenItemWindows.Show(owner, request.ItemId, () => new AnimationWindow(viewer, request.ItemId, request.Name, request.Source, inObject: request.InObject), holder);
                        return;
                    case 20:
                        OpenItemWindows.Show(owner, request.ItemId, () => new GestureWindow(viewer, request.ItemId, request.Name, request.Source, inObject: request.InObject), holder);
                        return;
                    case 3:
                        await OpenLandmarkAsync(viewer, request);
                        return;
                }
            }

            ShowItemProperties(owner, viewer, request, renamed);
        }

        private static void ShowItemProperties(Window owner, MainViewModel viewer, InventoryItemOpenRequest request, Action<string>? renamed)
        {
            OpenItemWindows.Show(owner, request.ItemId, () => new ItemPropertiesWindow(
                viewer,
                request.ItemId,
                request.Name,
                request.Source,
                name => renamed?.Invoke(name)));
        }

        /// <summary>A sky, water or day cycle in its editor (LLSettingsBridge::openItem); one of the library can be saved as a new one there.</summary>
        private static async Task OpenSettingsAsync(MainViewModel viewer, InventoryItemOpenRequest request)
        {
            if (viewer.Client is not { } client)
            {
                return;
            }

            try
            {
                var item = request.InObject?.Item
                    ?? (await client.Inventory.FetchItemDetailsAsync(request.ItemId, request.Source, viewer.SessionToken).ConfigureAwait(true)).Item;
                switch (MyEnvironmentsViewModel.KindOf(item))
                {
                    case EnvironmentItemKind.Sky:
                        viewer.RequestEnvironmentEditor(SettingsEditorKind.Sky, item, request.Source, request.InObject);
                        break;
                    case EnvironmentItemKind.Water:
                        viewer.RequestEnvironmentEditor(SettingsEditorKind.Water, item, request.Source, request.InObject);
                        break;
                    default:
                        viewer.RequestDayCycleEditor(item, request.Source, request.InObject);
                        break;
                }
            }
            catch (Exception exception)
            {
                viewer.Announcer.Announce($"{request.Name} could not be opened: {ErrorText.Describe(exception)}", AnnouncementPriority.Assertive);
            }
        }

        private static async Task OpenTextureAsync(Window owner, MainViewModel viewer, InventoryItemOpenRequest request)
        {
            if (viewer.Client is not { } client || viewer.RlvPermits(RlvViewerFeature.Texture) == false)
            {
                return;
            }

            try
            {
                var window = new ImageViewerWindow(
                    $"Texture — {request.Name}",
                    string.Empty,
                    $"Inventory item: {request.Name}{Environment.NewLine}Item UUID: {request.ItemId:D}",
                    itemId: request.ItemId)
                {
                    OpenResidentProfile = viewer.RequestResidentProfile,
                    BuildResidentMenu = (id, name) => ResidentMenu.Build(viewer, owner, id, name),
                };
                window.Show(owner);
                await window.LoadAsync(async () =>
                {
                    var assetId = request.AssetId;
                    if (assetId is not { } id || id == Guid.Empty)
                    {
                        var details = await client.Inventory
                            .FetchItemDetailsAsync(request.ItemId, request.Source, viewer.SessionToken)
                            .ConfigureAwait(true);
                        assetId = details.AssetId;
                    }

                    if (assetId is not { } textureId || textureId == Guid.Empty)
                    {
                        return new ImageViewerLoadResult(
                            null,
                            Guid.Empty,
                            Error: "This texture has no asset yet.");
                    }

                    var bitmap = await viewer.Textures
                        .GetTextureAsync(client, textureId, viewer.SessionToken, maximumDimension: 0)
                        .ConfigureAwait(true);
                    ImageViewerUploader? uploader = null;
                    var comment = await viewer.Textures
                        .GetCommentAsync(client, textureId, viewer.SessionToken)
                        .ConfigureAwait(true);
                    if (comment is not null)
                    {
                        string? uploaderName = null;
                        if (comment.UploaderId != Guid.Empty)
                        {
                            var names = await viewer
                                .ResolveResidentNamesAsync([comment.UploaderId], viewer.SessionToken)
                                .ConfigureAwait(true);
                            uploaderName = names.GetValueOrDefault(comment.UploaderId);
                        }

                        uploader = new ImageViewerUploader(comment.UploaderId, uploaderName, comment.UploadedAt);
                    }

                    return new ImageViewerLoadResult(
                        bitmap,
                        textureId,
                        Metadata: $"Inventory item: {request.Name}{Environment.NewLine}Item UUID: {request.ItemId:D}",
                        Error: bitmap is null ? "The texture could not be loaded." : null,
                        Uploader: uploader);
                });
                if (await MaySaveAsync(client, viewer, request).ConfigureAwait(true))
                {
                    window.OfferSaving(request.Name);
                    window.OfferAssetId();
                }
            }
            catch (Exception exception)
            {
                viewer.Announcer.Announce(ErrorText.Describe(exception), AnnouncementPriority.Assertive);
            }
        }

        /// <summary>LLPreviewTexture's mIsFullPerm: modify, copy and transfer, all for the owner.</summary>
        private static async Task<bool> MaySaveAsync(SecondLifeClient client, MainViewModel viewer, InventoryItemOpenRequest request)
        {
            const uint everything = (uint)(ObjectPermissionBits.Modify | ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer);
            try
            {
                var details = request.InObject?.Details
                    ?? await client.Inventory.FetchItemDetailsAsync(request.ItemId, request.Source, viewer.SessionToken).ConfigureAwait(true);
                return ((details.OwnerMask ?? 0) & everything) == everything;
            }
            catch (Exception exception)
            {
                // Something in an object, which the inventory does not know
                DiagnosticsHub.Record("image-viewer", "The permissions are unknown, so saving is not offered.", new { request.ItemId, error = ErrorText.Describe(exception) });
                return false;
            }
        }

        public static async Task OpenLandmarkAsync(MainViewModel viewer, InventoryItemOpenRequest request)
        {
            if (viewer.Client is not { } client)
            {
                return;
            }

            try
            {
                var target = await LandmarkService.ResolveAsync(
                    client,
                    request.ItemId,
                    request.Source,
                    request.Name,
                    viewer.SessionToken);
                viewer.RequestMapFocus(target);
                viewer.Announcer.Announce($"Map opened at {target.CoordinatesText}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                viewer.Announcer.Announce(
                    $"The landmark could not be opened: {ErrorText.Describe(exception)}",
                    AnnouncementPriority.Assertive);
            }
        }
    }
}
