using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ObjectInventoryItemInsertedEvent(Guid ObjectId, Guid SourceItemId, ObjectInventoryItem Item) : ClientEvent;

    internal sealed partial class ClientSession
    {
        /// <summary>
        /// Inserts a personal inventory item into an owned modifiable world object's task inventory with
        /// UpdateTaskInventory and confirms it through a fresh task-inventory read. Mirrors the drop path's checks:
        /// the target must be a volume world root, calling cards and links are refused, an item being worn cannot be
        /// inserted, and the item must be owned by the agent with copy or transfer (lltooldraganddrop.cpp:2055-2145;
        /// llviewerobject.cpp:3733-3763).
        /// </summary>
        public Task<ObjectInventoryItem> InsertObjectInventoryItemAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "InsertInventoryItem", ct => InsertObjectInventoryItemCoreAsync(objectId, itemId, ct), token);
        }

        private async Task<ObjectInventoryItem> InsertObjectInventoryItemCoreAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            await Objects.EnsureCanModifyAsync(objectId, token).ConfigureAwait(false);
            var world = Objects.GetStateSnapshot(objectId);
            if (world.ParentLocalId != 0)
            {
                throw new ObjectException("TaskInventoryInsertionRequiresWorldRoot", objectId);
            }
            if (world.Pcode is not null and not 9)
            {
                throw new ObjectException("TaskInventoryInsertionRequiresVolume", objectId);
            }

            var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, token).ConfigureAwait(false);
            if (details.OwnerId != AgentId)
            {
                throw new ObjectException("PersonalInventoryItemRequired", objectId);
            }
            if (details.Item.InventoryType == 2)
            {
                // Calling cards in objects are disabled by the drag-and-drop path (lltooldraganddrop.cpp:2112-2115).
                throw new ObjectException("CallingCardTaskInsertionUnsupported", objectId);
            }
            if (details.Item.AssetType is 24 or 25)
            {
                throw new ObjectException("TaskInventoryLinkInsertionUnsupported", objectId);
            }
            if (details.OwnerMask is not { } ownerMask
                || (ownerMask & ((uint)ObjectPermissionBits.Copy | (uint)ObjectPermissionBits.Transfer)) == 0)
            {
                throw new ObjectException("PersonalInventoryItemNotTransferable", objectId);
            }
            if (details.Item.AssetType == 6 && FindAttachedLocalId(itemId) is not null)
            {
                throw new ObjectException("WornItemTaskInsertionUnsupported", objectId);
            }
            if (details.Item.AssetType is 5 or 13)
            {
                var outfit = await FetchCurrentOutfitAsync(token).ConfigureAwait(false);
                if (outfit.Links.Any(link => link.IsFolderLink == false && link.TargetId == itemId) == true)
                {
                    throw new ObjectException("WornItemTaskInsertionUnsupported", objectId);
                }
            }

            var inventory = await ReadObjectInventoryAsync(objectId, token).ConfigureAwait(false);
            if (inventory.Items.Any(item => item.Details.Item.Id == itemId) == true)
            {
                throw new ObjectException("PersonalInventoryItemAlreadyInTaskInventory", objectId);
            }

            var existing = inventory.Items.Select(item => item.Details.Item.Id).ToHashSet();
            var wire = ToWireInventoryItem(details, "TaskInventoryInsertion") with { FolderId = objectId };
            var login = _login!;
            await QueueObjectPacketToRegionAsync(
                objectId,
                MessageId.UpdateTaskInventory,
                SimMessages.UpdateTaskInventory(login.Agent, login.Session, world.LocalId, wire),
                token).ConfigureAwait(false);

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var after = await ReadObjectInventoryAsync(objectId, stop.Token).ConfigureAwait(false);
                    // The simulator may assign the copied task item a new UUID; match the inserted row by the
                    // metadata the viewer would show rather than by the personal item id.
                    var matches = after.Items.Where(item => item.Details.Item.Id != itemId
                        && existing.Contains(item.Details.Item.Id) == false
                        && TaskCopyNameMatches(details.Item.Name, item.Details.Item.Name)
                        && TaskCopyDescriptionMatches(details.Item.Description, item.Details.Item.Description)
                        && item.Details.Item.AssetType == details.Item.AssetType
                        && item.Details.Item.InventoryType == details.Item.InventoryType
                        && item.Details.OwnerId == AgentId
                        && item.Details.CreatorId == details.CreatorId).ToArray();
                    if (matches.Length > 1)
                    {
                        throw new ObjectException("TaskInventoryInsertionAmbiguous", objectId);
                    }
                    if (matches is [var match])
                    {
                        var actual = ToWireInventoryItem(match.Details, "TaskInventoryInsertion");
                        if (match.Details.IsGroupOwned == true || TaskInventoryCopyMetadataMatches(wire, actual) == false)
                        {
                            throw new ObjectException("TaskInventoryInsertionReadbackMismatch", objectId)
                            {
                                Detail = match.Details.IsGroupOwned == true ? "group owned" : DescribeInventoryDifferences(wire, actual),
                            };
                        }
                        if ((ownerMask & (uint)ObjectPermissionBits.Copy) == 0)
                        {
                            // The grid moved it; the official viewer drops it from the inventory here as well (lltooldraganddrop.cpp:2028-2036)
                            _events.TryWrite(new InventoryItemRemovedEvent(itemId));
                        }

                        _events.TryWrite(new ObjectInventoryItemInsertedEvent(objectId, itemId, match));
                        return match;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), _services.Time, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new ObjectException("TaskInventoryInsertionReadbackTimeout", objectId);
            }
        }
    }
}
