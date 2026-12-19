using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record PersonalNotecard(Guid ItemId, Guid AssetId, string Text, int PacketCount)
    {
        /// <summary>The notecard's LLEmbeddedItems rows; empty for a plain notecard.</summary>
        public IReadOnlyList<NotecardEmbeddedItem> Items { get; init; } = [];

        /// <summary>True when the text was recovered but its embedded-item block could not be decoded; saving is unsafe.</summary>
        public bool HasUnparsedEmbeddedItems { get; init; }

        public override string ToString()
        {
            return nameof(PersonalNotecard);
        }
    }

    public sealed record PersonalNotecardSavedEvent(Guid ItemId, Guid AssetId) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private const int GestureAssetType = 21;
        private readonly SemaphoreSlim _notecardGate = new(1, 1);

        public Task<InventoryItem> CreatePersonalNotecardAsync(Guid folderId, string name, string description, CancellationToken token, uint nextOwnerMask = 0x7FFFFFFF)
        {
            const byte NotecardType = 7;
            return CreatePersonalInventoryItemAsync(folderId, name, description, NotecardType, NotecardType, token, nextOwnerMask: nextOwnerMask);
        }

        public async Task<Guid> SavePersonalNotecardAsync(Guid itemId, byte[] asset, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _notecardGate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var before = await ReadPersonalNotecardAsync(itemId, true, stop.Token).ConfigureAwait(false);
                // A freshly created notecard has no asset yet. Its first save uploads one, so an
                // absent or empty asset id is expected rather than unavailable.
                var previousAssetId = before.AssetId ?? Guid.Empty;
                IReadOnlyList<NotecardEmbeddedItem> previousItems = [];
                if (previousAssetId != Guid.Empty)
                {
                    var previous = await DownloadPersonalNotecardAssetAsync(before, stop.Token).ConfigureAwait(false);
                    var previousContents = NotecardCodec.DecodeContents(previous.Data.Span);
                    if (previousContents.EmbeddedItemsUnparsed)
                    {
                        throw new NotecardFormatException("NotecardEmbeddedInventoryUnparsed");
                    }

                    previousItems = previousContents.Items;
                }
                // The viewer's editor writes its embedded item blocks back on save (llviewertexteditor.cpp:1393-1410).
                var contents = NotecardCodec.DecodeContents(asset);
                var upload = contents.Items.Count == 0 && previousItems.Count > 0
                    ? NotecardCodec.Encode(contents.Text, previousItems)
                    : asset;
                // The viewer uses the capability only when both notecard grants exist and otherwise stores
                // through the legacy asset system (llpreviewnotecard.cpp:520-580).
                var assetId = context.Grants.Contains("UpdateNotecardAgentInventory")
                    && context.Grants.Contains("UpdateNotecardTaskInventory")
                    ? await _services.CapabilitiesHttp!.UploadPersonalNotecardAsync(context.Grants, itemId, upload, stop.Token).ConfigureAwait(false)
                    : await SaveLegacyPersonalAssetAsync(7, itemId, upload, stop.Token).ConfigureAwait(false);
                var after = await ReadPersonalNotecardAsync(itemId, true, stop.Token).ConfigureAwait(false);
                if (after.AssetId != assetId || after.Item.ParentId != before.Item.ParentId)
                {
                    throw new InvalidOperationException("NotecardSaveReadbackMismatch");
                }
                _events.TryWrite(new PersonalNotecardSavedEvent(itemId, assetId));
                return assetId;
            }
            finally
            {
                _notecardGate.Release();
            }
        }

        private async Task<Guid> SaveLegacyPersonalAssetAsync(byte assetType, Guid itemId, ReadOnlyMemory<byte> asset, CancellationToken token)
        {
            var (assetId, transactionId) = await UploadLegacyInventoryAssetAsync(assetType, asset, token).ConfigureAwait(false);
            // LLViewerInventoryItem::updateServer replaces asset_id with hash_id (the upload transaction id).
            var patch = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["hash_id"] = new LlsdXml.Scalar<Guid>(transactionId),
            })));
            await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Patch, token, patch, LlsdXml.MediaType, $"item/{itemId:D}").ConfigureAwait(false);
            return assetId;
        }

        /// <summary>
        /// Replaces an owned personal gesture item's asset and confirms the new asset id by reading the item back. The
        /// capability path requires both gesture grants; otherwise the asset is stored through the legacy system and
        /// applied with the upload transaction's hash_id, as the viewer's legacy branch does. An active gesture is
        /// re-sent with the new asset.
        /// </summary>
        public async Task<Guid> SavePersonalGestureAsync(Guid itemId, GestureFile gesture, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(gesture);
            return await SavePersonalGestureAssetAsync(itemId, GestureCodec.Encode(gesture), token).ConfigureAwait(false);
        }

        /// <summary>Reads an owned personal gesture item's raw asset bytes without decoding them.</summary>
        public async Task<(Guid AssetId, byte[] Asset)> GetPersonalGestureAssetAsync(Guid itemId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _notecardGate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var details = await ReadOwnedGestureAsync(itemId, stop.Token).ConfigureAwait(false);
                var parameters = new SimInventoryAssetParameters(_login!.Agent, _login.Session, _login.Agent, Guid.Empty, details.Item.Id, details.AssetId!.Value, GestureAssetType);
                var asset = await DownloadInventoryAssetAsync(parameters, GestureCodec.MaximumAssetBytes, "AbortGestureDownload", stop.Token).ConfigureAwait(false);
                return (asset.AssetId, asset.Data.ToArray());
            }
            finally
            {
                _notecardGate.Release();
            }
        }

        /// <summary>Uploads raw gesture asset bytes to an owned personal gesture item, for exact restores or external encoders.</summary>
        public async Task<Guid> SavePersonalGestureAssetAsync(Guid itemId, ReadOnlyMemory<byte> asset, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _notecardGate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                _ = await ReadOwnedGestureAsync(itemId, stop.Token).ConfigureAwait(false);
                var assetId = context.Grants.Contains("UpdateGestureAgentInventory")
                    && context.Grants.Contains("UpdateGestureTaskInventory")
                    ? await _services.CapabilitiesHttp!.UploadGestureAgentAsync(context.Grants, itemId, asset, stop.Token).ConfigureAwait(false)
                    : await SaveLegacyPersonalAssetAsync(GestureAssetType, itemId, asset, stop.Token).ConfigureAwait(false);
                var after = await ReadOwnedGestureAsync(itemId, stop.Token).ConfigureAwait(false);
                if (after.AssetId != assetId)
                {
                    throw new InvalidOperationException("GestureSaveReadbackMismatch");
                }

                await ReactivateSavedGestureAsync(itemId, assetId, stop.Token).ConfigureAwait(false);
                return assetId;
            }
            finally
            {
                _notecardGate.Release();
            }
        }
        /// <summary>Reads an owned personal gesture item's asset and entries.</summary>
        public async Task<(Guid AssetId, GestureFile Gesture)> GetPersonalGestureAsync(Guid itemId, CancellationToken token)
        {
            var result = await GetPersonalGestureItemAsync(itemId, token).ConfigureAwait(false);
            return (result.AssetId, result.Gesture);
        }

        /// <summary>Reads an owned personal gesture's item metadata, asset id and parsed entries.</summary>
        public async Task<(InventoryItem Item, Guid AssetId, GestureFile Gesture)> GetPersonalGestureItemAsync(Guid itemId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _notecardGate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var details = await ReadOwnedGestureAsync(itemId, stop.Token).ConfigureAwait(false);
                var parameters = new SimInventoryAssetParameters(_login!.Agent, _login.Session, _login.Agent, Guid.Empty, details.Item.Id, details.AssetId!.Value, GestureAssetType);
                var asset = await DownloadInventoryAssetAsync(parameters, GestureCodec.MaximumAssetBytes, "AbortGestureDownload", stop.Token).ConfigureAwait(false);
                return (details.Item, asset.AssetId, GestureCodec.Decode(asset.Data.Span));
            }
            finally
            {
                _notecardGate.Release();
            }
        }

        private async Task<InventoryItemDetails> ReadOwnedGestureAsync(Guid itemId, CancellationToken token)
        {
            var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, token).ConfigureAwait(false);
            if (details.Item.AssetType != GestureAssetType || details.OwnerId != AgentId || details.AssetId is not { } assetId || assetId == Guid.Empty)
            {
                throw new InvalidOperationException("GestureItemNotWritable");
            }

            return details;
        }
        public async Task<PersonalNotecard> GetPersonalNotecardAsync(Guid itemId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _notecardGate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var details = await ReadPersonalNotecardAsync(itemId, false, stop.Token).ConfigureAwait(false);
                if (details.AssetId is not { } assetId || assetId == Guid.Empty)
                {
                    // The item exists but has never been saved. The editor opens an empty notecard
                    // and its first save creates the asset.
                    return new PersonalNotecard(itemId, Guid.Empty, string.Empty, 0);
                }

                var asset = await DownloadPersonalNotecardAssetAsync(details, stop.Token).ConfigureAwait(false);
                var contents = NotecardCodec.DecodeContents(asset.Data.Span);
                return new PersonalNotecard(itemId, asset.AssetId, contents.Text, asset.PacketCount)
                {
                    Items = contents.Items,
                    HasUnparsedEmbeddedItems = contents.EmbeddedItemsUnparsed,
                };
            }
            finally
            {
                _notecardGate.Release();
            }
        }

        /// <summary>Reads an owned personal notecard's raw asset bytes, including any embedded-item block.</summary>
        public async Task<byte[]> GetPersonalNotecardAssetAsync(Guid itemId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _notecardGate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var details = await ReadPersonalNotecardAsync(itemId, false, stop.Token).ConfigureAwait(false);
                if (details.AssetId is not { } assetId || assetId == Guid.Empty)
                {
                    throw new InvalidOperationException("NotecardAssetUnavailable");
                }

                var asset = await DownloadPersonalNotecardAssetAsync(details, stop.Token).ConfigureAwait(false);
                return asset.Data.ToArray();
            }
            finally
            {
                _notecardGate.Release();
            }
        }

        private Task<InventoryAssetData> DownloadPersonalNotecardAssetAsync(InventoryItemDetails details, CancellationToken token)
        {
            if (details.AssetId is not { } assetId || assetId == Guid.Empty)
            {
                throw new InvalidOperationException("NotecardAssetUnavailable");
            }
            const int NotecardAssetType = 7;
            var parameters = new SimInventoryAssetParameters(_login!.Agent, _login.Session, _login.Agent, Guid.Empty, details.Item.Id, assetId, NotecardAssetType);
            return DownloadInventoryAssetAsync(parameters, NotecardCodec.MaximumAssetBytes, "AbortNotecardDownload", token);
        }

        private async Task<InventoryItemDetails> ReadPersonalNotecardAsync(Guid itemId, bool modify, CancellationToken token)
        {
            var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, token).ConfigureAwait(false);
            await ReadInventoryManagementFolderAsync(details.Item.ParentId, token).ConfigureAwait(false);
            if ((details.Item.AssetType != 7 && details.AssetTypeName != "notecard")
                || (details.Item.InventoryType != 7 && details.InventoryTypeName != "notecard")
                || details.OwnerId != AgentId
                || details.IsGroupOwned == true
                || details.OwnerMask is not { } mask
                || (mask & (uint)ObjectPermissionBits.Copy) == 0
                || (modify == true && (mask & (uint)ObjectPermissionBits.Modify) == 0))
            {
                throw new InvalidOperationException("OwnedCopyablePersonalNotecardRequired");
            }
            return details;
        }

        public async Task DeleteTrashedInventoryItemAsync(Guid itemId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _inventoryLifecycleGate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, stop.Token).ConfigureAwait(false);
                var trashId = GetTrashId();
                if (details.Item.ParentId != trashId || details.OwnerId != AgentId)
                {
                    throw new InvalidOperationException("OwnedTrashedBaseItemRequired");
                }
                await ReadInventoryManagementFolderAsync(trashId, stop.Token, trashId).ConfigureAwait(false);
                await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Delete, stop.Token, null, null, $"item/{itemId:D}").ConfigureAwait(false);
                var after = await FetchInventoryFolderAsync(trashId, InventorySource.Personal, stop.Token).ConfigureAwait(false);
                if (after.Items.Any(item => item.Id == itemId) == true || after.Links.Any(link => link.Id == itemId) == true)
                {
                    throw new InvalidOperationException("TrashedItemDeletionUnconfirmed");
                }
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }

        /// <summary>
        /// Purges a folder already inside Trash with everything below it: AIS DELETE category/{id}, the viewer's
        /// remove_inventory_category / AISAPI::RemoveCategory (llaisapi.cpp). Confirms the parent no longer lists it.
        /// </summary>
        public async Task DeleteTrashedInventoryFolderAsync(Guid folderId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _inventoryLifecycleGate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var trashId = GetTrashId();
                if (folderId == trashId)
                {
                    throw new InvalidOperationException("TrashedFolderRequired");
                }

                var folder = (await FetchInventoryFolderAsync(folderId, InventorySource.Personal, stop.Token).ConfigureAwait(false)).Folder;
                var parentId = folder.ParentId;
                var ancestor = parentId;
                for (var depth = 0; ancestor != trashId; depth++)
                {
                    if (ancestor == Guid.Empty || depth >= 32)
                    {
                        throw new InvalidOperationException("TrashedFolderRequired");
                    }

                    ancestor = (await FetchInventoryFolderAsync(ancestor, InventorySource.Personal, stop.Token).ConfigureAwait(false)).Folder.ParentId;
                }

                await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Delete, stop.Token, null, null, $"category/{folderId:D}").ConfigureAwait(false);
                var after = await FetchInventoryFolderAsync(parentId, InventorySource.Personal, stop.Token).ConfigureAwait(false);
                if (after.Folders.Any(child => child.Id == folderId))
                {
                    throw new InvalidOperationException("TrashedFolderDeletionUnconfirmed");
                }
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }
    }
}
