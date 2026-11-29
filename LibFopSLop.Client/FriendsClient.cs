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

        /// <summary>Residents this session accepted as friends, matching the viewer's recent-people list.</summary>
        public IReadOnlyList<Guid> RecentPeople => GetConnectedSession().RecentPeople;

        public Task OfferAsync(Guid recipient, string text, CancellationToken cancellationToken = default)
        {
            ChatClient.ValidateResidentMessage(recipient, text, 1023);
            return GetConnectedSession().OfferFriendshipAsync(recipient, text, cancellationToken);
        }

        /// <summary>
        /// Accepts a friendship offer that arrived offline through the AcceptFriendship capability. <paramref name="agentName"/> must be this resident's own full name; the viewer answers
        /// online offers with the UDP message instead.
        /// </summary>
        public Task AcceptOfflineOfferAsync(Guid fromAgentId, string agentName, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(fromAgentId, Guid.Empty);
            ChatClient.ValidateResidentMessage(fromAgentId, agentName, 63);
            return GetConnectedSession().AcceptOfflineFriendshipAsync(fromAgentId, agentName, cancellationToken);
        }

        /// <summary>Declines a friendship offer that arrived offline through the DeclineFriendship capability.</summary>
        public Task DeclineOfflineOfferAsync(Guid fromAgentId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(fromAgentId, Guid.Empty);
            return GetConnectedSession().DeclineOfflineFriendshipAsync(fromAgentId, cancellationToken);
        }
        /// <summary>Ends a friendship for both sides with TerminateFriendship (Low 300).</summary>
        public Task TerminateAsync(Guid other, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().TerminateFriendshipAsync(other, cancellationToken);
        }        /// <summary>Queues a response to an online friendship offer.</summary>

        public Task RespondToOfferAsync(Guid transactionId, bool accept, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(transactionId, Guid.Empty);
            return GetConnectedSession().RespondToFriendshipOfferAsync(transactionId, accept, cancellationToken);
        }
    }
}
