using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record PersonalNotecard(Guid ItemId, Guid AssetId, string Text, int PacketCount)
    {
        public override string ToString()
        {
            return nameof(PersonalNotecard);
        }
    }

    public sealed record PersonalNotecardSavedEvent(Guid ItemId, Guid AssetId) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly SemaphoreSlim _notecardGate = new(1, 1);

        public Task<InventoryItem> CreatePersonalNotecardAsync(Guid folderId, string name, string description, CancellationToken token)
        {
            const byte NotecardType = 7;
            return CreatePersonalInventoryItemAsync(folderId, name, description, NotecardType, token);
        }

        public async Task<Guid> SavePersonalNotecardAsync(Guid itemId, byte[] asset, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _notecardGate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var before = await ReadPersonalNotecardAsync(itemId, true, stop.Token).ConfigureAwait(false);
                if (before.AssetId is not { } previousAssetId)
                {
                    throw new InvalidOperationException("NotecardAssetUnavailable");
                }
                if (previousAssetId != Guid.Empty)
                {
                    var previous = await DownloadPersonalNotecardAssetAsync(before, stop.Token).ConfigureAwait(false);
                    _ = NotecardCodec.Decode(previous.Data.Span);
                }
                var assetId = await _services.CapabilitiesHttp!.UploadPersonalNotecardAsync(context.Grants, itemId, asset, stop.Token).ConfigureAwait(false);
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

        public async Task<PersonalNotecard> GetPersonalNotecardAsync(Guid itemId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _notecardGate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var details = await ReadPersonalNotecardAsync(itemId, false, stop.Token).ConfigureAwait(false);
                var asset = await DownloadPersonalNotecardAssetAsync(details, stop.Token).ConfigureAwait(false);
                return new PersonalNotecard(itemId, asset.AssetId, NotecardCodec.Decode(asset.Data.Span), asset.PacketCount);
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
    }
}
