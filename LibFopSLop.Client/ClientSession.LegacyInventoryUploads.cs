using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>
        /// Uploads bytes for an existing inventory item through the legacy asset system and waits for
        /// AssetUploadComplete. The viewer uses this when either notecard capability is missing
        /// (llpreviewnotecard.cpp:556-580; llviewerassetstorage.cpp:180-260). The caller associates the
        /// returned transaction id with the item (AIS hash_id for personal items, UpdateTaskInventory
        /// for task items), matching LLViewerInventoryItem::setTransactionID/updateServer.
        /// </summary>
        private async Task<(Guid AssetId, Guid TransactionId)> UploadLegacyInventoryAssetAsync(
            byte assetType, ReadOnlyMemory<byte> data, CancellationToken token)
        {
            var login = _login ?? throw new AssetUploadException("AssetUploadSessionRequired");
            var transactionId = Guid.NewGuid();
            var assetId = MakeLegacyAssetId(transactionId, login.Session);
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var key = (assetId, (sbyte)assetType);
            lock (_legacyUploadGate)
            {
                if (_legacyUploads.TryAdd(key, completion) == false)
                {
                    throw new InvalidOperationException("A legacy upload for this asset is already pending.");
                }
            }

            var servesAsset = false;
            try
            {
                var inline = data.Length < LegacyInlineUploadLimit;
                if (inline == false)
                {
                    ServeAsset(assetId, assetType, data.ToArray());
                    servesAsset = true;
                }

                await SendRawAsync(MessageId.AssetUploadRequest,
                    SimMessages.AssetUploadRequest(transactionId, (sbyte)assetType, tempFile: false, storeLocal: false,
                        inline ? data.Span : ReadOnlySpan<byte>.Empty), reliable: true, zeroCode: false, token)
                    .ConfigureAwait(false);

                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60), _services.Time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token, _stopToken);
                bool success;
                try
                {
                    success = await completion.Task.WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                    throw new AssetUploadException("LegacyAssetUploadTimeout");
                }

                if (success == false)
                {
                    throw new AssetUploadException("LegacyAssetUploadRejected");
                }

                return (assetId, transactionId);
            }
            finally
            {
                lock (_legacyUploadGate)
                {
                    _legacyUploads.Remove(key);
                }

                if (servesAsset == true)
                {
                    ForgetServedAsset(assetId, assetType);
                }
            }
        }
    }
}
