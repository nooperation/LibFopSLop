using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        public Task<WorldObjectSnapshot> RezInventoryObjectAsync(Guid itemId, InventoryObjectPlacement placement, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync<WorldObjectSnapshot>(null, "RezInventory", ct => RezInventoryObjectCoreAsync(itemId, placement, ct), token);
        }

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
                    || details.OwnerMask is not { } ownerMask
                    || (ownerMask & (uint)ObjectPermissionBits.Copy) == 0)
                {
                    throw new ObjectException("OwnedCopyablePersonalInventoryObjectRequired");
                }
                if (placement.RegionHandle != 0 && _neighbors.ContainsKey(placement.RegionHandle) == false
                    && placement.RegionHandle != (_login?.RegionHandle ?? 0))
                {
                    throw new ObjectException("RezInventoryRegionUnavailable");
                }
                await ReadInventoryManagementFolderAsync(details.Item.ParentId, ct).ConfigureAwait(false);
                var flags = unchecked((uint)RequireInventoryWireField(details.Item.Flags, "InventoryObjectRez", "Flags"));
                if ((flags & CoalescedObjectFlag) != 0)
                {
                    throw new ObjectException("CoalescedInventoryObjectRezUnsupported");
                }
                var item = ToWireInventoryItem(details, "InventoryObjectRez");
                var world = await Objects.RezInventoryWithinMutationAsync(item, placement, ct).ConfigureAwait(false);
                var retained = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, ct).ConfigureAwait(false);
                if (retained.OwnerId != AgentId || retained.Item.ParentId != item.FolderId || retained.Item.Name != item.Name)
                {
                    throw new ObjectException("InventoryObjectRezOriginalRetentionUnconfirmed", world.Id);
                }
                _events.TryWrite(new InventoryObjectRezzedEvent(itemId, world.Id, world.Properties?.ItemId == itemId));
                return world;
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }
    }
}
