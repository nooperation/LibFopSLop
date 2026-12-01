using System.Collections.Concurrent;
using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ObjectScriptSource(Guid ObjectId, Guid ItemId, Guid AssetId, string Source, int PacketCount)
    {
        public override string ToString()
        {
            return nameof(ObjectScriptSource);
        }
    }

    public sealed record ObjectScriptSourceEvent(ObjectScriptSource Script) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly ConcurrentDictionary<Guid, InventoryAssetTransfer> _inventoryAssetTransfers = [];

        public Task<ObjectScriptSource> GetObjectScriptSourceAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "ReadScriptSource", ct => GetObjectScriptSourceCoreAsync(objectId, itemId, ct), token);
        }

        private async Task<ObjectScriptSource> GetObjectScriptSourceCoreAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            var item = await EnsureObjectScriptEditableAsync(objectId, itemId, token, sourceOnly: true).ConfigureAwait(false);
            if (AllowsTaskItemPermission(item.Details, ObjectPermissionBits.Copy) == false)
            {
                throw new ObjectException("ObjectScriptSourceNotCopyable", objectId);
            }

            const int LslTextAssetType = 10;
            var parameters = new SimInventoryAssetParameters(
                _login!.Agent,
                _login.Session,
                item.Details.OwnerId ?? _login.Agent,
                objectId,
                itemId,
                item.Details.AssetId ?? Guid.Empty,
                LslTextAssetType);
            try
            {
                var asset = await DownloadInventoryAssetAsync(parameters, GridHttp.MaximumScriptSourceBytes, "AbortScriptDownload", token).ConfigureAwait(false);
                string source;
                try
                {
                    source = new UTF8Encoding(false, true).GetString(asset.Data.Span);
                }
                catch (DecoderFallbackException)
                {
                    throw new ObjectException("ObjectScriptSourceInvalidUtf8", objectId);
                }

                var script = new ObjectScriptSource(objectId, itemId, asset.AssetId, source, asset.PacketCount);
                _events.TryWrite(new ObjectScriptSourceEvent(script));
                return script;
            }
            catch (InventoryAssetTransferException error)
            {
                throw new ObjectException(error.Code == "InventoryAssetTransferTimeout" ? "ObjectScriptSourceDownloadTimeout" : error.Code, objectId);
            }
        }

        private async Task<InventoryAssetData> DownloadInventoryAssetAsync(SimInventoryAssetParameters parameters, int maximumBytes, string abortOperation, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var transfer = new InventoryAssetTransfer(Guid.NewGuid(), parameters, maximumBytes);
            if (_inventoryAssetTransfers.TryAdd(transfer.Id, transfer) == false)
            {
                throw new InventoryAssetTransferException("InventoryAssetTransferIdentityCollision");
            }
            var received = false;
            try
            {
                await QueueInventoryAssetPacketAsync(parameters.ObjectId, MessageId.TransferRequest, SimMessages.RequestInventoryAsset(transfer.Id, parameters), stop.Token).ConfigureAwait(false);
                var asset = await transfer.Completion.WaitAsync(stop.Token).ConfigureAwait(false);
                received = true;
                return asset;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new InventoryAssetTransferException("InventoryAssetTransferTimeout");
            }
            finally
            {
                _inventoryAssetTransfers.TryRemove(transfer.Id, out _);
                transfer.Cancel();
                if (received == false)
                {
                    await AbortInventoryAssetTransferAsync(transfer.Id, parameters.ObjectId, abortOperation).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// TransferRequest carries the task id when the asset lives in task inventory. The viewer sends that request
        /// to the region hosting the object (llassetstorage.cpp getInvItemAsset -> source_host), so task transfers use
        /// the object's circuit and agent-inventory transfers use the active circuit.
        /// </summary>
        private Task QueueInventoryAssetPacketAsync(Guid taskId, MessageId kind, byte[] body, CancellationToken token)
        {
            return taskId == Guid.Empty
                ? QueueObjectPacketAsync(kind, body, token)
                : QueueObjectPacketToRegionAsync(taskId, kind, body, token);
        }

        private async Task AbortInventoryAssetTransferAsync(Guid transferId, Guid objectId, string operation)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2), _services.Time);
            try
            {
                await QueueInventoryAssetPacketAsync(objectId, MessageId.TransferAbort, SimMessages.AbortAssetTransfer(transferId), cleanup.Token).ConfigureAwait(false);
            }
            catch (ObjectException error)
            {
                _events.TryWrite(new ObjectOperationUnconfirmedEvent(operation, objectId, error.Code));
            }
            catch (OperationCanceledException) when (cleanup.IsCancellationRequested == true)
            {
                _events.TryWrite(new ObjectOperationUnconfirmedEvent(operation, objectId, "AbortQueueTimeout"));
            }
        }

        private void ObserveInventoryAssetTransfer(Packet packet)
        {
            if (SimMessages.TryReadTransferIdentity(packet.Body, out var transferId) == true && _inventoryAssetTransfers.TryGetValue(transferId, out var transfer) == true)
            {
                transfer.Receive(packet);
            }
        }
    }
}
