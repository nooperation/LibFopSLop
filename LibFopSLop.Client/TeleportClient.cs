namespace LibFopSLop.Client
{
    public sealed class TeleportClient
    {
        private readonly SecondLifeClient _client;

        internal TeleportClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        public Task RequestFromAsync(Guid resident, string text, CancellationToken cancellationToken = default)
        {
            ChatClient.ValidateResidentMessage(resident, text, 1023);
            return GetConnectedSession().SendTeleportMessageAsync(resident, text, cancellationToken);
        }

        /// <summary>Queues a normal teleport offer to the current location. Text is sent as supplied.</summary>
        public Task OfferAsync(Guid resident, string text, CancellationToken cancellationToken = default)
        {
            ChatClient.ValidateResidentMessage(resident, text, 254);
            return GetConnectedSession().OfferTeleportAsync(resident, text, cancellationToken);
        }

        /// <summary>Declines an observed offer. Accepting it requires teleport support.</summary>
        public Task DeclineOfferAsync(Guid transactionId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(transactionId, Guid.Empty);
            return GetConnectedSession().DeclineTeleportOfferAsync(transactionId, cancellationToken);
        }
    }
}
