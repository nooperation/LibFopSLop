using System;
using System.Collections.Generic;
using System.Globalization;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace LibFopSLop.Rlv
{
    public class RlvCommandProcessor
    {
        private readonly ImmutableDictionary<string, Func<RlvMessage, CancellationToken, Task<bool>>> _rlvActionHandlers;

        /// <summary>The force command names; a name ending in "_" stands for a family (<c>setdebug_*</c>, <c>setenv_*</c>).</summary>
        internal IEnumerable<string> ForceCommandNames => _rlvActionHandlers.Keys;

        // TODO: Swap manager out with an interface once it's been solidified into only useful stuff
        private readonly RlvPermissionsService _manager;
        private readonly IRlvQueryCallbacks _queryCallbacks;
        private readonly IRlvActionCallbacks _actionCallbacks;
        private readonly RlvSettings _settings;
        private readonly RlvDebugSettings _debugSettings;
        private readonly RlvVisualEffects _effects;

        /// <summary>
        /// The force wear and removal of the line being processed (the reference's RlvForceWear, sent from its done()):
        /// a later command cancels an earlier one for the same item, and wearing an item that is still worn but queued
        /// for removal cancels the removal. Null outside a line.
        /// </summary>
        private readonly AsyncLocal<ForceBatch?> _batch = new();

        private sealed class ForceBatch
        {
            public readonly Dictionary<Guid, AttachmentRequest> Attach = [];
            public readonly List<Guid> AttachOrder = [];
            public readonly HashSet<Guid> Detach = [];
            public readonly HashSet<Guid> RemOutfit = [];
            public bool AttachRequested;
            public bool DetachRequested;
            public bool RemOutfitRequested;
        }

        /// <summary>
        /// Starts collecting a line's force wear and removal, unless a batch is already open (a host that feeds a line
        /// one command at a time opens it around the whole line); <see cref="FlushBatchAsync"/> sends it.
        /// </summary>
        internal bool TryBeginBatch()
        {
            if (_batch.Value is not null)
            {
                return false;
            }

            _batch.Value = new ForceBatch();
            return true;
        }

        /// <summary>
        /// Ends the batch and sends the line's removals, then its wears. The batch is taken before the first await, so the
        /// caller's flow no longer sees it.
        /// </summary>
        internal Task FlushBatchAsync(CancellationToken cancellationToken)
        {
            var batch = _batch.Value;
            _batch.Value = null;
            return batch is null ? Task.CompletedTask : SendBatchAsync(batch, cancellationToken);
        }

        private async Task SendBatchAsync(ForceBatch batch, CancellationToken cancellationToken)
        {

            if (batch.DetachRequested)
            {
                await _actionCallbacks.DetachAsync(batch.Detach.ToList(), cancellationToken).ConfigureAwait(false);
            }

            if (batch.RemOutfitRequested)
            {
                await _actionCallbacks.RemOutfitAsync(batch.RemOutfit.ToList(), cancellationToken).ConfigureAwait(false);
            }

            if (batch.AttachRequested)
            {
                var requests = batch.AttachOrder.Where(batch.Attach.ContainsKey).Select(id => batch.Attach[id]).ToList();
                await _actionCallbacks.AttachAsync(requests, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Drops a pending batch without sending it (the line failed).</summary>
        internal void AbandonBatch()
        {
            _batch.Value = null;
        }

        private Task QueueAttachAsync(IReadOnlyList<AttachmentRequest> requests, CancellationToken cancellationToken)
        {
            if (_batch.Value is not { } batch)
            {
                return _actionCallbacks.AttachAsync(requests, cancellationToken);
            }

            batch.AttachRequested = true;
            foreach (var request in requests)
            {
                CancelQueuedRemoval(request.ItemId);
                if (batch.Attach.ContainsKey(request.ItemId) == false)
                {
                    batch.AttachOrder.Add(request.ItemId);
                }

                batch.Attach[request.ItemId] = request;
            }

            return Task.CompletedTask;
        }

        private Task QueueDetachAsync(IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken)
        {
            if (_batch.Value is not { } batch)
            {
                return _actionCallbacks.DetachAsync(itemIds, cancellationToken);
            }

            batch.DetachRequested = true;
            foreach (var itemId in itemIds)
            {
                batch.Attach.Remove(itemId);
                batch.Detach.Add(itemId);
            }

            return Task.CompletedTask;
        }

        private Task QueueRemOutfitAsync(IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken)
        {
            if (_batch.Value is not { } batch)
            {
                return _actionCallbacks.RemOutfitAsync(itemIds, cancellationToken);
            }

            batch.RemOutfitRequested = true;
            foreach (var itemId in itemIds)
            {
                batch.Attach.Remove(itemId);
                batch.RemOutfit.Add(itemId);
            }

            return Task.CompletedTask;
        }

        private void CancelQueuedRemoval(Guid itemId)
        {
            if (_batch.Value is { } batch)
            {
                batch.Detach.Remove(itemId);
                batch.RemOutfit.Remove(itemId);
            }
        }

        internal RlvCommandProcessor(RlvPermissionsService manager, IRlvQueryCallbacks callbacks, IRlvActionCallbacks actionCallbacks, RlvSettings settings, RlvDebugSettings debugSettings, RlvVisualEffects effects)
        {
            _effects = effects;
            _manager = manager;
            _queryCallbacks = callbacks;
            _actionCallbacks = actionCallbacks;
            _settings = settings;
            _debugSettings = debugSettings;

            _rlvActionHandlers = new Dictionary<string, Func<RlvMessage, CancellationToken, Task<bool>>>()
            {
                { "setrot", HandleSetRot },
                { "adjustheight", HandleAdjustHeight},
                { "setcam_fov", HandleSetCamFOV},
                { "setcam_eyeoffset", HandleSetCamOffset},
                { "setcam_eyeoffsetscale", HandleSetCamOffset},
                { "setcam_focusoffset", HandleSetCamOffset},
                { "setcam_focus", HandleSetCamFocus},
                { "setcam_mode", HandleSetCamMode},
                { "setoverlay_alpha", HandleEffectModifier},
                { "setoverlay_texture", HandleEffectModifier},
                { "setoverlay_tint", HandleEffectModifier},
                { "setoverlay_tween", HandleEffectModifier},
                { "setsphere_mode", HandleEffectModifier},
                { "setsphere_origin", HandleEffectModifier},
                { "setsphere_color", HandleEffectModifier},
                { "setsphere_distmin", HandleEffectModifier},
                { "setsphere_distmax", HandleEffectModifier},
                { "setsphere_distextend", HandleEffectModifier},
                { "setsphere_param", HandleEffectModifier},
                { "setsphere_tween", HandleEffectModifier},
                { "setsphere_valuemin", HandleEffectModifier},
                { "setsphere_valuemax", HandleEffectModifier},
                { "tpto", HandleTpTo},
                { "sit", HandleSit},
                { "unsit", HandleUnsit},
                { "sitground", HandleSitGround},
                { "fly", HandleFly},
                { "remoutfit", HandleRemOutfit},
                { "detachme", HandleDetachMe},
                { "remattach", HandleRemAttach},
                { "detach", HandleRemAttach},
                { "detachall", HandleDetachAll},
                { "detachthis", (command, cancellationToken) => HandleDetachThis(command, false, cancellationToken)},
                { "detachallthis", (command, cancellationToken) => HandleDetachThis(command, true, cancellationToken)},
                { "setgroup", HandleSetGroup},
                { "setdebug_", HandleSetDebug},
                { "setenv_", HandleSetEnv},

                { "attach", (command, cancellationToken) => HandleAttach(command, true, false, cancellationToken)},
                { "attachall", (command, cancellationToken) => HandleAttach(command, true, true, cancellationToken)},
                { "attachover", (command, cancellationToken) => HandleAttach(command, false, false, cancellationToken)},
                { "attachallover", (command, cancellationToken) => HandleAttach(command, false, true, cancellationToken)},
                { "attachthis", (command, cancellationToken) => HandleAttachThis(command, true, false, cancellationToken)},
                { "attachallthis", (command, cancellationToken) => HandleAttachThis(command, true, true, cancellationToken)},
                { "attachthisover", (command, cancellationToken) => HandleAttachThis(command, false, false, cancellationToken)},
                { "attachallthisover", (command, cancellationToken) => HandleAttachThis(command, false, true, cancellationToken)},

                // addoutfit* -> attach* (These are all aliases of their corresponding attach command)
                { "addoutfit", (command, cancellationToken) => HandleAttach(command, true, false, cancellationToken)},
                { "addoutfitall", (command, cancellationToken) => HandleAttach(command, true, true, cancellationToken)},
                { "addoutfitover", (command, cancellationToken) => HandleAttach(command, false, false, cancellationToken)},
                { "addoutfitallover", (command, cancellationToken) => HandleAttach(command, false, true, cancellationToken)},
                { "addoutfitthis", (command, cancellationToken) => HandleAttachThis(command, true, false, cancellationToken)},
                { "addoutfitallthis", (command, cancellationToken) => HandleAttachThis(command, true, true, cancellationToken)},
                { "addoutfitthisover", (command, cancellationToken) => HandleAttachThis(command, false, false, cancellationToken)},
                { "addoutfitallthisover", (command, cancellationToken) => HandleAttachThis(command, false, true, cancellationToken)},

                // *overorreplace -> *  (These are all aliases of their corresponding attach command)
                { "attachoverorreplace", (command, cancellationToken) => HandleAttach(command, true, false, cancellationToken)},
                { "attachalloverorreplace", (command, cancellationToken) => HandleAttach(command, true, true, cancellationToken)},
                { "attachthisoverorreplace", (command, cancellationToken) => HandleAttachThis(command, true, false, cancellationToken)},
                { "attachallthisoverorreplace", (command, cancellationToken) => HandleAttachThis(command, true, true, cancellationToken)},
            }.ToImmutableDictionary();
        }

        internal async Task<bool> ProcessActionCommand(RlvMessage command, CancellationToken cancellationToken)
        {
            if (_rlvActionHandlers.TryGetValue(command.Behavior, out var func))
            {
                return await func(command, cancellationToken).ConfigureAwait(false);
            }
            else if (command.Behavior.StartsWith("setdebug_", StringComparison.OrdinalIgnoreCase))
            {
                return await _rlvActionHandlers["setdebug_"](command, cancellationToken).ConfigureAwait(false);
            }
            else if (command.Behavior.StartsWith("setenv_", StringComparison.OrdinalIgnoreCase))
            {
                return await _rlvActionHandlers["setenv_"](command, cancellationToken).ConfigureAwait(false);
            }

            return false;
        }

        private async Task<bool> HandleSetDebug(RlvMessage command, CancellationToken cancellationToken)
        {
            var separatorIndex = command.Behavior.IndexOf('_');
            if (separatorIndex == -1)
            {
                return false;
            }

            var settingName = command.Behavior.Substring(separatorIndex + 1);
            if (settingName.Length == 0)
            {
                return false;
            }

            // Refused while another object holds @setdebug (rlvextensions.cpp:89)
            if (_manager.IsRestrictedExcept(RlvRestrictionType.SetDebug, command.Sender))
            {
                return false;
            }

            // Only the reference's writable settings, with a value of the right kind (rlvextensions.cpp:209 onSetDebug)
            if (RlvDebugSettings.TryGetWritable(settingName, out var canonicalName) == false
                || _debugSettings.TryAccept(canonicalName, command.Option) == false)
            {
                return false;
            }

            // AvatarSex is kept by the engine and changes nothing in the viewer
            if (canonicalName == nameof(RlvGetDebugType.AvatarSex))
            {
                return true;
            }

            return await _actionCallbacks.SetDebugAsync(canonicalName, command.Option, cancellationToken).ConfigureAwait(false);
        }

        private async Task<bool> HandleSetEnv(RlvMessage command, CancellationToken cancellationToken)
        {
            var separatorIndex = command.Behavior.IndexOf('_');
            if (separatorIndex == -1)
            {
                return false;
            }

            var settingName = command.Behavior.Substring(separatorIndex + 1);
            if (settingName.Length == 0)
            {
                return false;
            }

            // Refused while another object holds @setenv (rlvactions.cpp:402 canChangeEnvironment)
            if (_manager.IsRestrictedExcept(RlvRestrictionType.SetEnv, command.Sender))
            {
                return false;
            }

            return await _actionCallbacks.SetEnvAsync(settingName, command.Option, cancellationToken).ConfigureAwait(false);
        }

        private async Task<bool> HandleSetGroup(RlvMessage command, CancellationToken cancellationToken)
        {
            // Refused only when another object holds @setgroup
            if (!_manager.CanSetGroup(command.Sender))
            {
                return false;
            }

            var argParts = command.Option.Split([';'], StringSplitOptions.RemoveEmptyEntries);
            if (argParts.Length == 0)
            {
                return false;
            }

            string? groupRole = null;
            if (argParts.Length > 1)
            {
                groupRole = argParts[1];
            }

            if (Guid.TryParse(argParts[0], out var groupId))
            {
                await _actionCallbacks.SetGroupAsync(groupId, groupRole, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await _actionCallbacks.SetGroupAsync(argParts[0], groupRole, cancellationToken).ConfigureAwait(false);
            }

            return true;
        }

        private bool CanRemAttachItem(RlvInventoryItem item, bool enforceNostrip, bool enforceRestrictions)
        {
            if (item.WornOn == null && item.AttachedTo == null && item.GestureState != RlvGestureState.Active)
            {
                return false;
            }

            // Special exception: If a folder with (nostrip) contains inventory links to other items, those linked items can still
            //   be removed. Only the objects actual parent folder or the actual item itself counts.
            if (enforceNostrip && RlvCommon.IsNoStrip(item))
            {
                return false;
            }

            if (item.WornOn is { } wornOn && RlvCommon.IsBodyPart(wornOn))
            {
                return false;
            }

            if (enforceRestrictions && !_manager.CanDetach(item))
            {
                return false;
            }

            return true;
        }

        private void CollectItemsToAttach(RlvSharedFolder folder, InventoryMap inventoryMap, bool replaceExistingAttachments, bool recursive, bool skipIfPrivateFolder, Dictionary<Guid, AttachmentRequest> attachableItemMap, HashSet<RlvWearableType> seenWearableTypes)
        {
            if (skipIfPrivateFolder && folder.Name.StartsWith(".", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (folder.Name.StartsWith("+", StringComparison.OrdinalIgnoreCase))
            {
                replaceExistingAttachments = false;
            }

            RlvAttachmentPoint? folderAttachmentPoint = null;
            if (RlvCommon.TryGetAttachmentPointFromItemName(folder.Name, out var attachmentPointTemp))
            {
                folderAttachmentPoint = attachmentPointTemp;
            }

            foreach (var item in folder.Items.Concat(folder.FoldedItems))
            {
                if (item.AttachedTo != null || item.WornOn != null || item.GestureState == RlvGestureState.Active)
                {
                    // Still worn: wearing it again keeps it on if this line queued it for removal
                    CancelQueuedRemoval(item.Id);
                    continue;
                }

                if (attachableItemMap.ContainsKey(item.Id))
                {
                    continue;
                }

                var namesPoint = RlvCommon.TryGetAttachmentPointFromItemName(item.Name, out var itemAttachmentPoint);
                var attachmentPoint = namesPoint
                    ? itemAttachmentPoint!.Value
                    : folderAttachmentPoint ?? RlvAttachmentPoint.Default;

                // Without shared wear an object is worn only when its name or its folder's names a point
                // (rlvinventory.cpp:823 RlvWearableItemCollector::onCollectItem)
                if (_settings.SharedWear == false && namesPoint == false && folderAttachmentPoint is null
                    && item.WearableType is null && item.GestureState is null)
                {
                    continue;
                }

                if (!CanForceWear(item, inventoryMap, attachmentPoint, replaceExistingAttachments, seenWearableTypes, out var replaceThis))
                {
                    continue;
                }

                attachableItemMap[item.Id] = new AttachmentRequest(item.Id, attachmentPoint, replaceThis);
            }

            if (recursive)
            {
                foreach (var child in folder.Children)
                {
                    if (child.Name.StartsWith(".", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    CollectItemsToAttach(child, inventoryMap, replaceExistingAttachments, recursive, true, attachableItemMap, seenWearableTypes);
                }
            }
        }

        // The wear locks as the reference applies them to forced wear, whoever issued it: an item in a locked folder,
        // of a locked layer or for a locked attach point is skipped, and so is a replace that would take off something
        // locked. A second clothing item of one layer in the same command is added next to the first.
        private bool CanForceWear(RlvInventoryItem item, InventoryMap inventoryMap, RlvAttachmentPoint attachmentPoint, bool replace, HashSet<RlvWearableType> seenWearableTypes, out bool replaceThis)
        {
            replaceThis = replace;
            if (item.WearableType is { } layer)
            {
                if (!_manager.CanAttach(item.FolderId, true, null, layer))
                {
                    return false;
                }

                // A body part can only replace the one worn
                if (RlvCommon.IsBodyPart(layer))
                {
                    replaceThis = true;
                }
                else if (seenWearableTypes.Contains(layer))
                {
                    replaceThis = false;
                }

                if (replaceThis && inventoryMap.GetItemsByWearableType(layer).Any(worn => !_manager.CanDetach(worn)))
                {
                    return false;
                }

                seenWearableTypes.Add(layer);
                return true;
            }

            var specificPoint = attachmentPoint == RlvAttachmentPoint.Default ? (RlvAttachmentPoint?)null : attachmentPoint;
            var allowed = item.GestureState is null
                ? _manager.CanAttachObject(item.FolderId, true, specificPoint)
                : _manager.CanAttach(item.FolderId, true, null, null);
            if (!allowed)
            {
                return false;
            }

            if (replace && specificPoint is { } point && inventoryMap.GetItemsByAttachmentPoint(point).Any(worn => !_manager.CanDetach(worn)))
            {
                return false;
            }

            return true;
        }

        private void CollectItemsToDetach(RlvSharedFolder folder, InventoryMap inventoryMap, bool recursive, bool skipIfPrivateFolder, bool enforceNoStrip, bool enforceRestrictions, Dictionary<Guid, bool> detachableItemMap)
        {
            if (skipIfPrivateFolder && folder.Name.StartsWith(".", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            UpdateDetachableItemsMap(folder.Items.Concat(folder.FoldedItems), enforceNoStrip, enforceRestrictions, detachableItemMap);

            if (recursive)
            {
                foreach (var child in folder.Children)
                {
                    CollectItemsToDetach(child, inventoryMap, recursive, true, enforceNoStrip, enforceRestrictions, detachableItemMap);
                }
            }
        }

        private void UpdateDetachableItemsMap(IEnumerable<RlvInventoryItem> items, bool enforceNostrip, bool enforceRestrictions, Dictionary<Guid, bool> detachableItemMap)
        {
            foreach (var item in items)
            {
                if (item.AttachedTo == null && item.WornOn == null && item.GestureState != RlvGestureState.Active)
                {
                    continue;
                }

                if (detachableItemMap.TryGetValue(item.Id, out var canDetach) && canDetach == false)
                {
                    continue;
                }

                canDetach = CanRemAttachItem(item, enforceNostrip, enforceRestrictions);
                detachableItemMap[item.Id] = canDetach;
            }
        }

        // @attach:[folder]=force
        private async Task<bool> HandleAttach(RlvMessage command, bool replaceExistingAttachments, bool recursive, CancellationToken cancellationToken)
        {
            var (hasInventoryMap, inventoryMap) = await _queryCallbacks.TryGetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            if (!hasInventoryMap || inventoryMap == null)
            {
                return false;
            }

            if (!inventoryMap.TryGetFolderFromPath(command.Option, false, out var folder))
            {
                await QueueAttachAsync(Array.Empty<AttachmentRequest>(), cancellationToken).ConfigureAwait(false);
                return false;
            }
            else
            {
                var attachableItemMap = new Dictionary<Guid, AttachmentRequest>();
                CollectItemsToAttach(folder, inventoryMap, replaceExistingAttachments, recursive, false, attachableItemMap, new HashSet<RlvWearableType>());

                var itemsToAttach = attachableItemMap
                    .Values
                    .ToList();

                await QueueAttachAsync(itemsToAttach, cancellationToken).ConfigureAwait(false);
                return true;
            }
        }

        // @attachthis[:<attachableType>|<wearableType>|<attachedPrimId>]=force
        //
        //  - @attachthis
        //      * Attach all items in the folders where the sender of this command exists
        //
        //  - @attachthis:attachedPrimId
        //      * Attach all items in the folders where the attached prim id exists
        //
        //  - @attachthis:wearableType
        //      * Attach all items in folders containing worn wearables of the specified wearable type
        //
        //  - @attachthis:attachableType
        //      * Attach all items in folders containing attached attachables of the specified attachable type
        //
        //
        //  * Locked folders, layers and attach points are skipped (CanForceWear)
        //  * Ignores .private folders
        //  
        private async Task<bool> HandleAttachThis(RlvMessage command, bool replaceExistingAttachments, bool recursive, CancellationToken cancellationToken)
        {
            var (hasInventoryMap, inventoryMap) = await _queryCallbacks.TryGetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            if (!hasInventoryMap || inventoryMap == null)
            {
                return false;
            }

            var skipHiddenFolders = true;
            var foldersToAttachMap = new Dictionary<Guid, RlvSharedFolder>();

            if (command.Option.Length == 0)
            {
                var folders = inventoryMap.FindFoldersContaining(false, command.Sender, null, null);
                foreach (var folder in folders)
                {
                    foldersToAttachMap[folder.Id] = folder;
                }

                skipHiddenFolders = false;
            }
            else if (Guid.TryParse(command.Option, out var attachedPrimId))
            {
                var items = inventoryMap.GetItemsByPrimId(attachedPrimId);
                foreach (var item in items)
                {
                    if (item.Folder != null)
                    {
                        foldersToAttachMap[item.Folder.Id] = item.Folder;
                    }
                }
            }
            else if (RlvCommon.RlvWearableTypeMap.TryGetValue(command.Option, out var wearableType))
            {
                var folders = inventoryMap.FindFoldersContaining(false, null, null, wearableType);
                foreach (var folder in folders)
                {
                    foldersToAttachMap[folder.Id] = folder;
                }
            }
            else if (RlvCommon.RlvAttachmentPointMap.TryGetValue(command.Option, out var attachmentPoint))
            {
                var folders = inventoryMap.FindFoldersContaining(false, null, attachmentPoint, null);
                foreach (var folder in folders)
                {
                    foldersToAttachMap[folder.Id] = folder;
                }
            }
            else
            {
                return false;
            }

            var attachableItemMap = new Dictionary<Guid, AttachmentRequest>();
            var seenWearableTypes = new HashSet<RlvWearableType>();
            foreach (var folder in foldersToAttachMap)
            {
                CollectItemsToAttach(folder.Value, inventoryMap, replaceExistingAttachments, recursive, skipHiddenFolders, attachableItemMap, seenWearableTypes);
            }

            var itemsToAttach = attachableItemMap
                .Values
                .ToList();

            await QueueAttachAsync(itemsToAttach, cancellationToken).ConfigureAwait(false);
            return true;
        }

        // @remattach[:<folder|attachpt|attachedPrimId>]=force
        //
        //  - @remattach
        //      * Detach all attached items
        //
        //  - @remattach:folder
        //      * Detach and unwear and deactivate everything possible in the folder
        //
        //  - @remattach:attachpt -
        //      * Detach all attachables of the specified type, as long as they are not restricted.
        //        Having a link to an object in multiple folder, and one of those folders is locked,
        //        the command will fail because one of the links is in a locked folder
        //
        //  - @remattach:<head|torso|arms|legs|hud>
        //      * Detach everything on the points of that attachment group (RlvCommon.GetAttachGroup)
        //
        //  - @remattach:attachedPrimId -
        //      * Detach the item that has the specified prim id (this is the id you get when
        //        you click 'copy keys' when editing the item attached to your avatar.
        //
        //  * Items with (nostrip) will be ignored
        //  * If any links to the targeted item exists in a locked folder (restricted detach), then
        //    the item will be ignored and not removed.
        //
        private async Task<bool> HandleRemAttach(RlvMessage command, CancellationToken cancellationToken)
        {
            var (hasInventoryMap, inventoryMap) = await _queryCallbacks.TryGetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            if (!hasInventoryMap || inventoryMap == null)
            {
                return false;
            }

            var detachableItemMap = new Dictionary<Guid, bool>();

            if (command.Option.Length == 0)
            {
                var currentOutfit = inventoryMap.GetCurrentOutfit()
                    .Where(n => n.AttachedTo != null);

                UpdateDetachableItemsMap(currentOutfit, true, true, detachableItemMap);
            }
            else if (Guid.TryParse(command.Option, out var attachedPrimId))
            {
                var items = inventoryMap.GetItemsByPrimId(attachedPrimId);
                UpdateDetachableItemsMap(items, true, true, detachableItemMap);
            }
            else if (inventoryMap.TryGetFolderFromPath(command.Option, false, out var folder))
            {
                UpdateDetachableItemsMap(folder.Items.Concat(folder.FoldedItems), true, true, detachableItemMap);
            }
            else if (RlvCommon.RlvAttachmentPointMap.TryGetValue(command.Option, out var attachmentPoint))
            {
                var items = inventoryMap.GetItemsByAttachmentPoint(attachmentPoint);
                UpdateDetachableItemsMap(items, true, true, detachableItemMap);
            }
            else if (RlvCommon.AttachGroupNames.Contains(command.Option))
            {
                // @remattach:<head|torso|arms|legs|hud>=force: every point of the group
                var items = inventoryMap.GetCurrentOutfit()
                    .Where(n => n.AttachedTo is { } point && RlvCommon.GetAttachGroup(point) == command.Option);
                UpdateDetachableItemsMap(items, true, true, detachableItemMap);
            }
            else
            {
                return false;
            }

            var itemIdsToDetach = detachableItemMap
                .Where(n => n.Value == true)
                .Select(n => n.Key)
                .ToList();

            await QueueDetachAsync(itemIdsToDetach, cancellationToken).ConfigureAwait(false);
            return true;
        }


        // @detachall:<folder>=force
        //
        //  - @detachall
        //      * Detach all attached items, unwear all worn items, and deactivate all gestures in the specified folder recursively
        //
        //  * Private folder (. prefix) will be ignored unless it's the target folder
        //  * Items with (nostrip) will be ignored
        //  * If any links to the targeted item exists in a locked folder (restricted detach), then
        //    the item will be ignored and not removed.
        // 
        private async Task<bool> HandleDetachAll(RlvMessage command, CancellationToken cancellationToken)
        {
            var (hasInventoryMap, inventoryMap) = await _queryCallbacks.TryGetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            if (!hasInventoryMap || inventoryMap == null)
            {
                return false;
            }

            if (!inventoryMap.TryGetFolderFromPath(command.Option, false, out var folder))
            {
                return false;
            }

            var detachableItemMap = new Dictionary<Guid, bool>();

            CollectItemsToDetach(folder, inventoryMap, true, false, true, true, detachableItemMap);

            var itemIdsToDetach = detachableItemMap
                .Where(n => n.Value == true)
                .Select(n => n.Key)
                .ToList();

            await QueueDetachAsync(itemIdsToDetach, cancellationToken).ConfigureAwait(false);
            return true;
        }

        // @detachthis[:<wearableType>|<attachableType>|<uuid>]=force
        //
        //  - @detachthis
        //      * Find all links and objects with the sender prim id and detach/unwear/deactivate everything from those folders
        //
        //  - @detachthis:wearableType
        //      * Find all links and objects worn as the specified wearable type and detach/unwear/deactivate everything from those folders
        //
        //  - @detachthis:attachableType
        //      * Find all links and objects attached to the specified location and detach/unwear/deactivate everything from those folders
        //
        //  - @detachthis:uuid
        //      * Find all links and objects with the given prim ID and detach/unwear/deactivate everything from those folders
        //
        //  * BUG: Takes into account rlv restrictions (@attachthis ignores restrictions, this one enforces restrictions. one of these is a bug in the reference viewer)
        //  * Private folders (. prefix) will be ignored
        //  * Items with (nostrip) will be ignored
        //  * If any links to the targeted item exists in a locked folder (restricted detach), then
        //    the item will be ignored and not removed.
        //
        private async Task<bool> HandleDetachThis(RlvMessage command, bool recursive, CancellationToken cancellationToken)
        {
            var (hasInventoryMap, inventoryMap) = await _queryCallbacks.TryGetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            if (!hasInventoryMap || inventoryMap == null)
            {
                return false;
            }

            var folderPaths = new Dictionary<Guid, RlvSharedFolder>();
            var ignoreHiddenFolders = true;

            if (command.Option.Length == 0)
            {
                var parts = inventoryMap.FindFoldersContaining(false, command.Sender, null, null);
                foreach (var item in parts)
                {
                    folderPaths[item.Id] = item;
                }

                ignoreHiddenFolders = false;
            }
            else if (Guid.TryParse(command.Option, out var attachedPrimId))
            {
                var items = inventoryMap.GetItemsByPrimId(attachedPrimId);
                foreach (var item in items)
                {
                    if (item.Folder != null)
                    {
                        folderPaths[item.Id] = item.Folder;
                    }
                }
            }
            else if (RlvCommon.RlvWearableTypeMap.TryGetValue(command.Option, out var wearableType))
            {
                var parts = inventoryMap.FindFoldersContaining(false, null, null, wearableType);
                foreach (var item in parts)
                {
                    folderPaths[item.Id] = item;
                }
            }
            else if (RlvCommon.RlvAttachmentPointMap.TryGetValue(command.Option, out var attachmentPoint))
            {
                var parts = inventoryMap.FindFoldersContaining(false, null, attachmentPoint, null);
                foreach (var item in parts)
                {
                    folderPaths[item.Id] = item;
                }
            }
            else
            {
                return false;
            }

            var detachableItemMap = new Dictionary<Guid, bool>();
            foreach (var item in folderPaths)
            {
                CollectItemsToDetach(item.Value, inventoryMap, recursive, ignoreHiddenFolders, true, true, detachableItemMap);
            }

            var itemIdsToDetach = detachableItemMap
                .Where(n => n.Value == true)
                .Select(n => n.Key)
                .ToList();

            await QueueDetachAsync(itemIdsToDetach, cancellationToken).ConfigureAwait(false);
            return true;
        }

        // @detachme=force
        //  Detach the item calling this command, unless it's inside of a locked folder
        //
        //  * Detaches the item even if the name or folder contains (nostrip)
        //
        //  * Does not detach the item if any links to it exist in a locked folder (restricted detach)
        private async Task<bool> HandleDetachMe(RlvMessage command, CancellationToken cancellationToken)
        {
            var (hasInventoryMap, inventoryMap) = await _queryCallbacks.TryGetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            if (!hasInventoryMap || inventoryMap == null)
            {
                return false;
            }

            var senderItems = inventoryMap.GetItemsByPrimId(command.Sender);
            if (senderItems.Count == 0)
            {
                return false;
            }

            var detachableItemMap = new Dictionary<Guid, bool>();

            // NOTE: @detachme ignores nostrip tags
            UpdateDetachableItemsMap(senderItems, false, true, detachableItemMap);

            var itemIdsToDetach = detachableItemMap
                .Where(n => n.Value == true)
                .Select(n => n.Key)
                .ToList();

            await QueueDetachAsync(itemIdsToDetach, cancellationToken).ConfigureAwait(false);
            return true;
        }

        // @remoutfit[:<folder|wearableType>]=force
        //
        //  - @remoutfit
        //      * Find all worn items and unwear them
        //      * This will search .private folders
        //
        //  - @remoutfit:wearableType
        //      * Find all links and objects worn as the specified wearable type and unwear them.
        //      * This will search .private folders
        //
        //  - @remoutfit:folder
        //      * Find all links and objects worn as the specified wearable type and detach/unwear/deactivate everything from those folders
        //
        //  * Items with (nostrip) will be ignored
        //  * If any links to the targeted item exists in a locked folder (restricted detach), then
        //    the item will be ignored and not removed.
        //
        // TODO: Add support for Attachment groups (RLVa)
        private async Task<bool> HandleRemOutfit(RlvMessage command, CancellationToken cancellationToken)
        {
            var (hasInventoryMap, inventoryMap) = await _queryCallbacks.TryGetInventoryMapAsync(cancellationToken).ConfigureAwait(false);
            if (!hasInventoryMap || inventoryMap == null)
            {
                return false;
            }

            var detachableItemMap = new Dictionary<Guid, bool>();

            if (command.Option.Length == 0)
            {
                var currentlyWornItems = inventoryMap
                    .GetCurrentOutfit()
                    .Where(n => n.WornOn != null);

                UpdateDetachableItemsMap(currentlyWornItems, true, true, detachableItemMap);
            }
            else if (RlvCommon.RlvWearableTypeMap.TryGetValue(command.Option, out var wearableType))
            {
                var wearableItems = inventoryMap.GetItemsByWearableType(wearableType);
                UpdateDetachableItemsMap(wearableItems, true, true, detachableItemMap);
            }
            else if (inventoryMap.TryGetFolderFromPath(command.Option, false, out var folder))
            {
                CollectItemsToDetach(folder, inventoryMap, false, false, true, true, detachableItemMap);
            }
            else
            {
                return false;
            }

            var itemIdsToDetach = detachableItemMap
                .Where(n => n.Value == true)
                .Select(n => n.Key)
                .ToList();

            await QueueRemOutfitAsync(itemIdsToDetach, cancellationToken).ConfigureAwait(false);
            return true;
        }

        // @unsit=force: stands up unless another object holds @unsit; does nothing (and succeeds) when not seated
        private async Task<bool> HandleUnsit(RlvMessage command, CancellationToken cancellationToken)
        {
            if (command.Option.Length != 0)
            {
                return false;
            }

            var isSitting = await _queryCallbacks.IsSittingAsync(cancellationToken).ConfigureAwait(false);
            if (!isSitting)
            {
                return true;
            }

            if (!_manager.CanUnsit(command.Sender))
            {
                return false;
            }

            await _actionCallbacks.UnsitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        // @fly[:true|false]=force: starting to fly is refused when another object holds @fly; stopping never is
        private async Task<bool> HandleFly(RlvMessage command, CancellationToken cancellationToken)
        {
            var flying = true;
            if (command.Option.Length != 0 && !TryParseBool(command.Option, out flying))
            {
                return false;
            }

            if (flying && !_manager.CanFly(command.Sender))
            {
                return false;
            }

            await _actionCallbacks.SetFlyingAsync(flying, cancellationToken).ConfigureAwait(false);
            return true;
        }

        private static bool TryParseBool(string text, out bool value)
        {
            switch (text)
            {
                case "1":
                    value = true;
                    return true;
                case "0":
                    value = false;
                    return true;
                default:
                    return bool.TryParse(text, out value);
            }
        }

        // @sitground=force: refused when another object holds @sit, or holds @unsit while the avatar is seated. The
        // host stands up first when the avatar sits on an object.
        private async Task<bool> HandleSitGround(RlvMessage command, CancellationToken cancellationToken)
        {
            if (!_manager.CanSitGround(command.Sender))
            {
                return false;
            }

            var isSitting = await _queryCallbacks.IsSittingAsync(cancellationToken).ConfigureAwait(false);
            if (isSitting && !_manager.CanUnsit(command.Sender))
            {
                return false;
            }

            await _actionCallbacks.SitGroundAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        private async Task<bool> HandleSetRot(RlvMessage command, CancellationToken cancellationToken)
        {
            if (!float.TryParse(command.Option, NumberStyles.Float, CultureInfo.InvariantCulture, out var angleInRadians))
            {
                return false;
            }

            await _actionCallbacks.SetRotAsync(angleInRadians, cancellationToken).ConfigureAwait(false);
            return true;
        }

        // @adjustheight:<offset in cm>=force, or @adjustheight:<pelvis to foot>;<factor>[;<offset in m>]=force. The host
        // sets the hover offset to (pelvis to foot - the avatar's own) * factor + offset; the one-number form is passed
        // as (0, 0, offset / 100), so the avatar's measurement drops out. Every number must parse.
        private async Task<bool> HandleAdjustHeight(RlvMessage command, CancellationToken cancellationToken)
        {
            var args = command.Option.Split(';');
            float distance = 0, factor = 0, deltaInMeters;
            if (args.Length == 1)
            {
                if (!float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var centimetres))
                {
                    return false;
                }

                deltaInMeters = centimetres / 100;
            }
            else if (args.Length is 2 or 3)
            {
                deltaInMeters = 0;
                if (!float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out distance)
                    || !float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out factor)
                    || (args.Length == 3 && !float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out deltaInMeters)))
                {
                    return false;
                }
            }
            else
            {
                return false;
            }

            await _actionCallbacks.AdjustHeightAsync(distance, factor, deltaInMeters, cancellationToken).ConfigureAwait(false);
            return true;
        }

        private async Task<bool> HandleSetCamFOV(RlvMessage command, CancellationToken cancellationToken)
        {
            var cameraRestrictions = _manager.GetCameraRestrictions();
            if (cameraRestrictions.IsLocked || _manager.CanUseCamera(command.Sender) == false)
            {
                return false;
            }

            // Without an angle: back to the default
            var fov = CameraRestrictions.DefaultFieldOfView;
            if (command.Option.Length > 0 && !float.TryParse(command.Option, NumberStyles.Float, CultureInfo.InvariantCulture, out fov))
            {
                return false;
            }

            await _actionCallbacks.SetCamFOVAsync(fov, cancellationToken).ConfigureAwait(false);
            return true;
        }

        // @setcam_eyeoffset[:x/y/z]=force, @setcam_eyeoffsetscale[:n]=force, @setcam_focusoffset[:x/y/z]=force. Without a
        // value the offset is the user's own again. Refused while any object holds one of the offsets, or another object
        // holds @setcam (RlvActions::canChangeCameraPreset).
        private async Task<bool> HandleSetCamOffset(RlvMessage command, CancellationToken cancellationToken)
        {
            if (_manager.CanUseCamera(command.Sender) == false
                || _manager.IsRestricted(RlvRestrictionType.SetCamEyeOffset)
                || _manager.IsRestricted(RlvRestrictionType.SetCamEyeOffsetScale)
                || _manager.IsRestricted(RlvRestrictionType.SetCamFocusOffset))
            {
                return false;
            }

            var offsets = _manager.ForcedCameraOffsets;
            if (command.Behavior == "setcam_eyeoffsetscale")
            {
                float? scale = null;
                if (command.Option.Length > 0)
                {
                    if (RlvVisualEffects.TryParse(command.Option, out var number) == false)
                    {
                        return false;
                    }

                    scale = number;
                }

                offsets = offsets with { EyeScale = scale };
            }
            else
            {
                Vector3? offset = null;
                if (command.Option.Length > 0)
                {
                    if (RlvVisualEffects.TryParseVector(command.Option, 3, out var parsed) == false)
                    {
                        return false;
                    }

                    offset = new Vector3(parsed.X, parsed.Y, parsed.Z);
                }

                offsets = command.Behavior == "setcam_eyeoffset" ? offsets with { Eye = offset } : offsets with { Focus = offset };
            }

            _manager.ForcedCameraOffsets = offsets;
            await _actionCallbacks.CameraOffsetsChangedAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        // @setcam_focus:<uuid>|<x/y/z>[;<distance>[;<direction x/y/z>]]=force
        private async Task<bool> HandleSetCamFocus(RlvMessage command, CancellationToken cancellationToken)
        {
            var parts = command.Option.Split(';');
            Guid? target = null;
            Vector3? position = null;
            if (Guid.TryParse(parts[0], out var id))
            {
                target = id;
            }
            else if (RlvVisualEffects.TryParseVector(parts[0], 3, out var place))
            {
                position = new Vector3(place.X, place.Y, place.Z);
            }
            else
            {
                return false;
            }

            float? distance = null;
            if (parts.Length > 1 && parts[1].Length > 0)
            {
                if (RlvVisualEffects.TryParse(parts[1], out var number) == false)
                {
                    return false;
                }

                distance = number;
            }

            Vector3? direction = null;
            if (parts.Length > 2 && parts[2].Length > 0)
            {
                if (RlvVisualEffects.TryParseVector(parts[2], 3, out var towards) == false)
                {
                    return false;
                }

                direction = new Vector3(towards.X, towards.Y, towards.Z);
            }

            return await _actionCallbacks.SetCamFocusAsync(target, position, distance, direction, cancellationToken).ConfigureAwait(false);
        }

        // @setcam_mode[:mouselook|thirdperson|reset]=force
        private async Task<bool> HandleSetCamMode(RlvMessage command, CancellationToken cancellationToken)
        {
            RlvCameraMode mode;
            switch (command.Option)
            {
                case "mouselook":
                    mode = RlvCameraMode.Mouselook;
                    break;
                case "thirdperson":
                    mode = RlvCameraMode.ThirdPerson;
                    break;
                case "reset":
                case "":
                    mode = RlvCameraMode.Reset;
                    break;
                default:
                    return false;
            }

            await _actionCallbacks.SetCamModeAsync(mode, cancellationToken).ConfigureAwait(false);
            return true;
        }

        private Task<bool> HandleEffectModifier(RlvMessage command, CancellationToken cancellationToken)
        {
            return Task.FromResult(_effects.TrySetModifier(command.Sender, command.Behavior, command.Option));
        }

        // @sit:<uuid>=force. Unlike the other force commands the reference checks @sit, @unsit and @standtp from every
        // object here, the issuer included, and ignores @interact, @sittp and @fartouch. A null UUID is a ground sit.
        private async Task<bool> HandleSit(RlvMessage command, CancellationToken cancellationToken)
        {
            if (!Guid.TryParse(command.Option, out var sitTarget))
            {
                return false;
            }

            if (sitTarget == Guid.Empty)
            {
                return await HandleSitGround(command, cancellationToken).ConfigureAwait(false);
            }

            if (_manager.IsRestricted(RlvRestrictionType.Sit))
            {
                return false;
            }

            var objectExists = await _queryCallbacks.ObjectExistsAsync(sitTarget, cancellationToken).ConfigureAwait(false);
            if (!objectExists)
            {
                return false;
            }

            var isCurrentlySitting = await _queryCallbacks.IsSittingAsync(cancellationToken).ConfigureAwait(false);
            if (isCurrentlySitting)
            {
                if (!_manager.CanUnsit())
                {
                    return false;
                }

                if (!_manager.CanStandTp())
                {
                    return false;
                }
            }

            await _actionCallbacks.SitAsync(sitTarget, cancellationToken).ConfigureAwait(false);
            return true;
        }

        // @tpto:<x>/<y>/<z>[;<angle>]=force (global coordinates) and @tpto:<region>/<x>/<y>/<z>[;<angle>]=force.
        // As in the reference, restrictions held by the issuer are ignored. The avatar must be able to stand up
        // (@unsit while seated). A destination under 256 m away on the ground plane is a local teleport, limited by
        // @sittp and @tplocal (3D distance); anything else is a location teleport, refused under @tploc. A region
        // destination is placed with the region's corner when the host can look it up (the reference resolves the
        // region first); otherwise it is treated as a location teleport.
        private async Task<bool> HandleTpTo(RlvMessage command, CancellationToken cancellationToken)
        {
            var isSitting = await _queryCallbacks.IsSittingAsync(cancellationToken).ConfigureAwait(false);
            if (isSitting && !_manager.CanUnsit(command.Sender))
            {
                return false;
            }

            var commandArgs = command.Option.Split([';'], StringSplitOptions.RemoveEmptyEntries);
            if (commandArgs.Length == 0)
            {
                return false;
            }

            var locationArgs = commandArgs[0].Split('/');

            if (locationArgs.Length is < 3 or > 4)
            {
                return false;
            }

            float? lookat = null;
            if (commandArgs.Length > 1)
            {
                if (!float.TryParse(commandArgs[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
                {
                    return false;
                }

                lookat = val;
            }

            if (locationArgs.Length == 3)
            {
                if (!float.TryParse(locationArgs[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x))
                {
                    return false;
                }
                if (!float.TryParse(locationArgs[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                {
                    return false;
                }
                if (!float.TryParse(locationArgs[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                {
                    return false;
                }

                if (!await CanForceTeleportToGlobalAsync(command.Sender, x, y, z, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }

                await _actionCallbacks.TpToAsync(x, y, z, null, lookat, cancellationToken).ConfigureAwait(false);
                return true;
            }
            else if (locationArgs.Length == 4)
            {
                var regionName = locationArgs[0];

                if (!float.TryParse(locationArgs[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x))
                {
                    return false;
                }
                if (!float.TryParse(locationArgs[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                {
                    return false;
                }
                if (!float.TryParse(locationArgs[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                {
                    return false;
                }

                var (resolved, originX, originY) = await _queryCallbacks.TryGetRegionOriginAsync(regionName, cancellationToken).ConfigureAwait(false);
                var permitted = resolved
                    ? await CanForceTeleportToGlobalAsync(command.Sender, originX + x, originY + y, z, cancellationToken).ConfigureAwait(false)
                    : _manager.CanTpLoc(command.Sender);
                if (!permitted)
                {
                    return false;
                }

                await _actionCallbacks.TpToAsync(x, y, z, regionName, lookat, cancellationToken).ConfigureAwait(false);
                return true;
            }

            return false;
        }

        private async Task<bool> CanForceTeleportToGlobalAsync(Guid sender, double x, double y, double z, CancellationToken cancellationToken)
        {
            var (hasPosition, currentX, currentY, currentZ) = await _queryCallbacks.TryGetGlobalPositionAsync(cancellationToken).ConfigureAwait(false);
            if (hasPosition)
            {
                var deltaX = x - currentX;
                var deltaY = y - currentY;
                var deltaZ = z - currentZ;
                var groundDistanceSquared = deltaX * deltaX + deltaY * deltaY;
                var limit = RlvPermissionsService.LocalTeleportMaxDistance;
                if (groundDistanceSquared < limit * limit)
                {
                    var distance = (float)Math.Sqrt(groundDistanceSquared + deltaZ * deltaZ);
                    return _manager.CanTeleportLocally(distance, sender);
                }
            }

            return _manager.CanTpLoc(sender);
        }
    }
}
