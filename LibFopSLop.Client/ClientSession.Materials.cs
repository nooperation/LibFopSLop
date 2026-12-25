using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>An owned personal material item and the material asset it currently points at.</summary>
    public sealed record PersonalMaterial(InventoryItem Item, Guid AssetId, MaterialAsset Material);

    internal sealed partial class ClientSession
    {
        private const byte MaterialAssetType = 57;

        // The viewer creates the item with AT_MATERIAL and IT_MATERIAL before the editor uploads into it
        // (llmaterialeditor.cpp:1714-1726), the same create-first order as gestures.
        private const byte MaterialInventoryType = 26;

        public Task<InventoryItem> CreatePersonalMaterialAsync(Guid folderId, string name, string description, CancellationToken token, uint nextOwnerMask = 0x7FFFFFFF)
        {
            return CreatePersonalInventoryItemAsync(folderId, name, description, MaterialAssetType, MaterialInventoryType, token, nextOwnerMask: nextOwnerMask);
        }

        /// <summary>
        /// Replaces an owned personal material item's asset through UpdateMaterialAgentInventory and confirms the new asset
        /// id by reading the item back. The upload is free, so it is never retried after an ambiguous failure.
        /// </summary>
        public async Task<Guid> SavePersonalMaterialAsync(Guid itemId, MaterialAsset material, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(material);
            return await SavePersonalMaterialAssetAsync(itemId, MaterialCodec.Encode(material), token).ConfigureAwait(false);
        }

        /// <summary>Uploads raw material asset bytes (the binary LLSD wrapper) to an owned personal material item.</summary>
        public async Task<Guid> SavePersonalMaterialAssetAsync(Guid itemId, ReadOnlyMemory<byte> asset, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _notecardGate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                RequireMaterialInventory(context.Grants);
                var before = await ReadOwnedMaterialAsync(itemId, stop.Token).ConfigureAwait(false);
                var assetId = await _services.CapabilitiesHttp!
                    .UploadMaterialAgentAsync(context.Grants, itemId, asset, stop.Token).ConfigureAwait(false);
                var after = await ReadOwnedMaterialAsync(itemId, stop.Token).ConfigureAwait(false);
                if (after.AssetId != assetId)
                {
                    throw new InvalidOperationException("MaterialUploadAssetMismatch");
                }

                return assetId;
            }
            finally
            {
                _notecardGate.Release();
            }
        }

        /// <summary>LLMaterialEditor::capabilitiesAvailable requires both material capabilities (llmaterialeditor.cpp:1562-1570,3998-4004).</summary>
        private static void RequireMaterialInventory(RegionCapabilities grants)
        {
            if (StoresMaterials(grants) == false)
            {
                throw new InvalidOperationException("MaterialInventoryUnsupported");
            }
        }

        private static bool StoresMaterials(RegionCapabilities grants) =>
            grants.Contains("UpdateMaterialAgentInventory") && grants.Contains("UpdateMaterialTaskInventory");

        public bool CanSaveMaterials() => _regionContext is { } region && StoresMaterials(region.Grants);

        /// <summary>Reads an owned personal material item and decodes its asset through the ViewerAsset capability.</summary>
        public async Task<PersonalMaterial> GetPersonalMaterialAsync(Guid itemId, CancellationToken token)
        {
            var raw = await GetPersonalMaterialAssetAsync(itemId, token).ConfigureAwait(false);
            return new PersonalMaterial(raw.Item.Item, raw.AssetId, MaterialCodec.Decode(raw.Asset));
        }

        /// <summary>Reads an owned personal material item and returns the raw asset bytes for exact restores.</summary>
        public async Task<(InventoryItemDetails Item, Guid AssetId, byte[] Asset)> GetPersonalMaterialAssetAsync(Guid itemId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var details = await ReadOwnedMaterialAsync(itemId, stop.Token).ConfigureAwait(false);
            // Materials download through the same authorized asset transfer as gestures and notecards: the region does
            // not always grant ViewerAsset, and the transfer path works for every asset type.
            var assetId = details.AssetId!.Value;
            var parameters = new SimInventoryAssetParameters(_login!.Agent, _login.Session, _login.Agent, Guid.Empty, details.Item.Id, assetId, MaterialAssetType);
            var asset = await DownloadInventoryAssetAsync(parameters, MaterialCodec.MaximumAssetBytes, "AbortMaterialDownload", stop.Token).ConfigureAwait(false);
            return (details, asset.AssetId, asset.Data.ToArray());
        }

        private async Task<InventoryItemDetails> ReadOwnedMaterialAsync(Guid itemId, CancellationToken token)
        {
            var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, token).ConfigureAwait(false);
            if (details.Item.AssetType != MaterialAssetType || details.OwnerId != AgentId)
            {
                throw new InvalidOperationException("MaterialItemNotWritable");
            }

            return details;
        }
    }
}
