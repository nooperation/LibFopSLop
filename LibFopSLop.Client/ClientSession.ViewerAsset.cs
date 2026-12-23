using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>LL_ASSET_STORAGE_TIMEOUT: the viewer waits up to five minutes for a region and its capabilities.</summary>
        private static readonly TimeSpan s_viewerAssetWait = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Downloads raw asset bytes through the viewer's ViewerAsset capability. While a region transition has no
        /// capability context yet, the request waits like LLViewerAssetStorage::assetRequestCoro: it wakes when the
        /// region or capabilities change and gives up after LL_ASSET_STORAGE_TIMEOUT with the viewer's
        /// LL_ERR_NO_CAP outcome (llviewerassetstorage.cpp:439-577; llassetstorage.h:51).
        /// </summary>
        public Task<byte[]> GetViewerAssetAsync(ViewerAssetType type, Guid assetId, CancellationToken token)
        {
            return GetCachedAssetAsync(type, assetId, request => DownloadViewerAssetAsync(type, assetId, request), token);
        }

        private async Task<byte[]> GetCachedAssetAsync(ViewerAssetType type, Guid assetId, Func<CancellationToken, Task<byte[]>> download, CancellationToken token)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token, _stopToken);
            request.Token.ThrowIfCancellationRequested();
            return await (_services.AssetCache?.GetOrDownloadAsync(type, assetId, download, request.Token) ?? download(request.Token)).ConfigureAwait(false);
        }

        /// <summary>
        /// Fetches one byte range of an asset through ViewerAsset, waiting for a region context the same
        /// way the full download does. Bypasses the full-asset disk cache.
        /// </summary>
        public async Task<ViewerAssetRange> GetViewerAssetRangeAsync(
            ViewerAssetType type,
            Guid assetId,
            long offset,
            int length,
            CancellationToken token)
        {
            using var timeout = new CancellationTokenSource(s_viewerAssetWait, _services.Time);
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token, _stopToken);
            while (true)
            {
                var changed = Volatile.Read(ref _regionContextChanged);
                if (_regionContext is { } context && context.Token.IsCancellationRequested == false)
                {
                    return await _services.CapabilitiesHttp!
                        .GetViewerAssetRangeAsync(context.Grants, type, assetId, offset, length, request.Token)
                        .ConfigureAwait(false);
                }

                await WaitForRegionContextAsync(changed, timeout, token).ConfigureAwait(false);
            }
        }

        /// <summary>Reads the full-asset disk cache without a network request, for the Range fast path.</summary>
        public Task<byte[]?> TryGetCachedViewerAssetAsync(ViewerAssetType type, Guid assetId, CancellationToken token)
        {
            var cache = _services.AssetCache;
            return cache is null ? Task.FromResult<byte[]?>(null) : cache.TryReadAsync(type, assetId, token);
        }

        /// <summary>Stores a full asset fetched through the Range path when the server ignored Range.</summary>
        public Task StoreViewerAssetAsync(ViewerAssetType type, Guid assetId, byte[] bytes, CancellationToken token)
        {
            var cache = _services.AssetCache;
            return cache is null ? Task.CompletedTask : cache.StoreAsync(type, assetId, bytes, token);
        }

        internal async Task<byte[]> DownloadViewerAssetAsync(ViewerAssetType type, Guid assetId, CancellationToken token)
        {
            using var timeout = new CancellationTokenSource(s_viewerAssetWait, _services.Time);
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token, _stopToken);
            while (true)
            {
                // Capture the signal before checking so a context change between the check and the await is not lost.
                var changed = Volatile.Read(ref _regionContextChanged);
                if (_regionContext is { } context && context.Token.IsCancellationRequested == false)
                {
                    // Once the capabilities exist the viewer builds the URL and issues the request; a later region
                    // change does not cancel that HTTP exchange.
                    return await _services.CapabilitiesHttp!.GetViewerAssetAsync(context.Grants, type, assetId, request.Token).ConfigureAwait(false);
                }

                await WaitForRegionContextAsync(changed, timeout, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Returns once the agent region has capabilities. Between a region handoff and the destination's entry there
        /// are none, and a request that depends on the region (not on a particular capability URL) is better held
        /// than failed: the caller would only ask again. Throws CapabilityNotGranted when they never arrive.
        /// </summary>
        private async Task WaitForRegionCapabilitiesAsync(CancellationToken token)
        {
            if (_regionContext is { } current && current.Token.IsCancellationRequested == false)
            {
                return;
            }

            using var timeout = new CancellationTokenSource(s_viewerAssetWait, _services.Time);
            while (true)
            {
                var changed = Volatile.Read(ref _regionContextChanged);
                if (_regionContext is { } context && context.Token.IsCancellationRequested == false)
                {
                    return;
                }

                await WaitForRegionContextAsync(changed, timeout, token).ConfigureAwait(false);
            }
        }

        private async Task WaitForRegionContextAsync(TaskCompletionSource changed, CancellationTokenSource timeout, CancellationToken token)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, _stopToken, timeout.Token);
            try
            {
                await changed.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && token.IsCancellationRequested == false
                && _stopToken.IsCancellationRequested == false)
            {
                // LLViewerAssetStorage reports LL_ERR_NO_CAP when the region/capabilities never arrive.
                throw new GridException(GridErrorCode.CapabilityNotGranted);
            }
        }
    }
}
