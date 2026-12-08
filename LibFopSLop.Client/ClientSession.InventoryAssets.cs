using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>
        /// Reads an inventory item's asset bytes, preferring ViewerAsset and falling back to the
        /// authorized UDP transfer for an owned personal item.
        /// </summary>
        public async Task<byte[]> GetInventoryAssetAsync(
            Guid itemId,
            InventorySource source,
            ViewerAssetType type,
            CancellationToken token)
        {
            var details = await FetchInventoryItemDetailsAsync(itemId, source, token).ConfigureAwait(false);
            if (details.AssetId is not { } assetId || assetId == Guid.Empty)
            {
                throw new InvalidOperationException("InventoryAssetUnavailable");
            }

            try
            {
                return await GetViewerAssetAsync(type, assetId, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                var ownerId = details.OwnerId is { } owner && owner != Guid.Empty
                    ? owner
                    : source == InventorySource.Personal ? _login!.Agent : Guid.Empty;
                if (ownerId == Guid.Empty)
                {
                    throw;
                }

                var parameters = new SimInventoryAssetParameters(
                    _login!.Agent,
                    _login.Session,
                    ownerId,
                    Guid.Empty,
                    itemId,
                    assetId,
                    details.Item.AssetType ?? 0);
                var asset = await DownloadInventoryAssetAsync(
                    parameters,
                    8 * 1024 * 1024,
                    "AbortInventoryAssetDownload",
                    token).ConfigureAwait(false);
                var bytes = asset.Data.ToArray();
                if (_services.AssetCache is { } cache)
                {
                    await cache.StoreAsync(type, assetId, bytes, token).ConfigureAwait(false);
                }
                return bytes;
            }
        }
    }
}
