using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ObjectScriptInsertionResult(Guid ObjectId, Guid SourceItemId, ObjectInventoryItem Item, Guid AssetId, ObjectScriptState State);
    public sealed record ObjectScriptInsertedEvent(ObjectScriptInsertionResult Result) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public Task<ObjectScriptInsertionResult> InsertPersonalScriptAsync(Guid objectId, Guid itemId, bool running, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "InsertScript", ct => InsertPersonalScriptCoreAsync(objectId, itemId, running, ct), token);
        }

        private async Task<ObjectScriptInsertionResult> InsertPersonalScriptCoreAsync(Guid objectId, Guid itemId, bool running, CancellationToken token)
        {
            var context = GetRegionContext();
            if (context.Grants.Contains("EventQueueGet") == false)
            {
                throw new GridException(GridErrorCode.CapabilityNotGranted);
            }
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = regionStop.Token;
            await _inventoryLifecycleGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await Objects.EnsureCanModifyAsync(objectId, ct).ConfigureAwait(false);
                var before = await ReadOwnedPersonalScriptAsync(itemId, ct).ConfigureAwait(false);
                await ReadInventoryManagementFolderAsync(before.Item.ParentId, ct).ConfigureAwait(false);
                if (ObjectsClient.IsCanonicalTaskInventoryText(before.Item.Name, isName: true) == false
                    || ObjectsClient.IsCanonicalTaskInventoryText(before.Item.Description, isName: false) == false)
                {
                    throw new ObjectException("PersonalScriptInsertionMetadataUnsupported", objectId);
                }
                var inventory = await ReadObjectInventoryAsync(objectId, ct).ConfigureAwait(false);
                var existing = inventory.Items.Select(item => item.Details.Item.Id).ToHashSet();
                if (existing.Contains(itemId) == true)
                {
                    throw new ObjectException("PersonalScriptAlreadyInTaskInventory", objectId);
                }
                var source = await GetPersonalScriptSourceAsync(itemId, ct).ConfigureAwait(false);
                var wire = ToWireInventoryItem(before, "PersonalScriptInsertion") with { FolderId = objectId, AssetId = source.AssetId, ThumbnailId = Guid.Empty };
                var world = await Objects.GetStateAsync(objectId, ct).ConfigureAwait(false);
                if (world.ParentLocalId != 0)
                {
                    throw new ObjectException("PersonalScriptInsertionRequiresWorldRoot", objectId);
                }
                var login = _login!;
                await QueueObjectPacketToRegionAsync(objectId, MessageId.RezScript, SimMessages.RezScript(login.Agent, login.Session, _activeGroup?.GroupId ?? Guid.Empty, world.LocalId, running, wire), ct).ConfigureAwait(false);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
                try
                {
                    while (true)
                    {
                        var after = await ReadObjectInventoryAsync(objectId, stop.Token).ConfigureAwait(false);
                        var matches = after.Items.Where(item => existing.Contains(item.Details.Item.Id) == false
                            && item.Details.Item.Name == before.Item.Name && item.Details.Item.Description == before.Item.Description
                            && item.Details.Item.AssetType == before.Item.AssetType && item.Details.Item.InventoryType == before.Item.InventoryType
                            && item.Details.OwnerId == login.Agent && item.Details.CreatorId == before.CreatorId).ToArray();
                        if (matches.Length > 1)
                        {
                            throw new ObjectException("PersonalScriptInsertionAmbiguousInspectContents", objectId);
                        }
                        if (matches is [var match])
                        {
                            var actual = ToWireInventoryItem(match.Details, "PersonalScriptInsertion");
                            if (match.Details.IsGroupOwned == true || TaskInventoryCopyMetadataMatches(wire, actual) == false)
                            {
                                throw new ObjectException("PersonalScriptInsertionMetadataMismatch", objectId);
                            }
                            var state = await GetObjectScriptStateAsync(objectId, match.Details.Item.Id, stop.Token).ConfigureAwait(false);
                            if (state.Running == running)
                            {
                                var taskSource = await GetObjectScriptSourceCoreAsync(objectId, match.Details.Item.Id, stop.Token).ConfigureAwait(false);
                                var retained = await ReadOwnedPersonalScriptAsync(itemId, stop.Token).ConfigureAwait(false);
                                var retainedSource = await GetPersonalScriptSourceAsync(itemId, stop.Token).ConfigureAwait(false);
                                if (taskSource.AssetId != source.AssetId || taskSource.Source != source.Source)
                                {
                                    throw new ObjectException("PersonalScriptInsertionTaskSourceMismatch", objectId);
                                }
                                if (retained != before || retainedSource.AssetId != source.AssetId || retainedSource.Source != source.Source)
                                {
                                    throw new ObjectException("PersonalScriptInsertionSourceRetentionUnconfirmed", objectId);
                                }
                                var freshWorld = await Objects.GetStateAsync(objectId, stop.Token).ConfigureAwait(false);
                                if (freshWorld.ParentLocalId != 0)
                                {
                                    throw new ObjectException("PersonalScriptInsertionWorldRootRetentionUnconfirmed", objectId);
                                }
                                var result = new ObjectScriptInsertionResult(objectId, itemId, match, taskSource.AssetId, state);
                                _events.TryWrite(new ObjectScriptInsertedEvent(result));
                                return result;
                            }
                        }
                        await Task.Delay(TimeSpan.FromMilliseconds(200), _services.Time, stop.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && ct.IsCancellationRequested == false)
                {
                    throw new ObjectException("PersonalScriptInsertionTimeoutInspectContents", objectId);
                }
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }
    }
}
