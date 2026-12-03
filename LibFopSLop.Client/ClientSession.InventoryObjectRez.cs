namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int TrashFolderType = 14;

        public Task<WorldObjectSnapshot> RezInventoryObjectAsync(Guid itemId, InventoryObjectPlacement placement, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync<WorldObjectSnapshot>(null, "RezInventory", ct => RezInventoryObjectCoreAsync(itemId, placement, ct), token);
        }

        /// <summary>Rezzes a personal inventory object from the viewer's drag-and-drop rules.</summary>
        private async Task<WorldObjectSnapshot> RezInventoryObjectCoreAsync(Guid itemId, InventoryObjectPlacement placement, CancellationToken token)
        {
            const uint CoalescedObjectFlag = 0x200000;
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = stop.Token;
            await _inventoryLifecycleGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, ct).ConfigureAwait(false);
                if (details.OwnerId != AgentId
                    || details.IsGroupOwned == true
                    || details.Item.AssetType != 6
                    || details.Item.InventoryType != 6
                    || details.OwnerMask is not { } ownerMask)
                {
                    throw new ObjectException("OwnedPersonalInventoryObjectRequired");
                }
                if (placement.RegionHandle != 0 && _neighbors.ContainsKey(placement.RegionHandle) == false
                    && placement.RegionHandle != (_login?.RegionHandle ?? 0))
                {
                    throw new ObjectException("RezInventoryRegionUnavailable");
                }

                // Non-copyable and Trash items are removed by the simulator; everything else keeps its original.
                var inTrash = IsPersonalInventoryFolderInTrash(details.Item.ParentId);
                var removeItem = (ownerMask & (uint)ObjectPermissionBits.Copy) == 0 || inTrash;
                await ReadInventoryManagementFolderAsync(details.Item.ParentId, ct, inTrash ? GetTrashId() : null).ConfigureAwait(false);
                var flags = unchecked((uint)RequireInventoryWireField(details.Item.Flags, "InventoryObjectRez", "Flags"));
                if ((flags & CoalescedObjectFlag) != 0)
                {
                    throw new ObjectException("CoalescedInventoryObjectRezUnsupported");
                }
                var item = ToWireInventoryItem(details, "InventoryObjectRez");
                var creatorFallback = details.CreatorId is null || details.CreatorId == Guid.Empty;
                var world = await Objects
                    .RezInventoryWithinMutationAsync(item, placement, removeItem, ct, verifyCreator: creatorFallback == false)
                    .ConfigureAwait(false);
                if (removeItem == false)
                {
                    var retained = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, ct).ConfigureAwait(false);
                    if (retained.OwnerId != AgentId || retained.Item.ParentId != item.FolderId || retained.Item.Name != item.Name)
                    {
                        throw new ObjectException("InventoryObjectRezOriginalRetentionUnconfirmed", world.Id);
                    }
                }

                _events.TryWrite(new InventoryObjectRezzedEvent(itemId, world.Id, world.Properties?.ItemId == itemId)
                {
                    RemovedFromInventory = removeItem,
                });
                return world;
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }

        /// <summary>
        /// Rezzes an object embedded in a notecard. The embedded item's permission slam is supplied by the caller because
        /// it comes from the notecard asset (lltooldraganddrop.cpp:1925-1978).
        /// </summary>
        public Task<WorldObjectSnapshot> RezFromNotecardAsync(
            Guid notecardItemId,
            Guid objectId,
            Guid itemId,
            uint itemFlags,
            uint groupMask,
            uint everyoneMask,
            uint nextOwnerMask,
            InventoryObjectPlacement placement,
            CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(notecardItemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return Objects.RunMutationAsync<WorldObjectSnapshot>(null, "RezFromNotecard", async ct =>
            {
                var context = GetRegionContext();
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, context.Token);
                if (placement.RegionHandle != 0 && _neighbors.ContainsKey(placement.RegionHandle) == false
                    && placement.RegionHandle != (_login?.RegionHandle ?? 0))
                {
                    throw new ObjectException("RezInventoryRegionUnavailable");
                }

                var world = await Objects.RezFromNotecardWithinMutationAsync(
                    notecardItemId,
                    objectId,
                    itemId,
                    itemFlags,
                    groupMask,
                    everyoneMask,
                    nextOwnerMask,
                    placement,
                    stop.Token).ConfigureAwait(false);
                _events.TryWrite(new InventoryObjectRezzedEvent(itemId, world.Id, world.Properties?.ItemId == itemId));
                return world;
            }, token);
        }

        /// <summary>
        /// Rezzes an item from an object's task inventory. The viewer requires a copyable, transferable item and
        /// sends the source object id in FromTaskID (lltooldraganddrop.cpp:1902,3204-3217).
        /// </summary>
        public Task<WorldObjectSnapshot> RezTaskInventoryObjectAsync(Guid objectId, Guid itemId, InventoryObjectPlacement placement, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return Objects.RunInventoryMutationAsync<WorldObjectSnapshot>(objectId, "RezTaskInventory", ct => RezTaskInventoryObjectCoreAsync(objectId, itemId, placement, ct), token);
        }

        private async Task<WorldObjectSnapshot> RezTaskInventoryObjectCoreAsync(Guid objectId, Guid itemId, InventoryObjectPlacement placement, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = stop.Token;
            await _inventoryLifecycleGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await Objects.EnsureCanReadInventoryAsync(objectId, ct).ConfigureAwait(false);
                if (placement.RegionHandle != 0 && _neighbors.ContainsKey(placement.RegionHandle) == false
                    && placement.RegionHandle != (_login?.RegionHandle ?? 0))
                {
                    throw new ObjectException("RezInventoryRegionUnavailable");
                }

                var inventory = await ReadObjectInventoryAsync(objectId, ct).ConfigureAwait(false);
                var entry = inventory.Items.SingleOrDefault(item => item.Details.Item.Id == itemId)
                    ?? throw new ObjectException("TaskInventoryItemNotFound", objectId);
                var details = entry.Details;
                if (details.OwnerMask is not { } ownerMask
                    || (ownerMask & (uint)ObjectPermissionBits.Copy) == 0
                    || (ownerMask & (uint)ObjectPermissionBits.Transfer) == 0)
                {
                    throw new ObjectException("TaskInventoryItemNotCopyableTransferable", objectId);
                }

                var wire = ToWireInventoryItem(details, "TaskInventoryRez");
                var world = await Objects.RezTaskInventoryWithinMutationAsync(objectId, wire, placement, ct).ConfigureAwait(false);
                _events.TryWrite(new InventoryObjectRezzedEvent(itemId, world.Id, world.Properties?.ItemId == itemId));
                return world;
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }

        /// <summary>
        /// Walks the login skeleton to see whether a folder is inside Trash; LLToolDragAndDrop uses
        /// <c>isObjectDescendentOf</c> on the item's folder for the same decision.
        /// </summary>
        private bool IsPersonalInventoryFolderInTrash(Guid folderId)
        {
            var inventory = _login?.Inventory;
            if (inventory is null || folderId == Guid.Empty)
            {
                return false;
            }

            var byId = inventory.Folders.ToDictionary(folder => folder.Id);
            var trash = inventory.Folders.FirstOrDefault(folder => folder.PreferredType == TrashFolderType && folder.ParentId == inventory.RootId);
            if (trash is null)
            {
                return false;
            }

            var current = folderId;
            var visited = new HashSet<Guid>();
            while (visited.Add(current) == true && byId.TryGetValue(current, out var folder))
            {
                if (folder.Id == trash.Id)
                {
                    return true;
                }

                current = folder.ParentId;
            }

            return false;
        }
    }
}
