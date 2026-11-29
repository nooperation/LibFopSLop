using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ObjectInventoryItemRemovedEvent(Guid ObjectId, Guid ItemId, short InventorySerial) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public Task<ObjectInventorySnapshot> RemoveObjectInventoryItemAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "RemoveInventoryItem", ct => RemoveObjectInventoryItemCoreAsync(objectId, itemId, ct), token);
        }

        private async Task<ObjectInventorySnapshot> RemoveObjectInventoryItemCoreAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            await Objects.EnsureCanModifyAsync(objectId, token).ConfigureAwait(false);
            var baseline = await ReadObjectInventoryAsync(objectId, token).ConfigureAwait(false);
            if (baseline.Items.Any(item => item.Details.Item.Id == itemId) == false)
            {
                throw new ObjectException("ObjectInventoryItemNotFound", objectId);
            }

            var state = await Objects.GetStateAsync(objectId, token).ConfigureAwait(false);
            var login = _login!;
            await QueueObjectPacketToRegionAsync(objectId, MessageId.RemoveTaskInventory, SimMessages.RemoveTaskInventory(login.Agent, login.Session, state.LocalId, itemId), token).ConfigureAwait(false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var inventory = await ReadObjectInventoryAsync(objectId, stop.Token).ConfigureAwait(false);
                    if (inventory.Items.Any(item => item.Details.Item.Id == itemId) == false)
                    {
                        _events.TryWrite(new ObjectInventoryItemRemovedEvent(objectId, itemId, inventory.Serial));
                        return inventory;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), _services.Time, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new ObjectException("ObjectInventoryRemovalReadbackTimeout", objectId);
            }
        }
    }
}
