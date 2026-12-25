using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ObjectNotecard(Guid ObjectId, Guid ItemId, Guid AssetId, string Text, int PacketCount)
    {
        /// <summary>The notecard's LLEmbeddedItems rows; empty for a plain notecard.</summary>
        public IReadOnlyList<NotecardEmbeddedItem> Items { get; init; } = [];

        /// <summary>True when the text was recovered but its embedded-item block could not be decoded; saving is unsafe.</summary>
        public bool HasUnparsedEmbeddedItems { get; init; }

        public override string ToString()
        {
            return nameof(ObjectNotecard);
        }
    }

    public sealed record ObjectNotecardReadEvent(ObjectNotecard Notecard) : ClientEvent;
    public sealed record ObjectNotecardInsertedEvent(Guid ObjectId, Guid SourceItemId, ObjectInventoryItem Item, Guid AssetId) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public Task<ObjectNotecard> GetObjectNotecardAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "ReadNotecard", ct => GetObjectNotecardCoreAsync(objectId, itemId, ct), token);
        }

        /// <summary>
        /// Replaces an owned task notecard's text through the UpdateNotecardTaskInventory capability, then reads the new
        /// asset id back from a fresh task-inventory read. The viewer saves task notecards through the same endpoint.
        /// </summary>
        public Task<ObjectNotecard> SaveObjectNotecardAsync(Guid objectId, Guid itemId, string text, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(text);
            return Objects.RunInventoryMutationAsync(objectId, "SaveNotecard", ct => SaveObjectNotecardCoreAsync(objectId, itemId, text, ct), token);
        }

        private async Task<ObjectNotecard> SaveObjectNotecardCoreAsync(Guid objectId, Guid itemId, string text, CancellationToken token)
        {
            await Objects.EnsureCanModifyAsync(objectId, token).ConfigureAwait(false);
            var before = await ReadObjectInventoryAsync(objectId, token).ConfigureAwait(false);
            var item = before.Items.SingleOrDefault(candidate => candidate.Details.Item.Id == itemId)
                ?? throw new ObjectException("ObjectInventoryItemNotFound", objectId);
            // LLPreview::canModify: object permModify plus the item's effective PERM_MODIFY.
            if (item.Details.Item.AssetType != 7 || AllowsTaskItemPermission(item.Details, ObjectPermissionBits.Modify) == false)
            {
                throw new ObjectException("ObjectNotecardNotWritable", objectId);
            }

            // LLPreviewNotecard loads the copyable asset before editing and writes its item blocks back on save.
            IReadOnlyList<NotecardEmbeddedItem> previousItems = [];
            if (item.Details.AssetId is { } previousAssetId && previousAssetId != Guid.Empty)
            {
                var previous = await DownloadObjectNotecardAsync(objectId, item.Details, token).ConfigureAwait(false);
                var previousContents = NotecardCodec.DecodeContents(previous.Data.Span);
                if (previousContents.EmbeddedItemsUnparsed)
                {
                    throw new NotecardFormatException("NotecardEmbeddedInventoryUnparsed");
                }

                previousItems = previousContents.Items;
            }

            var asset = NotecardCodec.Encode(text, previousItems);
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            Guid assetId;
            // The task notecard is uploaded through the owning region's capability: the agent region for
            // a local object (LLPreviewNotecard::saveIfNeeded, llpreviewnotecard.cpp:520-553) and the
            // object's own region across a border (LLScriptEditorWSServer::saveNotecard,
            // llscripteditorws.cpp:1862). The local path keeps the viewer's both-grants gate.
            var owningHandle = Objects.TryGetRegionHandle(objectId, out var objectRegionHandle) ? objectRegionHandle : 0;
            var localObject = owningHandle == 0 || owningHandle == context.Movement.RegionHandle;
            var objectGrants = TryGetObjectRegionCapabilities(objectId, out var regionGrants) ? regionGrants : null;
            var useTaskCapability = objectGrants is not null
                && objectGrants.Contains("UpdateNotecardTaskInventory")
                && (localObject == false || objectGrants.Contains("UpdateNotecardAgentInventory"));
            if (useTaskCapability)
            {
                assetId = await WithObjectRegionCapabilityAsync(objectId, (grants, ct) =>
                    _services.CapabilitiesHttp!.UploadTaskNotecardAsync(grants, objectId, itemId, asset, ct), stop.Token).ConfigureAwait(false);
            }
            else
            {
                // The viewer's legacy path stores the asset and sends UpdateTaskInventory with the upload
                // transaction id in the item row (llpreviewnotecard.cpp:556-580).
                var (legacyAssetId, transactionId) = await UploadLegacyInventoryAssetAsync(7, asset, stop.Token).ConfigureAwait(false);
                var world = Objects.GetStateSnapshot(objectId);
                var wire = ToWireInventoryItem(item.Details, "ObjectNotecardSave") with { AssetId = legacyAssetId };
                var login = _login!;
                await QueueObjectPacketToRegionAsync(
                    objectId,
                    MessageId.UpdateTaskInventory,
                    SimMessages.UpdateTaskInventory(login.Agent, login.Session, world.LocalId, wire, transactionId),
                    stop.Token).ConfigureAwait(false);
                assetId = legacyAssetId;
            }
            stop.Token.ThrowIfCancellationRequested();
            var after = await ReadObjectInventoryAsync(objectId, stop.Token).ConfigureAwait(false);
            var updated = after.Items.SingleOrDefault(candidate => candidate.Details.Item.Id == itemId)
                ?? throw new ObjectException("ObjectInventoryItemNotFound", objectId);
            if (updated.Details.AssetId is not { } readback || readback != assetId)
            {
                throw new ObjectException("ObjectNotecardSaveReadbackMismatch", objectId);
            }

            var result = new ObjectNotecard(objectId, itemId, assetId, text, asset.Length) { Items = previousItems };
            _events.TryWrite(new ObjectNotecardReadEvent(result));
            return result;
        }
        private async Task<ObjectNotecard> GetObjectNotecardCoreAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            await Objects.EnsureCanReadInventoryAsync(objectId, token).ConfigureAwait(false);
            var inventory = await ReadObjectInventoryAsync(objectId, token).ConfigureAwait(false);
            var item = inventory.Items.SingleOrDefault(item => item.Details.Item.Id == itemId)
                ?? throw new ObjectException("ObjectInventoryItemNotFound", objectId);
            if (item.Details.Item.AssetType == 7 && AllowsTaskItemPermission(item.Details, ObjectPermissionBits.Copy)
                && (item.Details.AssetId ?? Guid.Empty) == Guid.Empty)
            {
                // Never saved: an empty page to write on (llpreviewnotecard.cpp:260-269)
                return new ObjectNotecard(objectId, itemId, Guid.Empty, string.Empty, 0);
            }

            var asset = await DownloadObjectNotecardAsync(objectId, item.Details, token).ConfigureAwait(false);
            var contents = NotecardCodec.DecodeContents(asset.Data.Span);
            var result = new ObjectNotecard(objectId, itemId, asset.AssetId, contents.Text, asset.PacketCount)
            {
                Items = contents.Items,
                HasUnparsedEmbeddedItems = contents.EmbeddedItemsUnparsed,
            };
            _events.TryWrite(new ObjectNotecardReadEvent(result));
            return result;
        }

        private Task<InventoryAssetData> DownloadObjectNotecardAsync(Guid objectId, InventoryItemDetails details, CancellationToken token)
        {
            const int NotecardType = 7;
            // LLPreviewNotecard::loadAsset loads any copyable notecard; ownership only matters for editing.
            if (details.Item.AssetType != NotecardType || details.Item.InventoryType != NotecardType
                || AllowsTaskItemPermission(details, ObjectPermissionBits.Copy) == false)
            {
                throw new ObjectException("OwnedCopyableTaskNotecardRequired", objectId);
            }
            var login = _login!;
            var parameters = new SimInventoryAssetParameters(login.Agent, login.Session, details.OwnerId ?? login.Agent, objectId, details.Item.Id, details.AssetId ?? Guid.Empty, NotecardType);
            return DownloadInventoryAssetAsync(parameters, NotecardCodec.MaximumAssetBytes, "AbortTaskNotecardDownload", token);
        }

        public Task<ObjectInventoryItem> InsertPersonalNotecardAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "InsertNotecard", ct => InsertPersonalNotecardCoreAsync(objectId, itemId, ct), token);
        }

        private async Task<ObjectInventoryItem> InsertPersonalNotecardCoreAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = regionStop.Token;
            await _inventoryLifecycleGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await Objects.EnsureCanModifyAsync(objectId, ct).ConfigureAwait(false);
                var before = await ReadPersonalNotecardAsync(itemId, false, ct).ConfigureAwait(false);
                if (ObjectsClient.IsCanonicalTaskInventoryText(before.Item.Name, isName: true) == false
                    || ObjectsClient.IsCanonicalTaskInventoryText(before.Item.Description, isName: false) == false)
                {
                    throw new ObjectException("PersonalNotecardInsertionMetadataUnsupported", objectId);
                }
                var inventory = await ReadObjectInventoryAsync(objectId, ct).ConfigureAwait(false);
                var existing = inventory.Items.Select(item => item.Details.Item.Id).ToHashSet();
                if (existing.Contains(itemId) == true)
                {
                    throw new ObjectException("PersonalNotecardAlreadyInTaskInventory", objectId);
                }
                var source = await DownloadPersonalNotecardAssetAsync(before, ct).ConfigureAwait(false);
                _ = NotecardCodec.Decode(source.Data.Span);
                var wire = ToWireInventoryItem(before, "PersonalNotecardInsertion") with
                {
                    FolderId = objectId,
                    AssetId = source.AssetId,
                    ThumbnailId = Guid.Empty,
                    CreationDate = checked((int)_services.Time.GetUtcNow().ToUnixTimeSeconds()),
                };
                var world = await Objects.GetStateAsync(objectId, ct).ConfigureAwait(false);
                if (world.ParentLocalId != 0)
                {
                    throw new ObjectException("PersonalNotecardInsertionRequiresWorldRoot", objectId);
                }
                var login = _login!;
                await QueueObjectPacketToRegionAsync(objectId, MessageId.UpdateTaskInventory, SimMessages.UpdateTaskInventory(login.Agent, login.Session, world.LocalId, wire), ct).ConfigureAwait(false);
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
                            throw new ObjectException("PersonalNotecardInsertionAmbiguousInspectContents", objectId);
                        }
                        if (matches is [var match])
                        {
                            var actual = ToWireInventoryItem(match.Details, "PersonalNotecardInsertion");
                            if (match.Details.IsGroupOwned == true || TaskInventoryCopyMetadataMatches(wire, actual) == false)
                            {
                                throw new ObjectException("PersonalNotecardInsertionMetadataMismatch", objectId);
                            }
                            var taskAsset = await DownloadObjectNotecardAsync(objectId, match.Details, stop.Token).ConfigureAwait(false);
                            _ = NotecardCodec.Decode(taskAsset.Data.Span);
                            var retained = await ReadPersonalNotecardAsync(itemId, false, stop.Token).ConfigureAwait(false);
                            var retainedAsset = await DownloadPersonalNotecardAssetAsync(retained, stop.Token).ConfigureAwait(false);
                            if (taskAsset.AssetId != source.AssetId || taskAsset.Data.Span.SequenceEqual(source.Data.Span) == false)
                            {
                                throw new ObjectException("PersonalNotecardInsertionTaskAssetMismatch", objectId);
                            }
                            if (retained != before || retainedAsset.AssetId != source.AssetId || retainedAsset.Data.Span.SequenceEqual(source.Data.Span) == false)
                            {
                                throw new ObjectException("PersonalNotecardInsertionSourceRetentionUnconfirmed", objectId);
                            }
                            var freshWorld = await Objects.GetStateAsync(objectId, stop.Token).ConfigureAwait(false);
                            if (freshWorld.ParentLocalId != 0)
                            {
                                throw new ObjectException("PersonalNotecardInsertionWorldRootRetentionUnconfirmed", objectId);
                            }
                            _events.TryWrite(new ObjectNotecardInsertedEvent(objectId, itemId, match, taskAsset.AssetId));
                            return match;
                        }
                        await Task.Delay(TimeSpan.FromMilliseconds(200), _services.Time, stop.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && ct.IsCancellationRequested == false)
                {
                    throw new ObjectException("PersonalNotecardInsertionTimeoutInspectContents", objectId);
                }
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }
    }
}
