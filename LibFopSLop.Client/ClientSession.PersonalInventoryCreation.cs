using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record PersonalScriptCreatedEvent(InventoryItem Item) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public Task<InventoryItem> CreatePersonalScriptAsync(Guid folderId, string name, string description, CancellationToken token, uint nextOwnerMask = 0x7FFFFFFF)
        {
            const byte ScriptAssetType = 10;
            const byte ScriptInventoryType = 10;
            return CreatePersonalInventoryItemAsync(folderId, name, description, ScriptAssetType, ScriptInventoryType, token, nextOwnerMask: nextOwnerMask);
        }

        public Task<InventoryItem> CreatePersonalGestureAsync(Guid folderId, string name, string description, CancellationToken token, uint nextOwnerMask = 0x7FFFFFFF)
        {
            const byte GestureAssetType = 21;
            // The grid refuses a gesture asset in any other inventory type: AT_GESTURE is 21, IT_GESTURE is 20.
            const byte GestureInventoryType = 20;
            return CreatePersonalInventoryItemAsync(folderId, name, description, GestureAssetType, GestureInventoryType, token, nextOwnerMask: nextOwnerMask);
        }
        public Task<InventoryItem> CreateGenericInventoryItemAsync(
            Guid folderId,
            string name,
            string description,
            byte assetType,
            byte inventoryType,
            Guid? transactionId,
            uint nextOwnerMask,
            byte inventorySubtype,
            CancellationToken token)
        {
            return CreatePersonalInventoryItemAsync(folderId, name, description, assetType, inventoryType, token, readContent: false, transactionId, nextOwnerMask, inventorySubtype);
        }

        private async Task<InventoryItem> CreatePersonalInventoryItemAsync(
            Guid folderId,
            string name,
            string description,
            byte type,
            byte inventoryType,
            CancellationToken token,
            bool readContent = true,
            Guid? transactionId = null,
            uint nextOwnerMask = 0x7FFFFFFF,
            byte inventorySubtype = 0)
        {
            name = InventoryNames.Corrected(name);
            description = InventoryNames.Corrected(description);
            var operation = type switch { 10 => "PersonalScript", 21 => "PersonalGesture", 56 => "PersonalSettings", 57 => "PersonalMaterial", _ => "Notecard" };
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = stop.Token;
            await _inventoryLifecycleGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await ReadInventoryDestinationAsync(folderId, type, ct).ConfigureAwait(false);
                var (callbackId, reply) = RegisterInventoryItemCallback();
                try
                {
                    var login = _login!;
                    var body = SimMessages.CreateInventoryItem(
                        login.Agent,
                        login.Session,
                        callbackId,
                        folderId,
                        name,
                        description,
                        type,
                        inventoryType,
                        transactionId,
                        nextOwnerMask,
                        inventorySubtype);
                    await QueueOutfitPacketAsync(new OutfitPacket(MessageId.CreateInventoryItem, body), ct).ConfigureAwait(false);
                    InventoryCopyReply created;
                    try
                    {
                        created = await reply.Task.WaitAsync(s_inventoryWriteTimeout, _services.Time, ct).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        throw new TimeoutException($"The simulator did not confirm {operation} creation. Inspect the destination before retrying.");
                    }
                    if (created.FolderId != folderId)
                    {
                        throw new InvalidOperationException(operation + "CreationFolderMismatch");
                    }

                    var item = await ReadBackInventoryParentAsync(created.ItemId, folderId, ct).ConfigureAwait(false);
                    if (readContent == false || type is 21 or 56 or 57)
                    {
                        // A new gesture or material item has no asset until the editor saves one, so only the item is verified.
                        if (item.Name != name || item.Description != description)
                        {
                            throw new InvalidOperationException(operation + "CreationReadbackMismatch");
                        }

                        return item;
                    }

                    var details = type == 10
                        ? await ReadOwnedPersonalScriptAsync(item.Id, ct).ConfigureAwait(false)
                        : await ReadPersonalNotecardAsync(item.Id, false, ct).ConfigureAwait(false);
                    if (item.Name != name || item.Description != description || details.Item.ParentId != folderId || (type == 10 && details.Item != item))
                    {
                        throw new InvalidOperationException(operation + "CreationReadbackMismatch");
                    }
                    if (type == 10)
                    {
                        _events.TryWrite(new PersonalScriptCreatedEvent(details.Item));
                    }
                    return details.Item;
                }
                finally
                {
                    _inventoryCopies.TryRemove(callbackId, out _);
                }
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }
    }
}
