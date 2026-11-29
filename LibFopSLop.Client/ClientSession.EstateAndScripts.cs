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

    /// <summary>The covenant notecard text after the viewer-style automatic transfer and decode.</summary>
    public sealed record EstateCovenantTextEvent(Guid CovenantId, string Text) : ClientEvent;

    /// <summary>A failed automatic covenant transfer or decode; the text is not cached.</summary>
    public sealed record EstateCovenantTextFailedEvent(Guid CovenantId, string Code) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly ConcurrentDictionary<Guid, EstateAssetTransfer> _estateAssetTransfers = [];
        private readonly Lock _covenantGate = new();
        private readonly Dictionary<Guid, string> _covenantTexts = [];
        private Task<string?>? _covenantDownload;
        private Guid _covenantDownloadId;

        /// <summary>
        /// Returns the covenant notecard text. The viewer starts this estate-source transfer as soon as
        /// EstateCovenantReply names a covenant and caches the decoded text; this method reuses that cache and starts
        /// the transfer on demand if the automatic attempt has not run. Returns null when the region has no covenant.
        /// </summary>
        public async Task<string?> GetEstateCovenantTextAsync(CancellationToken token)
        {
            var covenant = await GetEstateCovenantAsync(token).ConfigureAwait(false);
            if (covenant.HasCovenant == false)
            {
                return null;
            }

            return await StartCovenantDownloadAsync(covenant).WaitAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Starts or joins the automatic covenant download for one covenant id. The shared attempt is bounded by the
        /// session token; callers can stop waiting early without aborting it for other callers.
        /// </summary>
        private Task<string?> StartCovenantDownloadAsync(EstateCovenant covenant)
        {
            lock (_covenantGate)
            {
                if (_covenantTexts.TryGetValue(covenant.CovenantId, out var cached) == true)
                {
                    return Task.FromResult<string?>(cached);
                }

                if (_covenantDownload is { } running && _covenantDownloadId == covenant.CovenantId)
                {
                    return running;
                }

                _covenantDownloadId = covenant.CovenantId;
                _covenantDownload = DownloadCovenantTextAsync(covenant, _stopToken);
                return _covenantDownload;
            }
        }

        private async Task<string?> DownloadCovenantTextAsync(EstateCovenant covenant, CancellationToken token)
        {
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
                var text = NotecardCodec.Decode(asset.Data.Span);
                lock (_covenantGate)
                {
                    _covenantTexts[covenant.CovenantId] = text;
                    _covenantDownload = null;
                }

                _events.TryWrite(new EstateCovenantTextEvent(covenant.CovenantId, text));
                return text;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw FailCovenant(covenant.CovenantId, "EstateCovenantTextTimeout");
            }
            catch (NotecardFormatException error)
            {
                throw FailCovenant(covenant.CovenantId, error.Code);
            }
            catch (InventoryAssetTransferException error)
            {
                throw FailCovenant(covenant.CovenantId, error.Code);
            }
            catch (ObjectException error)
            {
                throw FailCovenant(covenant.CovenantId, error.Code);
            }
            catch (ParcelException error)
            {
                throw FailCovenant(covenant.CovenantId, error.Code);
            }
            catch (OperationCanceledException)
            {
                ClearCovenantDownload(covenant.CovenantId);
                throw;
            }
            catch (GridException error)
            {
                throw FailCovenant(covenant.CovenantId, error.Code.ToString());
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

        private ParcelException FailCovenant(Guid covenantId, string code)
        {
            ClearCovenantDownload(covenantId);
            _events.TryWrite(new EstateCovenantTextFailedEvent(covenantId, code));
            return new ParcelException(code);
        }

        private void ClearCovenantDownload(Guid covenantId)
        {
            lock (_covenantGate)
            {
                if (_covenantDownloadId == covenantId)
                {
                    _covenantDownload = null;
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
            if (SimMessages.TryReadEstateCovenant(packet.Body, out var reply) == false)
            {
                return;
            }

            var covenant = new EstateCovenant(reply.CovenantId, reply.CovenantTimestamp, reply.EstateName, reply.EstateOwnerId);
            _events.TryWrite(new EstateCovenantEvent(covenant));
            if (covenant.HasCovenant == true)
            {
                // The viewer starts the covenant asset transfer immediately on a non-null covenant id
                // (llviewermessage.cpp:6869-6882) and caches the text.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await StartCovenantDownloadAsync(covenant).ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is ParcelException or OperationCanceledException or GridException or ObjectException)
                    {
                        // EstateCovenantTextFailedEvent already carries the code.
                    }
                });
            }
        }
    }
}