using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record PersonalScriptCreatedEvent(InventoryItem Item) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public Task<InventoryItem> CreatePersonalScriptAsync(Guid folderId, string name, string description, CancellationToken token)
        {
            const byte ScriptType = 10;
            return CreatePersonalInventoryItemAsync(folderId, name, description, ScriptType, token);
        }

        private async Task<InventoryItem> CreatePersonalInventoryItemAsync(Guid folderId, string name, string description, byte type, CancellationToken token)
        {
            var operation = type == 10 ? "PersonalScript" : "Notecard";
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = stop.Token;
            await _inventoryLifecycleGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await ReadInventoryManagementFolderAsync(folderId, ct).ConfigureAwait(false);
                var (callbackId, reply) = RegisterInventoryItemCallback();
                try
                {
                    var login = _login!;
                    var body = SimMessages.CreateInventoryItem(login.Agent, login.Session, callbackId, folderId, name, description, type, type);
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
