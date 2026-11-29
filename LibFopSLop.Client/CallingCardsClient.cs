using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>
    /// A resident offered their calling card. The viewer shows this as a notification and answers with AcceptCallingCard or
    /// DeclineCallingCard; the transaction id is the only way to answer that exact offer.
    /// </summary>
    public sealed record CallingCardOfferedEvent(Guid SourceId, Guid TransactionId) : ClientEvent
{
    /// <summary>The simulator that relayed the offer; answer on this region's circuit.</summary>
    public ulong SourceRegionHandle { get; init; }
}

    /// <summary>The other resident accepted or declined our calling-card offer, relayed by the simulator.</summary>
    public sealed record CallingCardResponseEvent(Guid TransactionId, bool Accepted) : ClientEvent;

    /// <summary>Calling card offers between residents (OfferCallingCard/AcceptCallingCard/DeclineCallingCard).</summary>
    public sealed class CallingCardsClient
    {
        private readonly SecondLifeClient _client;

        internal CallingCardsClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>
        /// Offers this avatar's calling card. The viewer only *handles* offers, so this send side has no current viewer caller;
        /// it is the wire form other viewers use and exists here so the receive path can be exercised and tested.
        /// </summary>
        public Task<Guid> OfferAsync(Guid resident, Guid? transactionId = null, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(resident, Guid.Empty);
            var transaction = transactionId ?? Guid.NewGuid();
            ArgumentOutOfRangeException.ThrowIfEqual(transaction, Guid.Empty);
            _client.GetConnectedSession().OfferCallingCard(resident, transaction, cancellationToken);
            return Task.FromResult(transaction);
        }

        /// <summary>Accepts an observed offer into the resolved calling-card folder (folder type 2), like the viewer.</summary>
        public Task AcceptAsync(Guid transactionId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(transactionId, Guid.Empty);
            return _client.GetConnectedSession().AcceptCallingCardAsync(transactionId, null, regionHandle: 0, cancellationToken);
        }

        /// <summary>Accepts an observed offer into the given calling-card folder (folder type 2).</summary>
        public Task AcceptAsync(Guid transactionId, Guid folderId, CancellationToken cancellationToken = default)
        {
            return AcceptAsync(transactionId, folderId, regionHandle: 0, cancellationToken);
        }

        /// <summary>Accepts an offer, answering the region that relayed it when a non-zero handle is supplied.</summary>
        public Task AcceptAsync(Guid transactionId, Guid folderId, ulong regionHandle, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(transactionId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            return _client.GetConnectedSession().AcceptCallingCardAsync(transactionId, folderId, regionHandle, cancellationToken);
        }

        /// <summary>Declines an observed offer.</summary>
        public Task DeclineAsync(Guid transactionId, CancellationToken cancellationToken = default)
        {
            return DeclineAsync(transactionId, regionHandle: 0, cancellationToken);
        }

        /// <summary>Declines an offer, answering the region that relayed it when a non-zero handle is supplied.</summary>
        public Task DeclineAsync(Guid transactionId, ulong regionHandle, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(transactionId, Guid.Empty);
            return _client.GetConnectedSession().DeclineCallingCardAsync(transactionId, regionHandle, cancellationToken);
        }
    }

    internal sealed partial class ClientSession
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Guid> _callingCardSources = new();

        internal void OfferCallingCard(Guid resident, Guid transactionId, CancellationToken token)
        {
            var login = _login!;
            _ = SendRawAsync(MessageId.OfferCallingCard,
                SimMessages.OfferCallingCard(login.Agent, login.Session, resident, transactionId), true, false, token);
        }

        internal Task AcceptCallingCardAsync(Guid transactionId, Guid? folderId, ulong regionHandle, CancellationToken token)
        {
            var login = _login!;
            var folder = folderId ?? CallingCardFolder();
            var body = SimMessages.AcceptCallingCard(login.Agent, login.Session, transactionId, folder);
            return QueuePacketToRegionAsync(regionHandle, MessageId.AcceptCallingCard, body, reliable: true, token: token);
        }

        internal async Task DeclineCallingCardAsync(Guid transactionId, ulong regionHandle, CancellationToken token)
        {
            var login = _login!;
            var body = SimMessages.DeclineCallingCard(login.Agent, login.Session, transactionId);
            await QueuePacketToRegionAsync(regionHandle, MessageId.DeclineCallingCard, body, reliable: true, token: token).ConfigureAwait(false);
            if (_doNotDisturb == true && _callingCardSources.TryRemove(transactionId, out var source) == true && source != Guid.Empty)
            {
                var reply = new SimInstantMessage(login.Agent, source, SimMessages.DirectConversation(login.Agent, source),
                    InstantDialog.DoNotDisturb, _accountName, _doNotDisturbResponse, false);
                _chatInFlight.Add(_circuit.Send(MessageId.ImprovedInstantMessage,
                    SimMessages.InstantMessage(login.Agent, login.Session, reply), reliable: true, zeroCode: true, Now));
            }
        }

        private void ObserveCallingCardOffer(Packet packet, ulong regionHandle)
        {
            if (SimMessages.TryReadOfferCallingCard(packet.Body, out var offer) == true)
            {
                _callingCardSources[offer.TransactionId] = offer.SourceId;
                _events.TryWrite(new CallingCardOfferedEvent(offer.SourceId, offer.TransactionId) { SourceRegionHandle = regionHandle });
            }
        }
    }
}