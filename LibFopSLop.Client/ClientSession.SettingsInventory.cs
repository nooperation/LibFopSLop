using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>An owned personal settings item and the environment settings asset it points at.</summary>
    public sealed record PersonalSettings(InventoryItem Item, Guid AssetId, string SettingsType, Protocol.LlsdXml.Value Settings);

    internal sealed partial class ClientSession
    {
        private const byte SettingsAssetType = 56;

        // llsettingsvo.cpp creates the item with AT_SETTINGS/IT_SETTINGS and lets the simulator assign the default asset.
        private const byte SettingsInventoryType = 25;

        public Task<InventoryItem> CreatePersonalSettingsAsync(Guid folderId, string name, string description, CancellationToken token)
        {
            return CreatePersonalInventoryItemAsync(folderId, name, description, SettingsAssetType, SettingsInventoryType, token);
        }

        /// <summary>Replaces an owned personal settings item's asset through UpdateSettingsAgentInventory.</summary>
        public async Task<Guid> SavePersonalSettingsAsync(Guid itemId, Protocol.LlsdXml.Value settings, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return await SavePersonalSettingsAssetAsync(itemId, SettingsCodec.Encode(settings), token).ConfigureAwait(false);
        }

        /// <summary>Uploads raw settings asset bytes (LLSD XML) to an owned personal settings item.</summary>
        public async Task<Guid> SavePersonalSettingsAssetAsync(Guid itemId, ReadOnlyMemory<byte> asset, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _notecardGate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var before = await ReadOwnedSettingsAsync(itemId, stop.Token).ConfigureAwait(false);
                var assetId = await _services.CapabilitiesHttp!
                    .UploadSettingsAgentAsync(context.Grants, itemId, asset, stop.Token).ConfigureAwait(false);
                var after = await ReadOwnedSettingsAsync(itemId, stop.Token).ConfigureAwait(false);
                if (after.AssetId != assetId)
                {
                    throw new InvalidOperationException("SettingsUploadAssetMismatch");
                }

                return assetId;
            }
            finally
            {
                _notecardGate.Release();
            }
        }

        /// <summary>Reads an owned personal settings item and decodes its LLSD XML asset.</summary>
        public async Task<PersonalSettings> GetPersonalSettingsAsync(Guid itemId, CancellationToken token)
        {
            var read = await GetPersonalSettingsAssetAsync(itemId, token).ConfigureAwait(false);
            var settings = SettingsCodec.Decode(read.Asset);
            return new PersonalSettings(read.Item.Item, read.AssetId, SettingsCodec.ReadType(settings)!, settings);
        }

        /// <summary>Reads an owned personal settings item's raw asset bytes for exact restores.</summary>
        public async Task<(InventoryItemDetails Item, Guid AssetId, byte[] Asset)> GetPersonalSettingsAssetAsync(Guid itemId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var details = await ReadOwnedSettingsAsync(itemId, stop.Token).ConfigureAwait(false);
            var assetId = details.AssetId!.Value;
            var parameters = new SimInventoryAssetParameters(_login!.Agent, _login.Session, _login.Agent, Guid.Empty, details.Item.Id, assetId, SettingsAssetType);
            var asset = await DownloadInventoryAssetAsync(parameters, SettingsCodec.MaximumAssetBytes, "AbortSettingsDownload", stop.Token).ConfigureAwait(false);
            return (details, asset.AssetId, asset.Data.ToArray());
        }

        private async Task<InventoryItemDetails> ReadOwnedSettingsAsync(Guid itemId, CancellationToken token)
        {
            var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, token).ConfigureAwait(false);
            if (details.Item.AssetType != SettingsAssetType || details.OwnerId != AgentId || details.AssetId is not { } assetId
                || assetId == Guid.Empty)
            {
                throw new InvalidOperationException("SettingsItemNotWritable");
            }

            return details;
        }
    }
}