namespace LibFopSLop.Client
{
    public sealed class FriendsClient
    {
        private readonly SecondLifeClient _client;

        internal FriendsClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        public Task OfferAsync(Guid recipient, string text, CancellationToken cancellationToken = default)
        {
            ChatClient.ValidateResidentMessage(recipient, text, 1023);
            return GetConnectedSession().OfferFriendshipAsync(recipient, text, cancellationToken);
        }

        /// <summary>Queues a response to an online friendship offer.</summary>
        public Task RespondToOfferAsync(Guid transactionId, bool accept, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(transactionId, Guid.Empty);
            return GetConnectedSession().RespondToFriendshipOfferAsync(transactionId, accept, cancellationToken);
        }
    }
}
