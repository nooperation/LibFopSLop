using System.Collections.Concurrent;
using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>The region estate's covenant identity, name and owner (EstateCovenantReply).</summary>
    public sealed record EstateCovenant(Guid CovenantId, uint CovenantTimestamp, string EstateName, Guid EstateOwnerId)
    {
        /// <summary>True when the estate has a covenant asset; the reply also arrives with a null id.</summary>
        public bool HasCovenant => CovenantId != Guid.Empty;
    }

    /// <summary>Published whenever the region reports its estate covenant.</summary>
    public sealed record EstateCovenantEvent(EstateCovenant Covenant) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly ConcurrentDictionary<Guid, EstateAssetTransfer> _estateAssetTransfers = [];

        /// <summary>
        /// Downloads the covenant notecard through the viewer's estate-source transfer (source type 4, ET_Covenant 0) and
        /// decodes the Linden text asset. Returns null when the region has no covenant id.
        /// </summary>
        public async Task<string?> GetEstateCovenantTextAsync(CancellationToken token)
        {
            var covenant = await GetEstateCovenantAsync(token).ConfigureAwait(false);
            if (covenant.HasCovenant == false)
            {
                return null;
            }

            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var transfer = new EstateAssetTransfer(Guid.NewGuid(), covenant.CovenantId, NotecardCodec.MaximumAssetBytes);
            if (_estateAssetTransfers.TryAdd(transfer.Id, transfer) == false)
            {
                throw new ParcelException("EstateAssetTransferIdentityCollision");
            }
            var received = false;
            try
            {
                var login = _login!;
                await QueueObjectPacketAsync(MessageId.TransferRequest,
                    SimMessages.RequestEstateAsset(transfer.Id, login.Agent, login.Session, 0), stop.Token).ConfigureAwait(false);
                var asset = await transfer.Completion.WaitAsync(stop.Token).ConfigureAwait(false);
                received = true;
                try
                {
                    return NotecardCodec.Decode(asset.Data.Span);
                }
                catch (NotecardFormatException error)
                {
                    throw new ParcelException(error.Code);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new ParcelException("EstateCovenantTextTimeout");
            }
            catch (InventoryAssetTransferException error)
            {
                throw new ParcelException(error.Code);
            }
            finally
            {
                _estateAssetTransfers.TryRemove(transfer.Id, out _);
                transfer.Cancel();
                if (received == false)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2), _services.Time);
                    try
                    {
                        await QueueObjectPacketAsync(MessageId.TransferAbort, SimMessages.AbortAssetTransfer(transfer.Id), cleanup.Token).ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is ObjectException or OperationCanceledException)
                    {
                    }
                }
            }
        }

        /// <summary>
        /// Requests the estate covenant (EstateCovenantRequest) and reads EstateCovenantReply. The viewer sends this from its
        /// land, buy-land, region-info and place-profile floaters, and the reply is the same for every agent in the region.
        /// </summary>
        public async Task<EstateCovenant> GetEstateCovenantAsync(CancellationToken token)
        {
            var login = _login!;
            using var subscription = _events.Subscribe<EstateCovenantEvent>(4);
            await SendRawAsync(MessageId.EstateCovenantRequest,
                SimMessages.EstateCovenantRequest(login.Agent, login.Session), true, false, token).ConfigureAwait(false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var update in subscription.ReadAllAsync(linked.Token).ConfigureAwait(false))
                {
                    return update.Covenant;
                }

                throw new ParcelException("EstateCovenantClosed");
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new ParcelException("EstateCovenantTimeout");
            }
        }

        private void ObserveEstateAssetTransfer(Packet packet)
        {
            if (SimMessages.TryReadTransferIdentity(packet.Body, out var transferId) == true
                && _estateAssetTransfers.TryGetValue(transferId, out var transfer) == true)
            {
                transfer.Receive(packet);
            }
        }

        private void ObserveEstateCovenant(Packet packet)
        {
            if (SimMessages.TryReadEstateCovenant(packet.Body, out var covenant) == false)
            {
                return;
            }

            _events.TryWrite(new EstateCovenantEvent(
                new EstateCovenant(covenant.CovenantId, covenant.CovenantTimestamp, covenant.EstateName, covenant.EstateOwnerId)));
        }
    }
}