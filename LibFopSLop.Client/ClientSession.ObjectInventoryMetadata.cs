using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ObjectInventoryItemMetadataChangedEvent(Guid ObjectId, Guid ItemId, short InventorySerial, InventoryItem Previous, InventoryItem Item) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public Task<ObjectInventoryItem> UpdateObjectInventoryMetadataAsync(Guid objectId, Guid itemId, string? name, string? description, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "UpdateInventoryMetadata", ct => UpdateObjectInventoryMetadataCoreAsync(objectId, itemId, name, description, ct), token);
        }

        private async Task<ObjectInventoryItem> UpdateObjectInventoryMetadataCoreAsync(Guid objectId, Guid itemId, string? name, string? description, CancellationToken token)
        {
            await Objects.EnsureCanModifyAsync(objectId, token).ConfigureAwait(false);
            var inventory = await ReadObjectInventoryAsync(objectId, token).ConfigureAwait(false);
            var original = inventory.Items.SingleOrDefault(item => item.Details.Item.Id == itemId)
                ?? throw new ObjectException("ObjectInventoryItemNotFound", objectId);
            var details = original.Details;
            if (details.OwnerId != AgentId || details.IsGroupOwned == true || details.OwnerMask is not { } mask || (mask & (uint)ObjectPermissionBits.Modify) == 0)
            {
                throw new ObjectException("OwnedModifiableTaskInventoryItemRequired", objectId);
            }
            if (details.Item.AssetType is 24 or 25)
            {
                throw new ObjectException("TaskInventoryLinkMetadataUnsupported", objectId);
            }
            var newName = name ?? details.Item.Name;
            var newDescription = description ?? details.Item.Description;
            if (ObjectsClient.IsCanonicalTaskInventoryText(newName, isName: true) == false || ObjectsClient.IsCanonicalTaskInventoryText(newDescription, isName: false) == false)
            {
                throw new ObjectException("TaskInventoryMetadataContainsUnsupportedText", objectId);
            }
            if (newName == details.Item.Name && newDescription == details.Item.Description)
            {
                return original;
            }
            var expected = ToWireInventoryItem(details, "TaskInventoryMetadata") with { Name = newName, Description = newDescription };
            var state = await Objects.GetStateAsync(objectId, token).ConfigureAwait(false);
            var login = _login!;
            await QueueObjectPacketToRegionAsync(objectId, MessageId.UpdateTaskInventory, SimMessages.UpdateTaskInventory(login.Agent, login.Session, state.LocalId, expected), token).ConfigureAwait(false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var readback = await ReadObjectInventoryAsync(objectId, stop.Token).ConfigureAwait(false);
                    var result = readback.Items.SingleOrDefault(item => item.Details.Item.Id == itemId)
                        ?? throw new ObjectException("TaskInventoryMetadataItemDisappeared", objectId);
                    if (result.Details.Item.Name == newName && result.Details.Item.Description == newDescription)
                    {
                        var actual = ToWireInventoryItem(result.Details, "TaskInventoryMetadata");
                        if ((expected.AssetId != Guid.Empty && actual.AssetId != expected.AssetId)
                            || (actual with { AssetId = expected.AssetId }) != expected
                            || (original.Running is { } running && result.Running != running))
                        {
                            throw new ObjectException("TaskInventoryMetadataPreservationUnconfirmed", objectId);
                        }
                        _events.TryWrite(new ObjectInventoryItemMetadataChangedEvent(objectId, itemId, readback.Serial, details.Item, result.Details.Item));
                        return result;
                    }
                    await Task.Delay(TimeSpan.FromMilliseconds(200), _services.Time, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new ObjectException("TaskInventoryMetadataReadbackTimeout", objectId);
            }
        }
    }
}
