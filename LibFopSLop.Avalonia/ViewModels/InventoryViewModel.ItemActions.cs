using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Per-type item actions from menu_inventory.xml: Sound Play (LLSoundBridge "sound_play", llinventorybridge.cpp:6379),
    /// Gesture Play (LLGestureBridge "play", :6947-6966), landmark Copy SLurl (:1870) and the worn-attachment lookups
    /// behind Attachment Touch/Edit (:7395-7410, handle_attachment_touch/edit in llviewermenu.cpp:3384-3420).
    /// </summary>
    public sealed partial class InventoryViewModel
    {
        /// <summary>
        /// Show in Main Panel (LLInventoryPanel::openInventoryPanelAndSetSelection): leaves single-folder view and
        /// selects the row in the main tree.
        /// </summary>
        public async Task<bool> ShowInMainPanelAsync(InventoryTreeNodeViewModel node)
        {
            if (_isSingleFolderMode)
            {
                IsSingleFolderMode = false;
            }

            return await RevealTargetAsync(node.Source, node.Id, node.IsFolder).ConfigureAwait(true);
        }

        /// <summary>send_sound_trigger(asset, SOUND_GAIN): plays the sound at your avatar for everyone nearby.</summary>
        public async Task PlaySoundAsync(InventoryTreeNodeViewModel node)
        {
            if (_owner.Client is not { } client || node.IsSound == false)
            {
                return;
            }

            try
            {
                var assetId = await ResolveAssetIdAsync(client, node).ConfigureAwait(true);
                await client.Sounds.TriggerAsync(assetId, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                Status = $"Played {node.Name} at your avatar.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                DiagnosticsHub.Record("inventory-item-action", "Sound played.", new { action = "sound_play", itemId = node.TargetId, assetId });
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>
        /// Gesture Play: an inactive gesture is activated first (informing the server, like LLPreviewGesture) and plays
        /// once its asset has loaded; an active one plays straight away.
        /// </summary>
        public async Task PlayGestureAsync(InventoryTreeNodeViewModel node)
        {
            if (_owner.Client is not { } client || node.IsGesture == false)
            {
                return;
            }

            try
            {
                var itemId = node.TargetId;
                var gesture = FindActiveGesture(client, itemId);
                var activated = false;
                OutfitChangeResult? activation = null;
                if (gesture is null)
                {
                    // LLGestureBridge "play": activate, then play from the gesture-loaded callback. Only this gesture
                    // is loaded before playing; the outfit view and the full active set catch up afterwards (they
                    // waited for the bake and ~1 s per gesture, so the gesture played half a minute late).
                    activation = await client.Appearance.SetGestureActiveAsync(itemId, true, _owner.SessionToken).ConfigureAwait(true);
                    gesture = await client.Gestures.LoadActivatedAsync(itemId, _owner.SessionToken).ConfigureAwait(true);
                    activated = true;
                }

                if (gesture is null)
                {
                    Status = $"{node.Name} could not be loaded as a gesture.";
                    _owner.Announcer.Announce(Status, AnnouncementPriority.Assertive);
                    return;
                }

                _owner.StartGesture(gesture);
                Status = activated ? $"Activated and played {node.Name}." : $"Played {node.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                DiagnosticsHub.Record("inventory-item-action", "Gesture played.", new { action = "play", itemId, activated });
                if (activation is { } outfit)
                {
                    await ApplyOutfitWithResolutionAsync(outfit.CurrentOutfit).ConfigureAwait(true);
                    await _owner.RefreshGesturesAsync().ConfigureAwait(true);
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>
        /// <c>LLGestureMgr::isGestureActive</c>: in the loaded active set, or (before it loads) linked in the outfit.
        /// </summary>
        public bool IsGestureActive(InventoryTreeNodeViewModel node)
        {
            if (_owner.Client is { } client && client.Gestures.IsLoaded)
            {
                return FindActiveGesture(client, node.TargetId) is not null;
            }

            return node.IsWorn;
        }

        private static ActiveGesture? FindActiveGesture(SecondLifeClient client, Guid itemId)
        {
            if (client.Gestures.IsLoaded == false)
            {
                return null;
            }

            foreach (var gesture in client.Gestures.Active)
            {
                if (gesture.ItemId == itemId)
                {
                    return gesture;
                }
            }

            return null;
        }

        private async Task<Guid> ResolveAssetIdAsync(SecondLifeClient client, InventoryTreeNodeViewModel node)
        {
            if (node.Item?.AssetId is { } known && known != Guid.Empty && node.IsLink == false)
            {
                return known;
            }

            var details = await client.Inventory.FetchItemDetailsAsync(node.TargetId, node.Source, _owner.SessionToken).ConfigureAwait(true);
            return details.AssetId is { } assetId && assetId != Guid.Empty
                ? assetId
                : throw new InvalidOperationException("AssetUnavailable");
        }

        /// <summary>
        /// LLLandmarkActions::getSLURLfromPosGlobal with escaping (llagentui.cpp / llslurl.cpp): the maps URL of the
        /// landmark's region and rounded local position.
        /// </summary>
        public static string LandmarkSlurl(LandmarkTarget target)
        {
            ArgumentNullException.ThrowIfNull(target);
            return $"https://maps.secondlife.com/secondlife/{Uri.EscapeDataString(target.RegionName)}/{(int)MathF.Round(target.LocalX)}/{(int)MathF.Round(target.LocalY)}/{(int)MathF.Round(target.LocalZ)}";
        }

        /// <summary>The landmark's address, for giving it on.</summary>
        /// <exception cref="InvalidOperationException">The map does not know the region, so there is no address.</exception>
        public static string RequireLandmarkSlurl(LandmarkTarget target)
        {
            return target.IsRegionKnown
                ? LandmarkSlurl(target)
                : throw new InvalidOperationException("The map does not show the region of this landmark.");
        }

        /// <summary>The item grants you modify rights (get_is_item_editable / isWearableModifiable).</summary>
        public static bool CanModifyItem(InventoryTreeNodeViewModel node)
        {
            var mask = node.Item?.OwnerMask ?? node.Item?.BaseMask;
            return mask is { } value && (value & (uint)ObjectPermissionBits.Modify) != 0;
        }

        /// <summary>LLTextureBridge::canSaveTexture: Save As needs modify, copy and transfer (PERM_ITEM_UNRESTRICTED).</summary>
        public static bool CanSaveTexture(InventoryTreeNodeViewModel node)
        {
            const uint unrestricted = (uint)(ObjectPermissionBits.Modify | ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer);
            var mask = node.Item?.OwnerMask ?? node.Item?.BaseMask;
            return node.IsTexture && mask is { } value && (value & unrestricted) == unrestricted;
        }

        /// <summary>
        /// File names for Save Selected As (LLInventoryAction::saveMultipleTextures, llinventoryfunctions.cpp:3799-3815,
        /// and LLPreviewTexture::saveMultipleToFile): scrubbed item names, repeats numbered _001, _002, … then ".png".
        /// </summary>
        public static IReadOnlyList<string> TextureSaveNames(IReadOnlyList<string> names)
        {
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            var result = new string[names.Count];
            for (var index = 0; index < names.Count; index++)
            {
                var name = names[index];
                if (seen.TryGetValue(name, out var count) == false)
                {
                    seen[name] = 0;
                }
                else
                {
                    seen[name] = ++count;
                    name += $"_{count:000}";
                }

                result[index] = ScrubFileName(name) + ".png";
            }

            return result;
        }

        /// <summary>LLDir::getScrubbedFileName: characters a file system rejects become underscores.</summary>
        public static string ScrubFileName(string name)
        {
            const string illegal = "\\/:*?\"<>|";
            var chars = name.ToCharArray();
            for (var index = 0; index < chars.Length; index++)
            {
                if (chars[index] < 32 || illegal.Contains(chars[index]))
                {
                    chars[index] = '_';
                }
            }

            var scrubbed = new string(chars).Trim();
            return scrubbed.Length == 0 ? "texture" : scrubbed;
        }

        /// <summary>gAgentAvatarp->getWornAttachment(item): the worn root prim whose AttachItemID is this item.</summary>
        public WorldObjectSnapshot? FindWornAttachment(InventoryTreeNodeViewModel node)
        {
            if (_owner.Client is not { } client || node.IsObject == false || node.IsWorn == false)
            {
                return null;
            }

            var itemId = node.TargetId;
            foreach (var snapshot in client.Objects.GetObserved())
            {
                if (snapshot.AttachmentItemId == itemId)
                {
                    return snapshot;
                }
            }

            return null;
        }
    }
}
